using AVFoundation;
using CallKit;
using CoreFoundation;
using SIPSorcery.SIP;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The phone: one call at a time, out only, straight to an address (phase 1), reported to
/// CallKit, with its audio through <see cref="AudioIO"/>.
/// </summary>
/// <remarks>
/// <para>A call goes: the microphone permission (asked the first time), CallKit's start action
/// (<see cref="CallKitProvider"/>), where the audio session is set up and the SIP call placed;
/// CallKit then activates the session and the audio engine starts. Answered, the call is
/// reported connected; ended by either side, it's reported ended and the engine stops.</para>
/// <para>If CallKit refuses the call, it goes ahead without it, the app activating the session
/// itself; if CallKit never says the session's active, the app activates it after 3 s. If the
/// engine won't start, or there's no microphone, <see cref="ToneAudio"/> sends a beep instead,
/// so the call still shows what the network does.</para>
/// <para>Everything here runs on the main thread.</para>
/// </remarks>
public sealed class Phone
{
    private const string CodecKey = "codec";
    private const string TestToneKey = "testTone";
    private const string VideoKey = "video";

    public static Phone Shared { get; } = new();

    private readonly AudioIO _audio = new();
    private readonly CallKitProvider? _callKit;
    private NSUuid? _callId;            // The call's CallKit ID while CallKit has it.
    private string? _pendingAddress;    // Between asking CallKit for a call and its start action.
    private bool _starting;
    private bool _ownSession;           // The app activated the audio session, not CallKit.
    private bool _connectedReported;
    private SipCall? _endActionFor;     // The call CallKit's end action ended, so it isn't reported again.
    private SipCall? _endHandled;
    private ToneAudio? _tone;
    private NSTimer? _activationTimer;
    private VideoMode _callVideo;       // The call's video, as it was asked for.

    /// <summary>The call, or the last one.</summary>
    public SipCall? Call { get; private set; }

    /// <summary>The call's video while it has some (phase 2).</summary>
    public VideoCall? Video { get; private set; }

    /// <summary>Video on calls and which way it's done (phase 2's spike). Kept across launches.</summary>
    public VideoMode VideoMode
    {
        get => Enum.TryParse<VideoMode>(NSUserDefaults.StandardUserDefaults.StringForKey(VideoKey), out var m) && m != VideoMode.Native ? m : VideoMode.Off;
        set => NSUserDefaults.StandardUserDefaults.SetString(value.ToString(), VideoKey);
    }

    public Readings? Readings { get; set; }

    /// <summary>The call, mute or the route changed. Raised on any thread.</summary>
    public event Action? Changed;

    public bool InCall => _starting || Call is { State: not CallState.Ended };
    public bool Muted { get; private set; }
    public bool SpeakerOn => _audio.SpeakerOn;
    /// <summary>True when the call's audio is on the earpiece, so the phone's likely at an ear.</summary>
    public bool OnReceiver => _audio.OnReceiver;

    /// <summary>Offer G.722 first (else G.711, PCMU then PCMA). Kept across launches.</summary>
    public bool PreferG722
    {
        get => NSUserDefaults.StandardUserDefaults.StringForKey(CodecKey) == "G722";
        set => NSUserDefaults.StandardUserDefaults.SetString(value ? "G722" : "PCMU", CodecKey);
    }

    /// <summary>Sends a beep in place of the microphone. Kept across launches.</summary>
    public bool TestTone
    {
        get => _audio.SendTone;
        set
        {
            _audio.SendTone = value;
            NSUserDefaults.StandardUserDefaults.SetBool(value, TestToneKey);
            if (InCall) AppLog.Write(value ? "audio: sending the test tone in place of the microphone" : "audio: sending the microphone");
        }
    }

    /// <summary>The codecs offered, in order. The desktop sends the first it has.</summary>
    public IReadOnlyList<AudioFormat> Formats => PreferG722
        ? [new(SDPWellKnownMediaFormatsEnum.G722), new(SDPWellKnownMediaFormatsEnum.PCMU), new(SDPWellKnownMediaFormatsEnum.PCMA)]
        : [new(SDPWellKnownMediaFormatsEnum.PCMU), new(SDPWellKnownMediaFormatsEnum.PCMA)];

    private Phone()
    {
        _audio.SendTone = NSUserDefaults.StandardUserDefaults.BoolForKey(TestToneKey);
        _audio.RouteChanged += () => Changed?.Invoke();
        try
        {
            _callKit = new CallKitProvider(this);
        }
        catch (Exception ex)
        {
            AppLog.Write($"callkit: unavailable ({ex.GetType().Name}: {ex.Message}); calls go without it");
        }
    }

    /// <summary>Calls <paramref name="address"/>.</summary>
    public void Start(string address)
    {
        if (InCall) return;
        if (!SIPURI.TryParse(SipCall.Normalise(address), out var uri) || uri == null)
        {
            AppLog.Write($"\"{address}\" isn't an address to call");
            return;
        }
        _starting = true;
        Changed?.Invoke();
        LocalNetwork.Check("call");

        _callVideo = VideoMode;
        switch (AVAudioApplication.SharedInstance.RecordPermission)
        {
            case AVAudioApplicationRecordPermission.Undetermined:
                AppLog.Write("mic: asking for the microphone");
                AVAudioApplication.RequestRecordPermission(granted => DispatchQueue.MainQueue.DispatchAsync(() =>
                {
                    AppLog.Write(granted ? "mic: allowed" : "mic: not allowed, so the far end will hear the test tone");
                    AskForCamera(address);
                }));
                return;
            case AVAudioApplicationRecordPermission.Denied:
                AppLog.Write("mic: not allowed (Settings › Apps › Softphone › Microphone), so the far end will hear the test tone");
                break;
        }
        AskForCamera(address);
    }

    // For a video call, the camera's permission before the call starts, so iOS asks now.
    private void AskForCamera(string address)
    {
        if (_callVideo == VideoMode.Off)
        {
            Request(address);
            return;
        }
        switch (AVCaptureDevice.GetAuthorizationStatus(AVAuthorizationMediaType.Video))
        {
            case AVAuthorizationStatus.NotDetermined:
                AppLog.Write("camera: asking for the camera");
                AVCaptureDevice.RequestAccessForMediaType(AVAuthorizationMediaType.Video, granted => DispatchQueue.MainQueue.DispatchAsync(() =>
                {
                    AppLog.Write(granted ? "camera: allowed" : "camera: not allowed, so they'll see nothing of ours");
                    Request(address);
                }));
                return;
            case AVAuthorizationStatus.Denied or AVAuthorizationStatus.Restricted:
                AppLog.Write("camera: not allowed (Settings › Apps › Softphone › Camera), so they'll see nothing of ours");
                break;
        }
        Request(address);
    }

    // Asks CallKit for the call; its start action places it.
    private void Request(string address)
    {
        if (_callKit == null)
        {
            Place(address, callKit: false);
            return;
        }
        var id = new NSUuid();
        _callId = id;
        _pendingAddress = address;
        _callKit.Request(new CXStartCallAction(id, new CXHandle(CXHandleType.Generic, address)) { Video = _callVideo != VideoMode.Off }, error =>
        {
            if (error == null) return;
            if (_callId == id) _callId = null;
            _pendingAddress = null;
            AppLog.Write("call: going ahead without CallKit");
            Place(address, callKit: false);
        });
    }

    internal void OnStartCallAction(CXStartCallAction action)
    {
        if (_pendingAddress is not { } address || _callId is not { } id || id.AsString() != action.CallUuid.AsString())
        {
            AppLog.Write("callkit: a start for a call that isn't ours");
            action.Fail();
            return;
        }
        _pendingAddress = null;
        // Before CallKit activates the session.
        AudioIO.ConfigureSession(_callVideo != VideoMode.Off);
        if (Place(address, callKit: true) is not { } call)
        {
            _callId = null;
            action.Fail();
            return;
        }
        action.Fulfill(NSDate.Now);
        _callKit!.Provider.ReportConnectingOutgoingCall(id, NSDate.Now);
        _callKit.Describe(id, address, _callVideo != VideoMode.Off);

        // CallKit has sometimes not said the session's active (PLAN.md section 2): don't wait for ever.
        _activationTimer?.Invalidate();
        _activationTimer = NSTimer.CreateScheduledTimer(3, _ =>
        {
            _activationTimer = null;
            if (Call == call && call.State != CallState.Ended && !_audio.Running)
            {
                AppLog.Write("callkit: the audio session isn't active 3 s on; activating it here");
                ActivateOwnSession();
                StartAudio(call);
            }
        });
    }

    private SipCall? Place(string address, bool callKit)
    {
        _starting = false;
        SipCall call;
        try
        {
            call = new SipCall(address, Formats, UIDevice.CurrentDevice.Name, video: _callVideo != VideoMode.Off);
        }
        catch (Exception ex)
        {
            AppLog.Write($"call: {ex.GetType().Name}: {ex.Message}");
            Changed?.Invoke();
            return null;
        }
        Call = call;
        Muted = false;
        _connectedReported = false;
        _audio.Call = call;
        call.Changed += c => DispatchQueue.MainQueue.DispatchAsync(() => OnCallChanged(c));
        AppLog.Write($"call: offering {string.Join(", ", Formats.Select(f => f.FormatName))}" +
            $"{(_callVideo != VideoMode.Off ? $" and H.264 video, {VideoCall.Describe(_callVideo)}" : "")}{(callKit ? "" : ", without CallKit")}" +
            $"{(TestTone ? "; the test tone in place of the microphone" : "")}");
        if (!callKit)
        {
            AudioIO.ConfigureSession(_callVideo != VideoMode.Off);
            ActivateOwnSession();
            StartAudio(call);
        }
        Changed?.Invoke();
        _ = call.PlaceAsync();
        return call;
    }

    private void StartAudio(SipCall call)
    {
        if (_audio.Running) return;
        bool mic = AVAudioApplication.SharedInstance.RecordPermission == AVAudioApplicationRecordPermission.Granted;
        // Without a microphone, AudioIO sends the test tone itself.
        if (!_audio.Start(mic))
        {
            AppLog.Write("audio: no audio engine, so nothing plays here and the far end hears the test tone");
            _tone ??= new ToneAudio(call);
        }
    }

    private void StopAudio()
    {
        _audio.Stop();
        _audio.Call = null;
        _tone?.Dispose();
        _tone = null;
    }

    private void OnCallChanged(SipCall call)
    {
        if (call != Call) return;
        if (call.State == CallState.Connected && !_connectedReported)
        {
            _connectedReported = true;
            if (_callId is { } id) _callKit?.Provider.ReportConnectedOutgoingCall(id, NSDate.Now);
            Readings?.CallStarted();
            if (call.VideoAgreed && _callVideo != VideoMode.Off) StartVideo(call);
        }
        else if (call.State == CallState.Ended && _endHandled != call)
        {
            _endHandled = call;
            OnEnded(call);
        }
        Changed?.Invoke();
    }

    private void StartVideo(SipCall call)
    {
        try
        {
            var video = new VideoCall(call, _callVideo);
            Video = video;
            video.Start();
        }
        catch (Exception ex)
        {
            AppLog.Write($"video: couldn't start it: {ex.GetType().Name}: {ex.Message}");
            StopVideo();
        }
    }

    private void StopVideo()
    {
        var video = Video;
        Video = null;
        video?.Dispose();
    }

    private void OnEnded(SipCall call)
    {
        _activationTimer?.Invalidate();
        _activationTimer = null;
        StopVideo();
        if (_connectedReported) Readings?.CallEnded();
        StopAudio();
        if (_callId is { } id)
        {
            if (_endActionFor != call)
            {
                var reason = call.EndKind switch
                {
                    CallEnd.Remote => CXCallEndedReason.RemoteEnded,
                    CallEnd.Unanswered => CXCallEndedReason.Unanswered,
                    _ => CXCallEndedReason.Failed,
                };
                _callKit?.Provider.ReportCall(id, NSDate.Now, reason);
            }
            _callId = null;
        }
        if (_ownSession) DeactivateOwnSession();
    }

    /// <summary>Hangs up, or cancels a call that's still ringing.</summary>
    public void End()
    {
        if (_starting && _pendingAddress != null)
        {
            // CallKit took the call but hasn't started it.
            AppLog.Write("call: given up before CallKit started it");
            _starting = false;
            _pendingAddress = null;
            _callId = null;
            Changed?.Invoke();
            return;
        }
        if (Call is not { State: not CallState.Ended } call) return;
        if (_callKit != null && _callId is { } id)
        {
            _callKit.Request(new CXEndCallAction(id), error =>
            {
                // CallKit didn't take it: end the call here.
                if (error != null) call.Hangup();
            });
            return;
        }
        call.Hangup();
    }

    internal void OnEndCallAction(CXEndCallAction action)
    {
        if (Call is { State: not CallState.Ended } call && _callId?.AsString() == action.CallUuid.AsString())
        {
            _endActionFor = call;
            // Apple's order: the audio stops, then the call ends.
            StopAudio();
            call.Hangup();
        }
        else if (_pendingAddress != null)
        {
            _pendingAddress = null;
            _starting = false;
        }
        action.Fulfill(NSDate.Now);
        Changed?.Invoke();
    }

    /// <summary>Mutes or unmutes, through CallKit so its call screen agrees.</summary>
    public void SetMuted(bool muted)
    {
        if (Call is not { State: not CallState.Ended }) return;
        if (_callKit != null && _callId is { } id)
        {
            _callKit.Request(new CXSetMutedCallAction(id, muted), error =>
            {
                if (error != null) ApplyMute(muted);
            });
            return;
        }
        ApplyMute(muted);
    }

    internal void ApplyMute(bool muted)
    {
        // CallKit can perform the same action twice (build 3 logged each mute and unmute twice,
        // a few ms apart), so only a change is logged.
        bool changed = Muted != muted;
        Muted = muted;
        if (Call != null) Call.Muted = muted;
        if (changed) AppLog.Write(muted ? "call: muted" : "call: unmuted");
        Changed?.Invoke();
    }

    public void SetSpeaker(bool on) => _audio.SetSpeaker(on);

    internal void OnAudioSessionActivated()
    {
        _activationTimer?.Invalidate();
        _activationTimer = null;
        if (Call is { State: not CallState.Ended } call) StartAudio(call);
    }

    internal void OnAudioSessionDeactivated() => _audio.Stop();

    internal void OnCallKitReset()
    {
        _pendingAddress = null;
        _starting = false;
        if (Call is { State: not CallState.Ended } call)
        {
            _endActionFor = call;
            call.Hangup("CallKit reset");
        }
        StopAudio();
        _callId = null;
        Changed?.Invoke();
    }

    private void ActivateOwnSession()
    {
        if (!AVAudioSession.SharedInstance().SetActive(true, out var error))
        {
            AppLog.Write($"audio: couldn't activate the session: {error?.LocalizedDescription}");
            return;
        }
        _ownSession = true;
        AppLog.Write("audio: session activated by the app");
    }

    private void DeactivateOwnSession()
    {
        _ownSession = false;
        if (!AVAudioSession.SharedInstance().SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out var error))
            AppLog.Write($"audio: couldn't deactivate the session: {error?.LocalizedDescription}");
    }
}
