using AVFoundation;
using CallKit;
using CoreFoundation;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The shared <see cref="Phone"/>'s calls as iOS sees them: each one reported to CallKit, the
/// audio session CallKit activates for them, and the native audio and video of the call that has
/// the microphone and speaker (<see cref="Focus"/>: the connected call not on hold).
/// </summary>
/// <remarks>
/// <para>The page places, answers and ends calls through the shared host as on the desktop;
/// <see cref="IosHost"/> sends its answer and hang-up through CallKit (<see cref="Answer"/>,
/// <see cref="End"/>), so the system's call screen agrees. A call the page placed is then reported:
/// CallKit's start action sets the audio session up, CallKit activates it, and the audio engine
/// starts. The lock screen's End and Mute come back here from CallKit.</para>
/// <para>If CallKit refuses a call (one past the calls it's told the app has), it goes ahead
/// without it, the app activating the session itself; if CallKit never says the session's
/// active, the app activates it after 3 s. If the engine won't start, <see cref="ToneAudio"/>
/// sends a beep instead, so the call still shows what the network does.</para>
/// <para>Everything here runs on the main thread.</para>
/// </remarks>
public sealed partial class CallCenter
{
    private readonly Phone _phone;
    private readonly AudioIO _audio = new();
    private readonly CallKitProvider? _callKit;
    private readonly Dictionary<string, Tracked> _calls = new();
    private bool _ownSession;           // The app activated the audio session, not CallKit.
    private bool _anyConnected;
    private bool _nextVideo;            // The call being dialled is a video call (from the page's dial).
    private ToneAudio? _tone;
    private QuietAudio? _quiet;
    private volatile (CallAudio Audio, bool Music)[] _quietCalls = [];
    private NSTimer? _activationTimer;

    private sealed class Tracked
    {
        public required Phone.Call Call;
        public NSUuid? CallKitId;
        public Phone.CallState Seen = Phone.CallState.Idle;
        public bool Video;
        public bool EndedByCallKit;
        // On hold as CallKit last heard it (from the page, or its own screen).
        public bool CallKitHeld;
        // The page's mute (or CallKit's) and camera button, for this call.
        public bool Muted, CamOn = true;
        // The page's answer or hang-up, waiting for CallKit's action to do it.
        public Func<Task>? PendingAnswer, PendingEnd;
    }

    /// <summary>The media with the microphone and speaker: the connected call not on hold.</summary>
    public NativeCallMedia? Focus { get; private set; }

    /// <summary>The call <see cref="Focus"/> is the media of.</summary>
    public string? FocusId { get; private set; }

    /// <summary>The focus moved (or went): on the main thread.</summary>
    public event Action? FocusChanged;

    /// <summary>A call was muted or unmuted from CallKit's screen (or the page, through it): its id. On the main thread.</summary>
    public event Action<string, bool>? MuteChanged;

    /// <summary>The focused call's video while it has some.</summary>
    public VideoCall? Video { get; private set; }

    /// <summary>The page's Self view: our camera in the corner of the call's video.</summary>
    public bool SelfView { get; private set; } = true;

    public Readings? Readings { get; set; }

    /// <summary>The focused call's video started or stopped. On the main thread.</summary>
    public event Action<VideoCall?>? VideoChanged;

    public bool SpeakerOn => _audio.SpeakerOn;

    /// <summary>The audio route changed (a headset, the speaker, CallKit's speaker button): on the main thread.</summary>
    public event Action? RouteChanged;

    public CallCenter(Phone phone)
    {
        _phone = phone;
        _audio.RouteChanged += () =>
        {
            AppLog.Detail($"audio: route {AudioIO.Route()}");
            DispatchQueue.MainQueue.DispatchAsync(() => RouteChanged?.Invoke());
        };
        try
        {
            _callKit = new CallKitProvider(this);
        }
        catch (Exception ex)
        {
            AppLog.Write($"callkit: unavailable ({ex.GetType().Name}: {ex.Message}); calls go without it");
        }
        phone.Changed += () => DispatchQueue.MainQueue.DispatchAsync(Sync);
        phone.MediaNative += (_, _) => DispatchQueue.MainQueue.DispatchAsync(Sync);
    }

    /// <summary>The page is placing a call: with video or not, for CallKit and the audio session.</summary>
    public void Dialling(bool video) => _nextVideo = video;

    // ---- Following the shared Phone's calls ----

    private void Sync()
    {
        var calls = _phone.Calls;
        foreach (var c in calls)
        {
            if (!_calls.TryGetValue(c.Id, out var t))
            {
                if (!c.Live) continue;   // ended before it was seen
                t = new Tracked { Call = c };
                _calls[c.Id] = t;
                Began(t);
            }
            if (t.Seen == c.State) continue;
            var was = t.Seen;
            t.Seen = c.State;
            if (c.State == Phone.CallState.Connected && was != Phone.CallState.Connected) Connected(t);
            else if (c.State == Phone.CallState.Ended) Ended(t);
        }
        foreach (var t in _calls.Values) SyncHold(t);
        CheckPushed();
        // Calls the Phone has stopped listing: ended, if that wasn't seen.
        foreach (var id in _calls.Keys.Where(id => !calls.Any(c => c.Id == id)).ToList())
        {
            var t = _calls[id];
            if (t.Seen != Phone.CallState.Ended)
            {
                t.Seen = Phone.CallState.Ended;
                Ended(t);
            }
            _calls.Remove(id);
        }
        UpdateFocus();
    }

    private void Began(Tracked t)
    {
        var c = t.Call;
        if (c.Outgoing)
        {
            t.Video = _nextVideo;
            _nextVideo = false;
            LocalNetwork.Check("call");
            if (_callKit == null)
            {
                UseOwnSession(t.Video);
                return;
            }
            var id = new NSUuid();
            t.CallKitId = id;
            _callKit.Request(new CXStartCallAction(id, new CXHandle(CXHandleType.Generic, c.Remote)) { Video = t.Video }, error =>
            {
                if (error == null) return;
                t.CallKitId = null;
                AppLog.Write($"call {c.Id}: going ahead without CallKit");
                if (c.Live) UseOwnSession(t.Video);
            });
        }
        else
        {
            t.Video = c.IncomingVideo;
            if (_callKit == null) return;
            // Announced by a push: that's its CallKit call (CallCenterPush.cs).
            if (TakePushed(t)) return;
            // From the Call-ID, as a push for it would be, so a push after the INVITE adds nothing.
            var id = c.SipCallId is { } sipCallId ? UuidFor(sipCallId) : new NSUuid();
            t.CallKitId = id;
            _callKit.ReportIncoming(id, c.Remote, t.Video, error =>
            {
                if (error == null) return;
                t.CallKitId = null;
                AppLog.Write($"call {c.Id}: ringing without CallKit");
            });
        }
    }

    private void Connected(Tracked t)
    {
        if (t.Call.Outgoing && t.CallKitId is { } id) _callKit?.Provider.ReportConnectedOutgoingCall(id, NSDate.Now);
        if (!_anyConnected)
        {
            _anyConnected = true;
            Readings?.CallStarted();
        }
    }

    // The page's hold and resume (or switching calls, which holds the other) to CallKit, so its
    // screen agrees and the system knows which call is active. CallKit's own (its screen's hold,
    // or the hold of ours when a cellular call is answered) comes the other way, to
    // OnSetHeldCallAction, which sets CallKitHeld first, so it isn't sent back.
    private void SyncHold(Tracked t)
    {
        var c = t.Call;
        if (t.CallKitId is not { } ckId || _callKit == null || c.State != Phone.CallState.Connected || c.Held == t.CallKitHeld) return;
        bool held = c.Held;
        t.CallKitHeld = held;
        _callKit.Request(new CXSetHeldCallAction(ckId, held), _ => { });
        // CallKit takes the audio session away while every call's held, and gives it back on a
        // resume; if it doesn't, the app takes it.
        if (!held) WaitForActivation();
    }

    private void Ended(Tracked t)
    {
        var c = t.Call;
        if (t.CallKitId is { } id && !t.EndedByCallKit)
        {
            var reason = c.EndReason == "They hung up" ? CXCallEndedReason.RemoteEnded
                : c.FailureResponse is { } failure && (failure.StartsWith("408") || failure.StartsWith("480") || failure.StartsWith("487")) ? CXCallEndedReason.Unanswered
                : c.FailureResponse != null ? CXCallEndedReason.Failed
                : CXCallEndedReason.RemoteEnded;
            _callKit?.Provider.ReportCall(id, NSDate.Now, reason);
        }
        t.CallKitId = null;
        if (_calls.Values.Any(x => x != t && x.Call.Live)) return;
        // The last call's over.
        _activationTimer?.Invalidate();
        _activationTimer = null;
        StopAudio();
        _quiet?.Dispose();
        _quiet = null;
        _quietCalls = [];
        if (_anyConnected)
        {
            _anyConnected = false;
            Readings?.CallEnded();
        }
        if (_ownSession) DeactivateOwnSession();
    }

    // The microphone and speaker go to the connected call that isn't on hold (the page holds the
    // others); its video, if it has some, to the screen.
    private void UpdateFocus()
    {
        var connected = _phone.Calls.Where(c => c.State == Phone.CallState.Connected && c.Media is NativeCallMedia { CallAudio.Live: true }).ToList();
        var candidates = connected.Where(c => !c.Held).Select(c => (NativeCallMedia)c.Media!).ToList();
        var focus = Focus is { } current && candidates.Contains(current) ? current : candidates.FirstOrDefault();
        var focusCall = connected.FirstOrDefault(c => c.Media == focus);

        // The rest send music (held, with music on hold) or silence.
        _quietCalls = connected.Where(c => c != focusCall)
            .Select(c => (((NativeCallMedia)c.Media!).CallAudio!, c.Held && c.HoldMode != "sip")).ToArray();
        if (_quietCalls.Length > 0) _quiet ??= new QuietAudio(() => _quietCalls);
        else
        {
            _quiet?.Dispose();
            _quiet = null;
        }

        if (focus == Focus) return;
        if (Focus?.CallAudio is { } was)
        {
            was.Sent.On = was.Heard.On = false;
        }
        Focus = focus;
        FocusId = focusCall?.Id;
        var tracked = FocusId != null ? _calls.GetValueOrDefault(FocusId) : null;
        if (focus?.CallAudio is { } audio) audio.Muted = tracked?.Muted ?? false;
        _audio.Call = focus?.CallAudio;
        AppLog.Write(focus == null ? "audio: no call has the microphone" : $"audio: the microphone and speaker to {focus.Describe()}");

        Video?.Dispose();
        Video = null;
        if (focus?.Video != null)
        {
            try
            {
                Video = new VideoCall(focus, VideoMode.Native);
                Video.Start();
                Video.Path.CameraOn = tracked?.CamOn ?? true;
                Video.Path.SelfView = SelfView;
            }
            catch (Exception ex)
            {
                AppLog.Write($"video: couldn't start it: {ex.GetType().Name}: {ex.Message}");
                Video?.Dispose();
                Video = null;
            }
        }
        VideoChanged?.Invoke(Video);
        FocusChanged?.Invoke();
    }

    // ---- The page's mute and camera ----

    /// <summary>The page's Self view, shown or hidden. What's sent doesn't change.</summary>
    public void SetSelfView(bool on)
    {
        if (SelfView == on) return;
        SelfView = on;
        if (Video != null) Video.Path.SelfView = on;
        AppLog.Write($"self view {(on ? "on" : "off")}");
    }

    /// <summary>
    /// A call's microphone and camera as the page has them (mute, privacy mode, the camera
    /// button). Mute goes through CallKit, so its screen agrees; it comes back as <see cref="ApplyMute"/>.
    /// </summary>
    public void SetPageMedia(string id, bool muted, bool camOn)
    {
        if (!_calls.TryGetValue(id, out var t)) return;
        if (t.CamOn != camOn)
        {
            t.CamOn = camOn;
            if (FocusId == id && Video != null) Video.Path.CameraOn = camOn;
            AppLog.Write($"call {id}: camera {(camOn ? "on" : "off")}");
        }
        if (t.Muted == muted) return;
        if (t.CallKitId is { } ckId && _callKit != null)
        {
            _callKit.Request(new CXSetMutedCallAction(ckId, muted), error =>
            {
                if (error != null) SetMuted(t, muted);   // CallKit wouldn't: muted anyway
            });
        }
        else SetMuted(t, muted);
    }

    private void SetMuted(Tracked t, bool muted)
    {
        if (t.Muted == muted) return;
        t.Muted = muted;
        if (t.Call.Media is NativeCallMedia { CallAudio: { } audio }) audio.Muted = muted;
        AppLog.Write($"call {t.Call.Id}: {(muted ? "muted" : "unmuted")}");
        MuteChanged?.Invoke(t.Call.Id, muted);
    }

    // ---- The page's answer and hang-up, through CallKit ----

    /// <summary>
    /// The page answers a ringing call: through CallKit's answer action, so the system knows,
    /// which runs <paramref name="answer"/>. Without CallKit, answered at once.
    /// </summary>
    public async Task Answer(string id, Func<Task> answer)
    {
        if (!_calls.TryGetValue(id, out var t) || t.CallKitId is not { } ckId || _callKit == null)
        {
            UseOwnSession(t?.Video ?? false);
            await answer();
            return;
        }
        t.PendingAnswer = answer;
        _callKit.Request(new CXAnswerCallAction(ckId), error =>
        {
            if (error == null) return;
            t.PendingAnswer = null;
            UseOwnSession(t.Video);
            Run(answer, $"call {id}: answering");
        });
    }

    /// <summary>The page ends a call: through CallKit's end action, which runs <paramref name="end"/>. Without CallKit, at once.</summary>
    public async Task End(string id, Func<Task> end)
    {
        if (!_calls.TryGetValue(id, out var t) || t.CallKitId is not { } ckId || _callKit == null)
        {
            await end();
            return;
        }
        t.PendingEnd = end;
        _callKit.Request(new CXEndCallAction(ckId), error =>
        {
            if (error == null) return;
            t.PendingEnd = null;
            Run(end, $"call {id}: ending");
        });
    }

    // The page's answer or hang-up, when CallKit wouldn't take it: done anyway, any failure logged.
    private static async void Run(Func<Task> action, string what)
    {
        try { await action(); }
        catch (Exception ex) { AppLog.Write($"{what}: {ex.GetType().Name}: {ex.Message}"); }
    }

    // ---- CallKit's actions (CallKitProvider) ----

    private Tracked? ByCallKit(NSUuid id) => _calls.Values.FirstOrDefault(t => t.CallKitId?.AsString() == id.AsString());

    internal void OnStartCallAction(CXStartCallAction action)
    {
        if (ByCallKit(action.CallUuid) is not { } t || !t.Call.Live)
        {
            AppLog.Write("callkit: a start for a call that isn't going");
            action.Fail();
            return;
        }
        // Before CallKit activates the session.
        AudioIO.ConfigureSession(t.Video);
        action.Fulfill(NSDate.Now);
        _callKit!.Provider.ReportConnectingOutgoingCall(action.CallUuid, NSDate.Now);
        _callKit.Describe(action.CallUuid, t.Call.Remote, t.Video);
        WaitForActivation();
    }

    internal async void OnAnswerCallAction(CXAnswerCallAction action)
    {
        if (AnswerPushed(action)) return;
        if (ByCallKit(action.CallUuid) is not { } t || t.Call.State != Phone.CallState.Ringing)
        {
            action.Fail();
            return;
        }
        AudioIO.ConfigureSession(t.Video);
        var answer = t.PendingAnswer ?? (() => _phone.AnswerAsync(t.Call.Id));
        t.PendingAnswer = null;
        action.Fulfill();
        WaitForActivation();
        try { await answer(); }
        catch (Exception ex) { AppLog.Write($"call {t.Call.Id}: answering: {ex.GetType().Name}: {ex.Message}"); }
    }

    internal async void OnEndCallAction(CXEndCallAction action)
    {
        if (EndPushedByCallKit(action)) return;
        if (ByCallKit(action.CallUuid) is { } t)
        {
            t.EndedByCallKit = true;
            var c = t.Call;
            var end = t.PendingEnd ?? (() =>
            {
                if (c.State == Phone.CallState.Ringing && !c.Outgoing) _phone.Decline(c.Id);
                else _phone.Hangup(c.Id);
                return Task.CompletedTask;
            });
            t.PendingEnd = null;
            // Apple's order: the audio stops, then the call ends.
            if (Focus != null && c.Media == Focus) _audio.Call = null;
            try { await end(); }
            catch (Exception ex) { AppLog.Write($"call {c.Id}: ending: {ex.GetType().Name}: {ex.Message}"); }
        }
        action.Fulfill(NSDate.Now);
    }

    // CallKit's hold: its screen's button, swapping calls there, or the system holding ours to
    // answer a cellular call. The page shows it from the call's state, and the held call sends
    // music or silence (UpdateFocus) or is held by SIP, as the account says.
    internal void OnSetHeldCallAction(CXSetHeldCallAction action)
    {
        if (ByCallKit(action.CallUuid) is not { } t || t.Call.State != Phone.CallState.Connected)
        {
            action.Fail();
            return;
        }
        t.CallKitHeld = action.OnHold;
        _phone.Hold(t.Call.Id, action.OnHold);
        action.Fulfill();
    }

    // CallKit's keypad: each digit sent as the page's keypad sends it (RFC 4733, or SIP INFO).
    internal async void OnPlayDtmfCallAction(CXPlayDtmfCallAction action)
    {
        if (ByCallKit(action.CallUuid) is not { } t || t.Call.State != Phone.CallState.Connected)
        {
            action.Fail();
            return;
        }
        action.Fulfill();
        foreach (char digit in action.Digits)
        {
            try { await _phone.SendDtmf(t.Call.Id, digit.ToString()); }
            catch (Exception ex)
            {
                AppLog.Write($"call {t.Call.Id}: keypad '{digit}': {ex.GetType().Name}: {ex.Message}");
                break;
            }
        }
    }

    // CallKit's mute: its screen's button, or the page's through it. CallKit can perform the same
    // action twice, a few ms apart; only a change counts.
    internal void ApplyMute(NSUuid id, bool muted)
    {
        if (ByCallKit(id) is { } t) SetMuted(t, muted);
    }

    internal void OnAudioSessionActivated()
    {
        _sessionActive = true;
        _activationTimer?.Invalidate();
        _activationTimer = null;
        if (_calls.Values.Any(t => t.Call.Live)) StartAudio();
    }

    internal void OnAudioSessionDeactivated()
    {
        _sessionActive = false;
        StopAudio();
    }

    internal void OnCallKitReset()
    {
        // CallKit has ended them already.
        foreach (var pushed in _pushed.ToList())
        {
            pushed.Ended = true;
            EndPushed(pushed, CXCallEndedReason.Failed);
        }
        foreach (var t in _calls.Values.Where(t => t.Call.Live))
        {
            t.EndedByCallKit = true;
            t.CallKitId = null;
            _phone.Hangup(t.Call.Id, "CallKit reset");
        }
        StopAudio();
    }

    // CallKit has sometimes not said the session's active (PLAN.md section 2): don't wait for ever.
    private void WaitForActivation()
    {
        _activationTimer?.Invalidate();
        _activationTimer = NSTimer.CreateScheduledTimer(3, _ =>
        {
            _activationTimer = null;
            if (!_audio.Running && _calls.Values.Any(t => t.Call.Live))
            {
                AppLog.Write("callkit: the audio session isn't active 3 s on; activating it here");
                UseOwnSession(_calls.Values.Any(t => t.Call.Live && t.Video));
            }
        });
    }

    // ---- The audio session and engine ----

    private void UseOwnSession(bool video)
    {
        if (!_ownSession)
        {
            AudioIO.ConfigureSession(video);
            if (!AVAudioSession.SharedInstance().SetActive(true, out var error))
            {
                AppLog.Write($"audio: couldn't activate the session: {error?.LocalizedDescription}");
                return;
            }
            _ownSession = true;
            AppLog.Write("audio: session activated by the app");
        }
        StartAudio();
    }

    private void DeactivateOwnSession()
    {
        _ownSession = false;
        if (!AVAudioSession.SharedInstance().SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out var error))
            AppLog.Write($"audio: couldn't deactivate the session: {error?.LocalizedDescription}");
    }

    private void StartAudio()
    {
        if (_audio.Running) return;
        bool mic = AVAudioApplication.SharedInstance.RecordPermission == AVAudioApplicationRecordPermission.Granted;
        // Without a microphone, AudioIO sends the test tone itself.
        if (!_audio.Start(mic))
        {
            AppLog.Write("audio: no audio engine, so nothing plays here and the far end hears the test tone");
            _tone ??= new ToneAudio(() => Focus?.CallAudio);
        }
    }

    private void StopAudio()
    {
        _audio.Stop();
        _tone?.Dispose();
        _tone = null;
    }

    public void SetSpeaker(bool on) => _audio.SetSpeaker(on);
}
