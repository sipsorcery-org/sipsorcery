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
/// Phase 1 is one outgoing call at a time, with no hold, grouping or keypad, and not in the
/// phone's recents. The delegate's methods run on the main thread and hand over to
/// <see cref="Phone"/>.
/// </remarks>
public sealed class CallKitProvider : CXProviderDelegate
{
    private readonly Phone _phone;
    private readonly CXCallController _controller = new();

    public CXProvider Provider { get; }

    public CallKitProvider(Phone phone)
    {
        _phone = phone;
        var config = new CXProviderConfiguration
        {
            // Phase 2's video calls (the spike): CallKit is told a call has video.
            SupportsVideo = true,
            MaximumCallGroups = 1,
            MaximumCallsPerCallGroup = 1,
            IncludesCallsInRecents = false,
            SupportedHandleTypes = new NSSet<NSNumber>(NSNumber.FromInt64((long)CXHandleType.Generic)),
        };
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

    /// <summary>Shows the call's name and what it can do (no hold, no keypad in phase 1).</summary>
    public void Describe(NSUuid id, string name, bool video = false)
    {
        var update = new CXCallUpdate
        {
            LocalizedCallerName = name,
            RemoteHandle = new CXHandle(CXHandleType.Generic, name),
            HasVideo = video,
            SupportsHolding = false,
            SupportsGrouping = false,
            SupportsUngrouping = false,
            SupportsDtmf = false,
        };
        Provider.ReportCall(id, update);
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

    public override void PerformEndCallAction(CXProvider provider, CXEndCallAction action)
    {
        AppLog.Write("callkit: end the call");
        _phone.OnEndCallAction(action);
    }

    public override void PerformSetMutedCallAction(CXProvider provider, CXSetMutedCallAction action)
    {
        _phone.ApplyMute(action.Muted);
        action.Fulfill();
    }

    public override void PerformSetHeldCallAction(CXProvider provider, CXSetHeldCallAction action)
    {
        // Not in phase 1: the call says it can't be held, so this shouldn't come.
        AppLog.Write($"callkit: {(action.OnHold ? "hold" : "resume")} asked for; not supported yet");
        action.Fail();
    }

    public override void PerformPlayDtmfCallAction(CXProvider provider, CXPlayDtmfCallAction action)
    {
        AppLog.Write($"callkit: keypad {action.Digits} asked for; not supported yet");
        action.Fail();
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
        CXSetMutedCallAction m => m.Muted ? "mute" : "unmute",
        _ => action.GetType().Name,
    };
}
