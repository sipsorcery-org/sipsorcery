using CallKit;
using CoreFoundation;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The call as iOS sees it: CallKit's provider (what the system tells the app to do: start, end,
/// mute, and when the audio session is active) and call controller (what the app asks the system
/// for). With the call reported, its audio session is the system's call session: it carries on
/// with the phone locked, shows in the status bar and the Dynamic Island, and the lock screen's
/// call screen ends and mutes it.
/// </summary>
/// <remarks>
/// Two calls, as on the phone: one active and one on hold, either of ours or one of ours and a
/// cellular call. No merging, and not in the phone's recents; a third call goes ahead without
/// CallKit. Hold and the keypad on CallKit's screen do what the page's do. The delegate's methods
/// run on the main thread and hand over to <see cref="CallCenter"/>.
/// </remarks>
public sealed class CallKitProvider : CXProviderDelegate
{
    private readonly CallCenter _phone;
    private readonly CXCallController _controller = new();

    public CXProvider Provider { get; }

    public CallKitProvider(CallCenter phone)
    {
        _phone = phone;
        var config = new CXProviderConfiguration
        {
            // CallKit is told when a call has video.
            SupportsVideo = true,
            MaximumCallGroups = 2,
            MaximumCallsPerCallGroup = 1,
            IncludesCallsInRecents = false,
            SupportedHandleTypes = new NSSet<NSNumber>(NSNumber.FromInt64((long)CXHandleType.Generic)),
        };
        // The app's glyph on the call screen's button back to the app (make-icon.py).
        if (NSData.FromFile(Path.Combine(NSBundle.MainBundle.BundlePath, "CallKitIcon.png")) is { } icon)
            config.IconTemplateImageData = icon;
        else
            AppLog.Write("callkit: CallKitIcon.png isn't in the app; the call screen's app button has no icon");
        Provider = new CXProvider(config);
        Provider.SetDelegate(this, DispatchQueue.MainQueue);
    }

    /// <summary>
    /// Asks the system for <paramref name="action"/>; <paramref name="done"/> gets the error, or
    /// null once the system has taken it (the provider's method for it follows), on the main thread.
    /// </summary>
    public void Request(CXCallAction action, Action<NSError?> done)
    {
        _controller.RequestTransaction(action, error =>
        {
            if (error != null)
                AppLog.Write($"callkit: {Name(action)} refused: {Reason(error)}");
            DispatchQueue.MainQueue.DispatchAsync(() => done(error));
        });
    }

    // CallKit's refusals carry only a number: name it, and say what to do about the usual one.
    private static string Reason(NSError error)
    {
        if (error.Domain != "com.apple.CallKit.error.requesttransaction") return $"{error.LocalizedDescription} ({error.Domain} {error.Code})";
        var code = (CXErrorCodeRequestTransactionError)(long)error.Code;
        return code == CXErrorCodeRequestTransactionError.Unentitled
            ? $"{code}: CallKit needs the voip background mode in Info.plist"
            : $"{code} ({error.Code})";
    }

    /// <summary>A call ringing here, for the system's incoming call screen; <paramref name="done"/> gets the error, or null, on the main thread.</summary>
    public void ReportIncoming(NSUuid id, string name, bool video, Action<NSError?> done) =>
        Provider.ReportNewIncomingCall(id, Update(name, video), error =>
        {
            if (error != null) AppLog.Write($"callkit: the incoming call refused: {error.LocalizedDescription} ({error.Domain} {error.Code})");
            DispatchQueue.MainQueue.DispatchAsync(() => done(error));
        });

    /// <summary>Shows the call's name and what it can do: hold and the keypad, but not merging.</summary>
    public void Describe(NSUuid id, string name, bool video = false) => Provider.ReportCall(id, Update(name, video));

    private static CXCallUpdate Update(string name, bool video)
    {
        return new CXCallUpdate
        {
            LocalizedCallerName = name,
            RemoteHandle = new CXHandle(CXHandleType.Generic, name),
            HasVideo = video,
            SupportsHolding = true,
            SupportsGrouping = false,
            SupportsUngrouping = false,
            SupportsDtmf = true,
        };
    }

    public override void DidBegin(CXProvider provider) => AppLog.Detail("callkit: provider ready");

    public override void DidReset(CXProvider provider)
    {
        AppLog.Write("callkit: reset (the system ended our calls)");
        _phone.OnCallKitReset();
    }

    public override void PerformStartCallAction(CXProvider provider, CXStartCallAction action)
    {
        AppLog.Write("callkit: start the call");
        _phone.OnStartCallAction(action);
    }

    public override void PerformAnswerCallAction(CXProvider provider, CXAnswerCallAction action)
    {
        AppLog.Write("callkit: answer the call");
        _phone.OnAnswerCallAction(action);
    }

    public override void PerformEndCallAction(CXProvider provider, CXEndCallAction action)
    {
        AppLog.Write("callkit: end the call");
        _phone.OnEndCallAction(action);
    }

    public override void PerformSetMutedCallAction(CXProvider provider, CXSetMutedCallAction action)
    {
        _phone.ApplyMute(action.CallUuid, action.Muted);
        action.Fulfill();
    }

    public override void PerformSetHeldCallAction(CXProvider provider, CXSetHeldCallAction action)
    {
        AppLog.Write($"callkit: {(action.OnHold ? "hold" : "resume")} the call");
        _phone.OnSetHeldCallAction(action);
    }

    public override void PerformPlayDtmfCallAction(CXProvider provider, CXPlayDtmfCallAction action)
    {
        AppLog.Write($"callkit: keypad {action.Digits}");
        _phone.OnPlayDtmfCallAction(action);
    }

    public override void DidActivateAudioSession(CXProvider provider, AVFoundation.AVAudioSession audioSession)
    {
        AppLog.Write("callkit: audio session active");
        _phone.OnAudioSessionActivated();
    }

    public override void DidDeactivateAudioSession(CXProvider provider, AVFoundation.AVAudioSession audioSession)
    {
        AppLog.Write("callkit: audio session inactive");
        _phone.OnAudioSessionDeactivated();
    }

    public override void TimedOutPerformingAction(CXProvider provider, CXAction action) =>
        AppLog.Write($"callkit: timed out doing {Name(action)}");

    private static string Name(CXAction action) => action switch
    {
        CXStartCallAction => "start",
        CXEndCallAction => "end",
        CXAnswerCallAction => "answer",
        CXSetMutedCallAction m => m.Muted ? "mute" : "unmute",
        CXSetHeldCallAction h => h.OnHold ? "hold" : "resume",
        CXPlayDtmfCallAction => "keypad",
        _ => action.GetType().Name,
    };
}
