using System.Security.Cryptography;
using System.Text;
using CallKit;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Calls announced by a VoIP push (<see cref="VoipPush"/>), before their INVITE is here: each push
/// rings through CallKit at once, as iOS requires, SIP wakes and registers, and the INVITE the
/// server then sends takes over the CallKit call (PLAN.md section 3, What the phone does).
/// </summary>
/// <remarks>
/// <para>The push names the INVITE's Call-ID (the server's half: PLAN.md section 3, The push), and
/// every incoming call's CallKit ID is made from its Call-ID (<see cref="UuidFor"/>), so a push and
/// its INVITE are one CallKit call whichever comes first, and a push for a call already ringing
/// reports nothing new. A push without a Call-ID, or one whose INVITE has another, is matched to the
/// next INVITE.</para>
/// <para>Answered before the INVITE: CallKit's answer is taken at once, and the INVITE's answered
/// when it comes. Ended before it: SIP stays open for the INVITE, which gets 486 Busy Here. No
/// INVITE (the caller gave up while the phone woke): the CallKit call ends as unanswered 10 s after
/// an account's registered, or 30 s after the push. Until then <see cref="WaitingForPush"/> keeps
/// SIP open in the background.</para>
/// </remarks>
public sealed partial class CallCenter
{
    private const double AfterRegisteredSeconds = 10, PushWaitSeconds = 30;

    private readonly List<PushedCall> _pushed = new();
    private bool _sessionActive;   // CallKit (or the app) has the audio session active

    private sealed class PushedCall
    {
        public required NSUuid CallKitId;
        public string? SipCallId;
        public required string Name;
        public bool Video;
        // The user answered it on CallKit's screen before its INVITE came.
        public bool Answered;
        // Over on CallKit's screen (the user ended it, CallKit wouldn't ring it, or it was given
        // up on), though its INVITE may still come, to be turned away.
        public bool Ended;
        // CallKit wouldn't ring it (Focus, the block list, too many calls).
        public bool Refused;
        public NSTimer? Wait, AfterRegistered;
    }

    /// <summary>A push's INVITE is still to come (to be answered, or turned away): SIP mustn't close for the background.</summary>
    public bool WaitingForPush => _pushed.Count > 0;

    /// <summary>A push arrived: SIP should open and register (on the main thread).</summary>
    public event Action? PushArrived;

    /// <summary>A pushed call's wait is over (its INVITE came, or it ended): on the main thread.</summary>
    public event Action? PushWaitOver;

    /// <summary>
    /// The CallKit ID for an incoming call's SIP Call-ID: the same for the push and the INVITE.
    /// A name-based UUID (version 5's layout, from SHA-256).
    /// </summary>
    internal static NSUuid UuidFor(string sipCallId)
    {
        var b = SHA256.HashData(Encoding.UTF8.GetBytes("sip-call-id:" + sipCallId))[..16];
        b[6] = (byte)((b[6] & 0x0F) | 0x50);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        return new NSUuid(b);
    }

    /// <summary>
    /// A VoIP push: reported to CallKit before <paramref name="completion"/>, which must come
    /// before PushKit's handler returns or iOS ends the app, and stops pushing to it after a few
    /// times. On the main thread.
    /// </summary>
    /// <remarks>
    /// The payload, from the server (PLAN.md section 3, The push):
    /// <c>{"sip": {"call-id": "…", "from": "sip:…", "name": "…", "to": "sip:…", "video": false}}</c>,
    /// every field optional.
    /// </remarks>
    public void ReportPushCall(NSDictionary payload, Action completion)
    {
        var sip = payload["sip"] as NSDictionary;
        string? Text(string key) => (sip?[key] as NSString)?.ToString() is { Length: > 0 } v ? v : null;
        var callId = Text("call-id");
        var from = Text("from");
        var name = Text("name") is { } n ? (from != null ? $"{n} <{from}>" : n) : from ?? "Incoming call";
        bool video = (sip?["video"] as NSNumber)?.BoolValue ?? false;
        AppLog.Write($"push: a call from {name}{(video ? ", video" : "")}{(callId != null ? $" (Call-ID {callId})" : ", no Call-ID")}, to {Text("to") ?? "?"}");

        if (_callKit == null)
        {
            // Nothing can be reported: iOS will end the app for it.
            AppLog.Write("push: no CallKit, so the push can't be reported");
            completion();
            return;
        }

        // Its INVITE came first: reported again with the same ID, which CallKit refuses as a call
        // it has, and that's all. If CallKit didn't take the INVITE's call, this is another try.
        if (callId != null && _calls.Values.FirstOrDefault(t => t.Call.SipCallId == callId && t.Call.Live) is { } ringing)
        {
            AppLog.Write($"push: for call {ringing.Call.Id}, already ringing here");
            var id = ringing.CallKitId ?? UuidFor(callId);
            _callKit.ReportIncoming(id, ringing.Call.Remote, ringing.Video, error =>
            {
                if (error == null && ringing.CallKitId == null && ringing.Call.Live) ringing.CallKitId = id;
                completion();
            });
            return;
        }
        // A second push for the same call: the same.
        if (callId != null && _pushed.FirstOrDefault(p => p.SipCallId == callId) is { } again)
        {
            AppLog.Write("push: again, for a call its first push is ringing");
            _callKit.ReportIncoming(again.CallKitId, name, video, _ => completion());
            return;
        }

        // Before the first unlock after a restart the passwords can't be read, so nothing can
        // register: it's reported (which is what iOS asks) and ended.
        bool canRegister = AppData.Secrets is not KeychainProtector { Readable: false };
        var pushed = new PushedCall { CallKitId = callId != null ? UuidFor(callId) : new NSUuid(), SipCallId = callId, Name = name, Video = video };
        _pushed.Add(pushed);
        _callKit.ReportIncoming(pushed.CallKitId, name, video, error =>
        {
            if (error != null && !pushed.Ended)
            {
                pushed.Refused = pushed.Ended = true;
                AppLog.Write("push: CallKit didn't ring it, so its INVITE will be turned away");
            }
            completion();
            if (!canRegister)
            {
                AppLog.Write("push: the phone hasn't been unlocked since it restarted, so the accounts can't register to take the call");
                EndPushed(pushed, CXCallEndedReason.Failed);
            }
        });
        if (!canRegister) return;

        pushed.Wait = NSTimer.CreateScheduledTimer(PushWaitSeconds, _ =>
        {
            pushed.Wait = null;
            if (!pushed.Ended) AppLog.Write($"push: no INVITE {PushWaitSeconds:0} s after the push, so the call's ended");
            EndPushed(pushed, CXCallEndedReason.Unanswered);
        });
        PushArrived?.Invoke();
        CheckPushed();
    }

    // On every change to the Phone (Sync): once an account has registered after the push, the
    // server has what it needs to send the INVITE, so it's given AfterRegisteredSeconds more.
    private void CheckPushed()
    {
        if (!_pushed.Any(p => p.AfterRegistered == null)) return;
        if (!_phone.Registrations.Any(r => r.State == "registered")) return;
        foreach (var pushed in _pushed.Where(p => p.AfterRegistered == null))
        {
            pushed.AfterRegistered = NSTimer.CreateScheduledTimer(AfterRegisteredSeconds, _ =>
            {
                pushed.AfterRegistered = null;
                if (!pushed.Ended)
                    AppLog.Write($"push: no INVITE {AfterRegisteredSeconds:0} s after registering (the caller gave up, or the server didn't send it), so the call's ended");
                EndPushed(pushed, CXCallEndedReason.Unanswered);
            });
        }
    }

    // The wait for a pushed call's INVITE is over: the call ends on CallKit's screen (unless it's
    // over there already) and goes, so an INVITE after all rings as a call of its own. One the
    // user answered failed, rather than going unanswered.
    private void EndPushed(PushedCall pushed, CXCallEndedReason reason)
    {
        if (reason == CXCallEndedReason.Unanswered && pushed.Answered) reason = CXCallEndedReason.Failed;
        pushed.AfterRegistered?.Invalidate();
        pushed.AfterRegistered = null;
        pushed.Wait?.Invalidate();
        pushed.Wait = null;
        if (!pushed.Ended)
        {
            pushed.Ended = true;
            _callKit?.Provider.ReportCall(pushed.CallKitId, NSDate.Now, reason);
        }
        _pushed.Remove(pushed);
        PushWaitOver?.Invoke();
    }

    /// <summary>
    /// An INVITE has rung (<see cref="Began"/>): if a push announced it, it takes over that push's
    /// CallKit call, answered or turned away as the user already chose. True if it did.
    /// </summary>
    private bool TakePushed(Tracked t)
    {
        var c = t.Call;
        // Its own push, by Call-ID; or else the next push still ringing (or one with no Call-ID
        // the user ended), for a server that doesn't name the Call-ID or changes it.
        var pushed = _pushed.FirstOrDefault(p => p.SipCallId != null && p.SipCallId == c.SipCallId)
            ?? _pushed.FirstOrDefault(p => !p.Ended || p.SipCallId == null);
        if (pushed == null) return false;
        pushed.Wait?.Invalidate();
        pushed.AfterRegistered?.Invalidate();
        _pushed.Remove(pushed);

        if (pushed.Ended)
        {
            AppLog.Write($"call {c.Id}: {(pushed.Refused ? "CallKit didn't ring its push" : "ended on CallKit's screen before its INVITE came")}, so it's turned away");
            _phone.Decline(c.Id);
            PushWaitOver?.Invoke();
            return true;
        }

        t.CallKitId = pushed.CallKitId;
        // The INVITE's own name and whether it offers video, in place of the push's.
        _callKit!.Describe(pushed.CallKitId, c.Remote, t.Video);
        AppLog.Write($"call {c.Id}: its push is ringing already{(pushed.Answered ? ", and was answered, so it's answered now" : "")}");
        if (pushed.Answered)
        {
            AudioIO.ConfigureSession(t.Video);
            WaitForActivation();
            if (_sessionActive) StartAudio();
            Run(() => _phone.AnswerAsync(c.Id), $"call {c.Id}: answering");
        }
        PushWaitOver?.Invoke();
        return true;
    }

    private PushedCall? PushedBy(NSUuid id) => _pushed.FirstOrDefault(p => !p.Ended && p.CallKitId.AsString() == id.AsString());

    // CallKit's answer for a call whose INVITE hasn't come: taken at once (so CallKit shows it
    // connecting and activates the audio session), and the INVITE's answered when it comes.
    private bool AnswerPushed(CXAnswerCallAction action)
    {
        if (PushedBy(action.CallUuid) is not { } pushed) return false;
        pushed.Answered = true;
        AudioIO.ConfigureSession(pushed.Video);
        AppLog.Write("callkit: answered before its INVITE came; it's answered when it does");
        action.Fulfill();
        return true;
    }

    // CallKit's end (the user declined) for a call whose INVITE hasn't come: SIP stays open for
    // it (WaitingForPush), and it's turned away if it comes before the wait's over.
    private bool EndPushedByCallKit(CXEndCallAction action)
    {
        if (PushedBy(action.CallUuid) is not { } pushed) return false;
        pushed.Ended = true;
        AppLog.Write("callkit: ended before its INVITE came; it's turned away if it comes");
        action.Fulfill(NSDate.Now);
        return true;
    }
}
