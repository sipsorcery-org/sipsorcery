using System.Net;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorcery.Softphone.Plugins;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone;

/// <summary>
/// The SIP side of the prototype: one transport, a registration for each account that registers
/// (see <see cref="SetAccounts"/>), and up to <see cref="MaxCalls"/> calls at once, each a
/// <see cref="Call"/> with its own user agent, media session and media (<see cref="ICallMedia"/>).
/// Everything the page needs to show is reported through <see cref="Changed"/> as a small state
/// object; each call's media is made by the app's <see cref="ICallMediaFactory"/> once it
/// connects: on the desktop a <see cref="MediaRelay"/> to the page's WebRTC, on the iPhone native
/// audio and video. Which call has the microphone and speaker is the page's business: it only
/// sends its microphone on one call at a time. Hold is a SIP re-INVITE (<see cref="Hold"/>).
/// An incoming call rings alongside the calls in progress; only one past <see cref="MaxCalls"/>
/// is answered 486 Busy Here, and so is every new one while <see cref="DoNotDisturb"/> is on.
/// </summary>
public sealed class Phone : IDisposable
{
    public enum CallState { Idle, Calling, Ringing, Connected, Ended }

    /// <summary>The most calls at once, as in the UX prototype's Active calls list.</summary>
    public const int MaxCalls = 8;
    /// <summary>
    /// Do not disturb, the page's button beside Privacy mode: while it's on, every new incoming
    /// call is answered 486 Busy Here without ringing. Calls already ringing or in progress go on.
    /// </summary>
    public bool DoNotDisturb { get; set; }
    /// <summary>The <see cref="Call.EndReason"/> of a call turned away by <see cref="DoNotDisturb"/>.</summary>
    public const string DoNotDisturbReason = "Do not disturb";
    /// <summary>How long an ended call stays in <see cref="Calls"/>, so the page can say how it ended.</summary>
    private const int EndedKeepMs = 4000;
    /// <summary>How long an ended call's Call-ID stays its own, for the SIP ladder: a BYE to a phone
    /// that's gone goes again for 32 s (64 × T1, Timer F), and the ladder shows each sending.</summary>
    private const int WireLingerMs = 33000;

    /// <summary>One call: its SIP side, media session, media and text.</summary>
    public sealed class Call
    {
        public required string Id { get; init; }
        public CallState State { get; internal set; } = CallState.Idle;
        public string Remote { get; internal set; } = "";
        /// <summary>
        /// Whether the ringing call offers video we'd take: an m=video line that isn't turned down
        /// (port 0), and video allowed here. An INVITE with no SDP counts as yes, as we'd make the
        /// offer, with video in it.
        /// </summary>
        public bool IncomingVideo { get; internal set; }
        public string? EndReason { get; internal set; }
        /// <summary>We placed it (rather than answered it).</summary>
        public bool Outgoing { get; internal set; }
        /// <summary>The account it's on: the one it was placed from, or the one it was made to.</summary>
        public SipAccount? Account { get; internal set; }
        /// <summary>We put it on hold (a re-INVITE with sendonly).</summary>
        public bool Held { get; internal set; }
        /// <summary>They put us on hold.</summary>
        public bool HeldByThem { get; internal set; }
        /// <summary>
        /// Text on the call: off (not set up), adding (re-INVITE out, or a WebRTC call's T.140 data
        /// channel opening), on, refused, or disabled (--no-text).
        /// </summary>
        public string TextState { get; internal set; } = "off";
        /// <summary>The call is with a browser phone (SIP over WebSocket), so its media is WebRTC.</summary>
        public bool WebRtc { get; internal set; }
        /// <summary>
        /// Our plain RTP offer requires SRTP (RTP/SAVP with SDES keys), rather than offering the keys
        /// on RTP/AVP: tried when a phone that requires SRTP turns the RTP/AVP offer down.
        /// </summary>
        internal bool RequireSrtp { get; set; }
        /// <summary>The media was set for the call (a contact's), so a refusal isn't retried with another kind.</summary>
        internal bool MediaSet { get; set; }
        /// <summary>When it was placed, or started ringing (or, after a transfer, joined to whoever it's with now).</summary>
        public DateTime StartedAt { get; internal set; } = DateTime.Now;
        /// <summary>When it was answered; null if it never was.</summary>
        public DateTime? ConnectedAt { get; internal set; }
        /// <summary>When it ended.</summary>
        public DateTime? EndedAt { get; internal set; }
        /// <summary>The final response that turned down a call we placed, e.g. "486 Busy Here".</summary>
        public string? FailureResponse { get; internal set; }
        /// <summary>We hung it up (or cancelled it) ourselves.</summary>
        public bool EndedByUs => HangingUp;

        internal SIPUserAgent? Ua;
        internal SIPServerUserAgent? Incoming;
        internal RTPSession? Rtp;
        /// <summary>Its media once it's connected (see <see cref="ICallMediaFactory"/>); made again when video is added.</summary>
        public ICallMedia? Media { get; internal set; }
        internal RttEndPoint? Rtt;
        internal System.Threading.Timer? AddTextTimer;
        internal System.Threading.Timer? AddVideoTimer;
        /// <summary>A hold or resume re-INVITE is out, waiting for its answer (or this timing out).</summary>
        internal System.Threading.Timer? HoldTimer;
        /// <summary>How the call is held, from its account as it was when the call started (see <see cref="SipAccount.Hold"/>).</summary>
        public string HoldMode => Account?.Hold ?? SipAccount.DefaultHold;
        /// <summary>A hold or resume re-INVITE is out.</summary>
        public bool HoldBusy => HoldTimer != null;
        /// <summary>What the user last asked for: held or not. Sent once the re-INVITE that's out is done.</summary>
        internal bool HoldWanted;
        internal string? TheirPhone;
        internal string? IncomingOffer;   // the ringing call's SDP, if its INVITE had one
        internal bool HangingUp;          // we're hanging it up ourselves
        internal bool Answering;          // Answer is under way (a double click mustn't answer twice)
        /// <summary>The SSRC each kind of media last arrived with on the SIP side.</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<SDPMediaTypesEnum, uint> Sources = new();
        /// <summary>The call's offers and answers, for the Streams tab in Diagnostics (see <see cref="StreamLog"/>).</summary>
        internal readonly StreamLog Streams = new();
        /// <summary>RTP packets that have arrived on the SIP side, per kind, and when the last one did: the Streams tab's rates.</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<SDPMediaTypesEnum, long> RxPackets = new();
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<SDPMediaTypesEnum, DateTime> LastRx = new();
        /// <summary>Where their RTP last came from, per kind (it can differ from their SDP's address, behind a NAT).</summary>
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<SDPMediaTypesEnum, System.Net.IPEndPoint> LastFrom = new();
        /// <summary>The packet counts at the last tick (sent, from RTCP's count; received), for the rates.</summary>
        internal readonly Dictionary<SDPMediaTypesEnum, (long Tx, long Rx)> RatesBefore = new();
        /// <summary>The SRTP failures counted so far, and the session they're from (a transfer's new one starts at 0).</summary>
        internal (RTPSession? Rtp, long Auth, long Replay, long Other, long Rtcp) SrtpCounted;
        /// <summary>Sends the Streams tab the call's offers and answers a moment after a message changes them.</summary>
        internal System.Threading.Timer? StreamsTimer;
        /// <summary>Why the call's media stopped, while it has (an RTP timeout, or a WebRTC connection
        /// that failed): the user agent hangs up on it, and the call ends with this, not "They hung up".</summary>
        internal string? TimedOut;
        public bool Live => State is CallState.Calling or CallState.Ringing or CallState.Connected;
        /// <summary>
        /// The call's SIP Call-ID (its latest, after a transfer), for SelfCallPartner, and for the
        /// iPhone to tell which push an incoming call is (a push names its INVITE's Call-ID).
        /// </summary>
        public string? SipCallId { get; internal set; }
        /// <summary>An incoming call's caller and who it's to (user@host, From and To), for SelfCallPartner.</summary>
        internal string? CallerAor, CalledAor;
        /// <summary>A call to yourself: its other leg, once paired (SelfCallPartner). It stays paired.</summary>
        internal Call? Partner;
        /// <summary>A transfer of this call, ours or theirs, while it's under way and for a moment after; null if none.</summary>
        public TransferInfo? Transfer { get; internal set; }
        /// <summary>How a transferred call ended, for the history: "Transferred to Dave".</summary>
        public string? TransferNote { get; internal set; }
        /// <summary>Our transfer you cancelled, to whom: if their phone goes ahead anyway and hangs up on us, that's why.</summary>
        internal string? CancelledTransferTo;

        // ---- Plugins (PluginHost.cs): a call a plugin answers for you ----
        /// <summary>The plugin that has the call (answering it, or on it), by name; null otherwise. The page shows such a call as "agent".</summary>
        public string? Agent { get; internal set; }
        /// <summary>What the plugin says is happening on the call ("Taking a message").</summary>
        public string? AgentStatus { get; internal set; }
        /// <summary>The plugin that answered the call, if one did: kept after you take it over, for the history.</summary>
        public string? AnsweredBy { get; internal set; }
        /// <summary>What the plugin says the call came to ("Left a 12 s message"), for the history.</summary>
        public string? AgentNotes { get; internal set; }
        /// <summary>You took the call over from the plugin that answered it.</summary>
        public bool TakenOver { get; internal set; }
        /// <summary>The conversation so far, as the plugin tells it: (speaker "caller" or "agent", text), the last few lines.</summary>
        public IReadOnlyList<(string Speaker, string Text)> AgentLines { get { lock (AgentTranscript) return AgentTranscript.ToList(); } }
        internal readonly List<(string Speaker, string Text)> AgentTranscript = new();
        internal PluginCallLink? PluginLink;
        /// <summary>The plugin has said what the call came to (<see cref="AgentNotes"/>): the history waits a moment for it.</summary>
        internal readonly TaskCompletionSource NotesArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal PluginMedia? PluginMedia;
        /// <summary>Offers the call to a plugin once it's rung unanswered for the plugins' RingSeconds.</summary>
        internal System.Threading.Timer? PluginTimer;
        /// <summary>Being offered to a plugin now (it has a few seconds to take it).</summary>
        internal bool Offering;
        /// <summary>It came in under Do not disturb and went straight to a plugin: it never rings here, and gets busy if no plugin takes it.</summary>
        internal bool Quiet;
        /// <summary>An incoming call's caller, as their From had it: the address and the display name.</summary>
        internal string? CallerUri, CallerName;
        /// <summary>Its WebRTC session asks STUN or TURN servers for candidates (see <see cref="CandidatesAsync"/>).</summary>
        internal bool IceServers;
        /// <summary>
        /// An ICE restart of its WebRTC session is under way (<see cref="RestartIceAsync"/>), after a change
        /// of network or a media connection that failed: until ICE connects again, or <see cref="IceRestartTimer"/>
        /// runs out. Under the phone's lock.
        /// </summary>
        internal bool IceRestarting;
        /// <summary>Ends the call if the ICE restart hasn't connected, and no media's arriving, in <see cref="IceRestartWaitMs"/>.</summary>
        internal System.Threading.Timer? IceRestartTimer;

        // ---- Connection tests (PathTest.cs, docs/bandwidth-test.md) ----
        /// <summary>
        /// A connection test call: placed with Test the connection, or rung as one (its offer's video
        /// line has only the probe's format). Cleared if their answer turns the probe down: it's an
        /// ordinary call then.
        /// </summary>
        public bool Test { get; internal set; }
        /// <summary>The test call was placed with Always relay on for it alone (Test through the relay).</summary>
        public bool TestRelayOnly { get; internal set; }
        /// <summary>The test running on the call, or the last one to; null before the first.</summary>
        internal PathTestRunner? PathRun;
        /// <summary>How many tests have started on the call: Test again starts the next.</summary>
        public int TestCount { get; internal set; }
        /// <summary>The ids the call's tests have had (lock it): a late packet from one never starts or joins another.</summary>
        internal readonly HashSet<uint> TestIds = new();
        /// <summary>A test is running on the call now.</summary>
        public bool Testing => PathRun is { Finished: false };
        /// <summary>The latest test's result, once it's done.</summary>
        public PathSummary? PathResult { get; internal set; }
    }

    /// <summary>Plugins that answer calls (PluginHost.cs), or null for none.</summary>
    public PluginHost? Plugins { get; set; }

    /// <summary>
    /// STUN, and the desktop's TURN relay, for WebRTC calls (Settings › Network), or null for
    /// neither: a WebRTC call then offers only this device's own addresses.
    /// </summary>
    public NetworkSettings? Network { get; set; }

    /// <summary>
    /// How long an offer or answer waits for a WebRTC call's candidates from its STUN and TURN
    /// servers. They normally take a fraction of a second; a server that doesn't answer is given up
    /// on, and the SDP goes with what's been found.
    /// </summary>
    private const int CandidatesWaitMs = 4000;
    /// <summary>How long a change of network is given to settle: it comes as a few reports, close together.</summary>
    private const int NetworkSettleMs = 1500;
    /// <summary>
    /// How long a call's re-INVITE for a change of network waits after the REGISTERs go: a TCP or TLS
    /// account's REGISTER opens the new connection to the server, which the re-INVITE then goes on.
    /// </summary>
    private const int ReofferDelayMs = 1000;
    /// <summary>
    /// How long an ICE restart has to connect again. A call with no media arriving by then is hung up,
    /// as one whose media connection failed was before there were restarts.
    /// </summary>
    private const int IceRestartWaitMs = 15000;
    /// <summary>The most lines of a plugin's transcript kept on a call.</summary>
    private const int AgentLinesKept = 20;

    /// <summary>
    /// A transfer on a call. Role: "out" is ours (blind, or attended to <see cref="PartnerId"/>);
    /// "in" is the far end asking us to call <see cref="Target"/> in their place (a REFER);
    /// "replace" is <see cref="Target"/> taking this call over from <see cref="By"/> (an
    /// INVITE with Replaces: the last step of their attended transfer). Status: asking (our
    /// REFER is out), calling (it's under way), done or failed, with <see cref="Detail"/> in words.
    /// </summary>
    public sealed class TransferInfo
    {
        public required string Role { get; init; }
        /// <summary>Who the call is going to, as a short name ("Dave").</summary>
        public required string Target { get; init; }
        /// <summary>Who's transferring us ("in", "replace").</summary>
        public string? By { get; init; }
        public bool Attended { get; init; }
        /// <summary>Attended, ours: the other call, which ends with this one.</summary>
        public string? PartnerId { get; init; }
        /// <summary>Attended, ours: this is the call the REFER went on (the person being transferred),
        /// not the call to the target. Both carry the transfer's status; the page says how it ended
        /// once, on this one.</summary>
        public bool Referred { get; init; }
        public string Status { get; internal set; } = "asking";
        /// <summary>In full, for the tooltip and the log: "Couldn't transfer: Dave is busy (486 Busy Here). You're still on the call: Try again, if you like."</summary>
        public string? Detail { get; internal set; }
        /// <summary>Failed: why, in a few words, for the call header's one line ("Dave is busy (486 Busy Here)").</summary>
        public string? Reason { get; internal set; }
        /// <summary>"in": the call with the transferor, for the NOTIFYs that tell them how it went.</summary>
        internal SIPDialogue? Dialogue;
        /// <summary>"in": why the call to the target failed, if it did (its response, or the error).</summary>
        internal SIPResponse? Failure;
        internal string? FailureError;
        /// <summary>"replace": who's taking over, in full ("Bob &lt;sip:bob@…&gt;").</summary>
        internal string? NewRemote;
        internal string? NewPhone;
        /// <summary>"in", "replace": the sources arriving on the call as it began, i.e. the transferor's (see <see cref="ForgetOldSources"/>).</summary>
        internal Dictionary<SDPMediaTypesEnum, uint>? OldSources;
        /// <summary>"in": the call to the target, once it's under way (its first response), for Cancel.</summary>
        internal ISIPClientUserAgent? TargetCall;
        /// <summary>"in": you cancelled the transfer (see <see cref="CancelTransfer"/>); set before the call to the target has answered anything, it's cancelled when it does.</summary>
        internal bool Cancelled;
        /// <summary>"out": their phone has said the target is ringing (a 100 Trying arriving after doesn't undo it). "in": we've sent NOTIFYs (the first 100 Trying is then late, and left out).</summary>
        internal bool Notified;
        /// <summary>The target has rung (ours: their phone said so; theirs: our call to it).</summary>
        public bool Rang { get; internal set; }
        /// <summary>"in": the transferor hung up on us while we were calling the target.</summary>
        public bool TransferorGone { get; internal set; }
        /// <summary>"in", offered: your Accept or Decline, which answers their REFER (202 or 603).</summary>
        internal TaskCompletionSource<bool>? Decision;
        /// <summary>Whether the page can offer Accept and Decline: being transferred, and not yet decided.</summary>
        public bool CanAnswer => Role == "in" && Status == "offered";
        /// <summary>
        /// Whether the page can offer Cancel: ours while it's under way (asking or calling), or
        /// being transferred while the target hasn't answered and the transferor's still there.
        /// </summary>
        public bool CanCancel => Status is "asking" or "calling" && !Cancelled && (Role == "out" || (Role == "in" && Status == "calling" && !TransferorGone));
        /// <summary>Whether the page can offer to hang up and leave it to them: our blind transfer, accepted, under way on their phone.</summary>
        public bool CanLeave => Role == "out" && Status == "calling" && !Attended;
    }

    private readonly Settings _settings;
    private readonly SIPTransport _transport = new();
    /// <summary>The accounts, by id, each with its registration (if it registers).</summary>
    private readonly Dictionary<string, AccountRegistration> _accounts = new();
    /// <summary>The calls, oldest first, including ended ones for a few seconds.</summary>
    private readonly List<Call> _calls = new();
    private int _nextId;
    private readonly object _lock = new();

    /// <summary>A snapshot of the calls, oldest first.</summary>
    public IReadOnlyList<Call> Calls { get { lock (_lock) return _calls.ToList(); } }

    /// <summary>
    /// For a call to yourself (one of this softphone's accounts calling another, or its own address),
    /// the other leg of it: the call placed and the call that rang here for it. Null for any other
    /// call. The same SIP Call-ID (a direct call, or through a proxy); or, through a server that
    /// starts a new call on the way (a B2BUA, as sipsorcery.com is), the one placed from the account
    /// the call came from, to the account it rang on (its To is our registered contact then, not the
    /// account's address, so it's the account it came in on that counts). Several such calls between
    /// the same two accounts pair off in order: a call that rings pairs with the oldest one placed
    /// that isn't paired yet. Once paired, a leg stays paired for as long as both are live.
    /// </summary>
    public string? SelfCallPartner(Call c)
    {
        lock (_lock)
        {
            if (!c.Live) return null;
            if (c.Partner is { Live: true } p && p.Partner == c) return p.Id;
            static bool Same(string? a, string? b) => a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            static bool SameCall(Call placed, Call rang) => Same(placed.SipCallId, rang.SipCallId);
            // (Addresses without their ports: an account's server can have one, a URI's host doesn't.)
            static string? Of(SipAccount? a) => a == null ? null : $"{a.Username}@{a.Domain}";
            static bool SameAccounts(Call placed, Call rang) => Same(Of(placed.Account), rang.CallerAor)
                && (Same(AorOf(placed.Remote), Of(rang.Account)) || Same(AorOf(placed.Remote), rang.CalledAor));
            bool Free(Call x) => x.Live && x.Partner is not { Live: true };
            var (placedLegs, rangLegs) = c.Outgoing
                ? (new[] { c }, _calls.Where(x => !x.Outgoing && Free(x)).ToArray())
                : (_calls.Where(x => x.Outgoing && Free(x)).ToArray(), new[] { c });
            // The same Call-ID first (certain), then by accounts, oldest first.
            var other = c.Outgoing
                ? rangLegs.FirstOrDefault(r => SameCall(c, r)) ?? rangLegs.FirstOrDefault(r => SameAccounts(c, r))
                : placedLegs.FirstOrDefault(o => SameCall(o, c)) ?? placedLegs.FirstOrDefault(o => SameAccounts(o, c));
            if (other == null) return null;
            c.Partner = other;
            other.Partner = c;
            Log?.Invoke($"call {c.Id} and call {other.Id} are the two ends of a call to yourself: neither holds the other");
            return other.Id;
        }
    }

    private static string? AorOf(SIPURI? uri) => uri == null || string.IsNullOrEmpty(uri.User) ? null : $"{uri.User}@{uri.HostAddress}";
    // From an address as calls keep it ("Carol <sip:carol@example.com>", or the bare URI).
    private static string? AorOf(string address)
    {
        var lt = address.IndexOf('<');
        var gt = address.LastIndexOf('>');
        var uri = lt >= 0 && gt > lt ? address[(lt + 1)..gt] : address;
        return SIPURI.TryParse(uri, out var u) ? AorOf(u) : null;
    }
    public Call? Find(string? id) { lock (_lock) return _calls.FirstOrDefault(c => c.Id == id); }

    /// <summary>Simulated loss on what we send, in percent (diagnostics); carries over to new calls and media.</summary>
    public int AudioLossPercent { get; private set; }
    public int VideoLossPercent { get; private set; }

    public void SetLoss(int audio, int video)
    {
        AudioLossPercent = Math.Clamp(audio, 0, 100);
        VideoLossPercent = Math.Clamp(video, 0, 100);
        foreach (var c in Calls)
            if (c.Media is { } media) { media.AudioLossPercent = AudioLossPercent; media.VideoLossPercent = VideoLossPercent; }
        Log?.Invoke($"simulated loss: audio {AudioLossPercent}%, video {VideoLossPercent}%");
    }

    /// <summary>
    /// An account and its registration. State: off (disabled, or doesn't register), registering,
    /// registered or failed, with <see cref="Detail"/> saying why it failed in plain words.
    /// </summary>
    public sealed class AccountRegistration
    {
        public required SipAccount Account { get; set; }
        public SIPRegistrationUserAgent? Agent { get; set; }
        /// <summary>The user and server the agent registers, to tell whether a new one replaces its binding.</summary>
        public string? RegisteredAs { get; set; }
        public string State { get; set; } = "off";
        public string? Detail { get; set; }
        /// <summary>The server said it does push (Feature-Caps: sip.pns), when this device has a push address.</summary>
        public bool? PushSupported { get; set; }
    }

    /// <summary>A snapshot of every account's registration, for the page.</summary>
    public IReadOnlyList<(SipAccount Account, string State, string? Detail)> Registrations
    {
        get { lock (_accounts) return _accounts.Values.Select(r => (r.Account, r.State, r.Detail)).ToList(); }
    }

    public (string State, string? Detail) RegistrationOf(string? id)
    {
        lock (_accounts) return id != null && _accounts.TryGetValue(id, out var r) ? (r.State, r.Detail) : ("none", null);
    }

    /// <summary>Raised on a SIP thread whenever anything the page shows changes.</summary>
    public event Action? Changed;
    /// <summary>A connected call's relay needs the page's answer to this offer.</summary>
    public event Action<Call, string>? MediaOffer;
    /// <summary>
    /// A connected call's media is up, and isn't the page's (<see cref="ICallMedia.PageOfferAsync"/>
    /// gave no offer): the page draws the call, the app plays and sends it. With video or not.
    /// </summary>
    public event Action<Call, bool>? MediaNative;
    /// <summary>A call has ended, once: for the call history.</summary>
    public event Action<Call>? Ended;
    public event Action<string>? Log;
    /// <summary>The far end's RTCP says our audio is (true) or is again not (false) failing to reach them.</summary>
    public event Action<Call, bool>? TxLostChanged;
    /// <summary>An RTCP reception report on the SIP leg: theirs about what we send, or ours about their video.</summary>
    public event Action<Call, QualitySample>? Quality;

    /// <summary>
    /// The facts about a connected call for the page's Call details panel: how it was set up,
    /// who answered it with what, and the codecs agreed on the SIP side. Raised when the call
    /// connects, and again if its media changes (video added).
    /// </summary>
    public sealed record CallDetails(
        string Direction, string? Account, string? Signalling, string? TheirPhone, string? CallId,
        string? TheirMedia, bool MediaEncrypted, bool SignallingEncrypted, string? Audio, string? Video,
        string? MediaSecurity = null);
    public event Action<Call, CallDetails>? Details;

    // ---- Real-time text, handled here in C# ----
    // On plain RTP calls: an m=text stream, T.140 with RED redundancy (RFC 4103). On WebRTC calls:
    // a T.140 data channel (RFC 8865, see TextPeerConnection). Either way, text isn't relayed to
    // the page's peer connection: the page sends what's typed as host messages and gets what
    // arrives the same way.

    /// <summary>Characters from them, as they arrive: may include backspace (U+0008) and line separators.</summary>
    public event Action<Call, string>? TextReceived;

    // ---- Browser phones: SIP over WebSocket, with WebRTC media ----

    /// <summary>Where browser phones connect, e.g. ws://192.168.1.20:8081, or null if WebSocket is off.</summary>
    public string? WebSocketAddress { get; private set; }
    /// <summary>Full SIP messages, for the log file only.</summary>
    public event Action<string>? Trace;

    // ---- Streams (Diagnostics): each call's offers and answers, and its packets each way ----
    // The transport's trace of every SIP message is where the offers and answers are recorded, as
    // they went over the wire: each call's are in its StreamLog, found by Call-ID. A message can
    // come before its call knows its Call-ID (our INVITE, before the 100 Trying), so a few are held
    // until it does (AttachStreams).

    /// <summary>A call's offers and answers have changed (a message, an RTP timeout): the whole view.</summary>
    public event Action<Call, StreamLog.View>? StreamsChanged;
    /// <summary>
    /// An ended call's SIP ladder, when messages came after it ended (a BYE's retransmissions, their
    /// late answer): all of it, for its saved diagnostics, which were taken as it ended.
    /// </summary>
    public event Action<Call, IReadOnlyList<StreamLog.Wire>>? LateWire;
    /// <summary>Once a second, for every connected call: RTP packets sent and received in that second, per
    /// kind, and the stream's network: the transport (UDP, or ICE's pair), our sockets, where we send and
    /// where their RTP comes from. RTCP's sockets are null when it shares RTP's (rtcp-mux).</summary>
    public sealed record StreamRate(string Id, string Kind, int Tx, int Rx, int Idle,
        string Transport, string? Local, string? Remote, string? From, string? RtcpLocal, string? RtcpRemote);
    public event Action<IReadOnlyList<StreamRate>>? StreamRates;
    private readonly Dictionary<string, Call> _streamCalls = new();               // Call-ID -> call
    // What's come for a Call-ID that's no call's yet, to add to its log when it is (or forget).
    private readonly Dictionary<string, List<Action<StreamLog>>> _streamsPending = new();
    private readonly Queue<string> _streamsPendingOrder = new();
    private const int StreamsPendingMax = 32;
    // A Call-ID that's never a call's (a registration's, refreshed for hours) keeps only so many.
    private const int StreamsPendingPerCallId = 50;
    private System.Threading.Timer? _streamsTick;

    private void RecordSip(StreamLog.Message? m)
    {
        if (m != null) ToStreams(m.CallId, log => log.Add(m));
    }

    /// <summary>Every SIP message, for the SIP ladder: the call's, by its Call-ID.</summary>
    private void RecordWire(SIPEndPoint local, SIPEndPoint remote, SIPMessageBase msg, bool sent)
    {
        if (string.IsNullOrEmpty(msg.Header?.CallId)) return;
        var w = StreamLog.WireOf(local, remote, msg, sent);
        ToStreams(w.CallId, log => log.AddWire(w));
    }

    // Adds to the log of the call this Call-ID is, or keeps it until it's one's (AttachStreams).
    private void ToStreams(string callId, Action<StreamLog> add)
    {
        Call? c;
        lock (_streamCalls)
        {
            if (!_streamCalls.TryGetValue(callId, out c))
            {
                if (!_streamsPending.TryGetValue(callId, out var list))
                {
                    _streamsPending[callId] = list = new();
                    _streamsPendingOrder.Enqueue(callId);
                    while (_streamsPendingOrder.Count > StreamsPendingMax) _streamsPending.Remove(_streamsPendingOrder.Dequeue());
                }
                if (list.Count < StreamsPendingPerCallId) list.Add(add);
                return;
            }
        }
        add(c.Streams);
        StreamsChangedSoon(c);
    }

    /// <summary>This Call-ID is the call's (its first, or a new one after a transfer): its messages go to the call's log.</summary>
    private void AttachStreams(Call c, string? callId)
    {
        if (string.IsNullOrEmpty(callId)) return;
        c.SipCallId = callId;
        List<Action<StreamLog>>? pending;
        lock (_streamCalls)
        {
            if (_streamCalls.TryGetValue(callId, out var had) && had == c) return;
            _streamCalls[callId] = c;
            _streamsPending.Remove(callId, out pending);
        }
        if (pending != null) foreach (var add in pending) add(c.Streams);
        StreamsChangedSoon(c);
    }

    private void ForgetStreams(Call c)
    {
        lock (_streamCalls) foreach (var id in _streamCalls.Where(kv => kv.Value == c).Select(kv => kv.Key).ToList()) _streamCalls.Remove(id);
        lock (c.Streams) c.StreamsTimer?.Dispose();
    }

    // Retransmissions and a response's several copies come close together: one update for them.
    private void StreamsChangedSoon(Call c)
    {
        lock (c.Streams)
        {
            if (c.StreamsTimer != null) { try { c.StreamsTimer.Change(150, Timeout.Infinite); } catch (ObjectDisposedException) { } return; }
            c.StreamsTimer = new System.Threading.Timer(_ => StreamsChanged?.Invoke(c, c.Streams.Build()), null, 150, Timeout.Infinite);
        }
    }

    /// <summary>The call's offers and answers now: for a page that's (re)loaded.</summary>
    public StreamLog.View StreamsOf(Call c) => c.Streams.Build();

    private void StreamsTick()
    {
        List<Call> calls;
        lock (_lock) calls = _calls.Where(c => c.State == CallState.Connected && c.Rtp != null).ToList();
        var now = DateTime.Now;
        var rates = new List<StreamRate>();
        foreach (var c in calls)
        {
            // In case the call's Call-ID changed without a response that said so.
            AttachStreams(c, c.Ua?.Dialogue?.CallId);
            if (c.Rtp is not { } rtp) continue;
            CountSrtpErrors(c, rtp);
            foreach (var kind in new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.text })
            {
                var stream = StreamFor(rtp, kind);
                if (stream == null || (stream.LocalTrack == null && stream.RemoteTrack == null)) continue;
                // Sent: RTCP's count, of the packets that actually went (not those the session held
                // back, as it does on a stream they've put on hold). Received: counted as they arrive.
                long tx = stream.RtcpSession?.PacketsSentCount ?? 0;
                long rx = c.RxPackets.GetValueOrDefault(kind);
                (long Tx, long Rx) before;
                bool had;
                lock (c.RatesBefore) { had = c.RatesBefore.TryGetValue(kind, out before); c.RatesBefore[kind] = (tx, rx); }
                if (!had) continue;   // the first tick only sets where counting starts
                int idle = (int)(now - (c.LastRx.TryGetValue(kind, out var at) ? at : c.ConnectedAt ?? now)).TotalMilliseconds;
                var ch = stream.GetRTPChannel();
                rates.Add(new StreamRate(c.Id, kind.ToString(), (int)Math.Max(0, tx >= before.Tx ? tx - before.Tx : tx), (int)Math.Max(0, rx - before.Rx), idle,
                    TransportOf(stream, ch), Ep(ch?.RTPLocalEndPoint), Ep(stream.DestinationEndPoint), Ep(c.LastFrom.GetValueOrDefault(kind)),
                    Ep(ch?.ControlLocalEndPoint), ch?.ControlLocalEndPoint == null ? null : Ep(stream.ControlDestinationEndPoint)));
            }
        }
        if (rates.Count > 0) StreamRates?.Invoke(rates);
    }

    // The packets the call's streams couldn't decrypt, as the library counts them on each stream: the
    // keys differ (authentication), a replay, or something else; and the SRTCP ones. Added to the
    // call's facts as they grow, so a transfer's new session (whose counts start at 0) adds to them.
    private void CountSrtpErrors(Call c, RTPSession rtp)
    {
        long auth = 0, replay = 0, other = 0, rtcp = 0;
        foreach (var st in rtp.AudioStreamList.Cast<MediaStream>().Concat(rtp.VideoStreamList).Concat(rtp.TextStreamList))
        {
            auth += st.SrtpErrors.Authentication;
            replay += st.SrtpErrors.Replay;
            other += st.SrtpErrors.Other;
            rtcp += st.SrtcpErrors.Total;
        }
        var was = c.SrtpCounted.Rtp == rtp ? c.SrtpCounted : (rtp, 0, 0, 0, 0);
        if (auth == was.Auth && replay == was.Replay && other == was.Other && rtcp == was.Rtcp) return;
        c.SrtpCounted = (rtp, auth, replay, other, rtcp);
        var log = c.Streams;
        bool first = (log.Get("srtpErrors") as long? ?? 0) + (log.Get("srtcpErrors") as long? ?? 0) == 0;
        log.Count("srtpAuth", auth - was.Auth);
        log.Count("srtpReplay", replay - was.Replay);
        log.Count("srtpOther", other - was.Other);
        log.Count("srtcpErrors", rtcp - was.Rtcp);
        long total = log.Count("srtpErrors", (auth - was.Auth) + (replay - was.Replay) + (other - was.Other));
        log.Set("srtpLastAt", StreamLog.PageTime(DateTime.Now));
        if (first)
        {
            var why = auth > 0 ? "the keys don't match" : replay > 0 ? "replays" : "couldn't decrypt";
            log.AddEvent("srtp", $"packets couldn't be decrypted: {why}", auth > 0 || other > 0 ? "bad" : "warn");
            Log?.Invoke($"call {c.Id}: SRTP: packets from them couldn't be decrypted ({auth} authentication, {replay} replay, {other} other; {rtcp} SRTCP)");
        }
        StreamsChangedSoon(c);
    }

    // UDP for plain SIP media; for WebRTC, the protocol and the candidate types of ICE's chosen pair
    // ("UDP · ICE host ⇄ srflx"), or that it's still checking.
    private static string TransportOf(MediaStream stream, RTPChannel? ch)
    {
        if (ch is RtpIceChannel ice)
        {
            if (ice.NominatedEntry is not { } pair) return $"ICE {ice.IceConnectionState}";
            return $"{pair.LocalCandidate.protocol.ToString().ToUpperInvariant()} · ICE {pair.LocalCandidate.type} ⇄ {pair.RemoteCandidate.type}";
        }
        return stream.IsUsingRelayEndPoint ? "UDP via TURN" : "UDP";
    }

    // An address and port as people write them: IPv4 as IPv4 (not ::ffff:), IPv6 in brackets, and a
    // socket bound to every address as *:port.
    private static string? Ep(System.Net.IPEndPoint? ep)
    {
        if (ep == null) return null;
        var a = ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
        if (a.Equals(System.Net.IPAddress.Any) || a.Equals(System.Net.IPAddress.IPv6Any)) return $"*:{ep.Port}";
        return a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{a}]:{ep.Port}" : $"{a}:{ep.Port}";
    }

    /// <summary>Makes each call's media session, and its media once it connects.</summary>
    private readonly ICallMediaFactory _media;

    /// <summary>
    /// SIP listens on IPv6 as well as IPv4 (dual mode sockets), as a phone that may find itself on
    /// an IPv6-only network must: there an IPv4 socket can send nothing, and IPv4 servers are
    /// reached through the network's NAT64 gateway (<see cref="Nat64Translator"/>). The desktop
    /// listens on IPv4, as it always has.
    /// </summary>
    private readonly bool _dualStack;

    /// <param name="media">How calls' media is done: by default the page's WebRTC, through a <see cref="MediaRelay"/>.</param>
    /// <param name="dualStack">Listen for SIP on IPv6 as well as IPv4 (the iPhone).</param>
    public Phone(Settings settings, ICallMediaFactory? media = null, bool dualStack = false)
    {
        _settings = settings;
        _media = media ?? MediaRelay.Factory;
        _dualStack = dualStack;
        AudioLossPercent = settings.AudioLossPercent;
        VideoLossPercent = settings.VideoLossPercent;
        OpenChannels(settings.SipPort);
        _transport.SIPTransportRequestReceived += OnRequest;
        _transport.SIPRequestOutTraceEvent += (l, r, req) => { Log?.Invoke($"-> {r} {req.StatusLine}"); Trace?.Invoke($"-> {r}\n{req}"); RecordSip(StreamLog.From(req, true)); RecordWire(l, r, req, true); };
        _transport.SIPRequestInTraceEvent += (l, r, req) => { Log?.Invoke($"<- {r} {req.StatusLine}"); Trace?.Invoke($"<- {r}\n{req}"); RecordSip(StreamLog.From(req, false)); RecordWire(l, r, req, false); };
        _transport.SIPResponseInTraceEvent += (l, r, resp) => { Log?.Invoke($"<- {r} {resp.ShortDescription}"); Trace?.Invoke($"<- {r}\n{resp}"); RecordSip(StreamLog.From(resp, false)); RecordWire(l, r, resp, false); };
        _transport.SIPResponseOutTraceEvent += (l, r, resp) => { Log?.Invoke($"-> {r} {resp.ShortDescription}"); Trace?.Invoke($"-> {r}\n{resp}"); RecordSip(StreamLog.From(resp, true)); RecordWire(l, r, resp, true); };
        _streamsTick = new System.Threading.Timer(_ => { try { StreamsTick(); } catch (Exception ex) { Log?.Invoke($"streams tick failed: {ex.Message}"); } }, null, 1000, 1000);
        _networkTimer = new System.Threading.Timer(_ => ApplyNetworkChange(), null, Timeout.Infinite, Timeout.Infinite);
        _networkAddresses = DefaultAddresses();
        // The desktop's change of network. The iPhone's runtime doesn't report one (its host calls
        // NetworkChanged from the Network framework's path monitor instead), and some runtimes throw.
        try { System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged; _watchingAddresses = true; }
        catch (Exception) { }
    }

    /// <summary>Set when the configured SIP port was taken and another one was used instead.</summary>
    public string? PortNote { get; private set; }

    /// <summary>
    /// Where to call this softphone directly: the address this PC uses to reach the internet
    /// (which also works from this PC) and the UDP SIP port, e.g. sip:192.168.1.20:5070. The
    /// loopback address if there's no network.
    /// </summary>
    public string DirectAddress { get; private set; } = "";

    /// <summary>
    /// Listens for SIP on UDP and TCP: on the configured port if it's free (another softphone
    /// often has 5060), otherwise on a port the OS picks, as RTPChannel does. Incoming direct
    /// calls then need the new port, but registered and outgoing calls work as normal.
    ///
    /// UDP and TCP use the same port when they can, but don't have to: each channel puts its own
    /// port in Via and Contact. Insisting on one port made the OS's pick fail for TCP whenever it
    /// landed in a block Windows reserves for TCP (Hyper-V and WSL; see
    /// `netsh int ipv4 show excludedportrange protocol=tcp`). Retries were no help, as Windows
    /// hands out UDP ports sequentially, so they all landed in the same block.
    /// </summary>
    private void OpenChannels(int port)
    {
        bool dual = _dualStack && System.Net.Sockets.Socket.OSSupportsIPv6;
        var any = dual ? IPAddress.IPv6Any : IPAddress.Any;
        var udp = TryChannel(() => new SIPUDPChannel(new IPEndPoint(any, port), dual))
            ?? new SIPUDPChannel(new IPEndPoint(any, 0), dual);
        var tcp = TryChannel(() => new SIPTCPChannel(new IPEndPoint(any, udp.Port), dual))
            ?? new SIPTCPChannel(new IPEndPoint(any, 0), dual);
        _transport.AddSIPChannel(udp);
        _transport.AddSIPChannel(tcp);
        // TLS for accounts set to it: client only, as nothing calls this PC on TLS directly. The
        // connection it opens to the server is the one calls come back on. The server's
        // certificate is checked as for any TLS connection.
        _transport.AddSIPChannel(new SIPTLSChannel(new IPEndPoint(any, 0), dual));
        // On an IPv6-only network the address the internet is reached from is an IPv6 one.
        DirectAddress = $"sip:{Ep(new IPEndPoint(SIPSorcery.Sys.NetServices.InternetDefaultAddress ?? IPAddress.Loopback, udp.Port))}";
        _sipPort = udp.Port;

        // SIP over WebSocket for browser phones, on its own port, only with --ws-port (testing the
        // web softphone with no server). Plain ws: browsers allow it from a page on localhost;
        // another machine needs wss (not yet).
        if (_settings.WsPort > 0)
        {
            try
            {
                var ws = new SIPWebSocketChannel(IPAddress.Any, _settings.WsPort);
                _transport.AddSIPChannel(ws);
                WebSocketAddress = $"ws://{SIPSorcery.Sys.NetServices.InternetDefaultAddress ?? IPAddress.Loopback}:{_settings.WsPort}";
            }
            catch (Exception ex)
            {
                PortNote = (PortNote == null ? "" : PortNote + "; ") + $"SIP WebSocket port {_settings.WsPort} isn't available ({ex.Message})";
            }
        }

        if (udp.Port != port || tcp.Port != port)
        {
            PortNote = udp.Port == tcp.Port ? $"SIP port {port} isn't available, using {udp.Port} instead"
                : udp.Port == port ? $"SIP port {port} isn't available for TCP, using {tcp.Port} for TCP"
                : $"SIP port {port} isn't available, using UDP {udp.Port} and TCP {tcp.Port} instead";
        }
    }

    /// <summary>Creates a channel, or returns null if its port can't be bound.</summary>
    private static T? TryChannel<T>(Func<T> create) where T : SIPChannel
    {
        try { return create(); }
        catch (Exception ex) when (ex is ApplicationException or System.Net.Sockets.SocketException) { return null; }
    }

    public string ListeningOn =>string.Join(", ", _transport.GetSIPChannels().Select(c => c.ListeningSIPEndPoint.ToString()));

    // ---- Suspension (the iPhone) ----

    /// <summary>The UDP port SIP listens on, to listen on again after <see cref="SuspendChannels"/>.</summary>
    private int _sipPort;
    private readonly object _channelsLock = new();

    /// <summary>Whether SIP is closed while the app's suspended (<see cref="SuspendChannels"/>).</summary>
    public bool ChannelsSuspended { get; private set; }

    /// <summary>No call going: none placed, ringing or connected (ended ones linger a few seconds).</summary>
    public bool Idle => Calls.All(c => c.State == CallState.Ended);

    /// <summary>
    /// Closes the SIP channels, and pauses registering, before the app's suspended (the iPhone).
    /// The system can take back a suspended app's sockets, and a listener it took fails every
    /// accept from then on (Apple's TN2277, Networking and Multitasking): 27.1's log had the TCP
    /// accept loop throwing millions of times a second once the phone was unlocked. Not while
    /// there's a call, which keeps the app running. <see cref="ResumeChannels"/> opens them again.
    /// Returns whether it closed them.
    /// </summary>
    public bool SuspendChannels()
    {
        lock (_channelsLock)
        {
            if (ChannelsSuspended || !Idle) return false;
            ChannelsSuspended = true;
            lock (_accounts)
            {
                foreach (var reg in _accounts.Values)
                {
                    if (reg.Agent == null) continue;
                    // The binding stays at the server until it expires; registering again on the
                    // way back replaces it.
                    StopRegistration(reg, unregister: false);
                    SetRegistration(reg, "off", "Paused while the app's in the background");
                }
            }
            foreach (var channel in _transport.GetSIPChannels())
            {
                _transport.RemoveSIPChannel(channel);
                channel.Close();
            }
            Log?.Invoke("SIP closed while the app's in the background");
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Opens the SIP channels again after <see cref="SuspendChannels"/>: on the same port if it's
    /// still free, so the direct address stays the same (unless the network changed), and
    /// registers each account that registers.
    /// </summary>
    public void ResumeChannels(string why = "back from the background")
    {
        lock (_channelsLock)
        {
            if (!ChannelsSuspended) return;
            ChannelsSuspended = false;
            var note = PortNote;
            try
            {
                OpenChannels(_sipPort);
                Log?.Invoke($"SIP listening again on {ListeningOn}");
                if (PortNote != note && PortNote != null) Log?.Invoke(PortNote);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"SIP couldn't listen again: {ex.Message}");
            }
            lock (_accounts)
            {
                foreach (var reg in _accounts.Values)
                {
                    if (reg.Account.Enabled && reg.Account.Register) StartRegistration(reg, why);
                }
            }
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// A push says a call is on its way (the iPhone): SIP opens again if it's closed, and every
    /// account that registers registers again, even one that looks registered, since the server
    /// pushed because it couldn't reach this phone on its connection. The server then sends the
    /// call to the new registration.
    /// </summary>
    public void Wake(string why)
    {
        if (ChannelsSuspended)
        {
            ResumeChannels(why);
            return;
        }
        lock (_accounts)
        {
            foreach (var reg in _accounts.Values)
                if (reg.Account.Enabled && reg.Account.Register) StartRegistration(reg, why);
        }
        Changed?.Invoke();
    }

    // ---- A change of network: Wi-Fi to mobile data, say ----

    private readonly System.Threading.Timer _networkTimer;
    private readonly object _networkLock = new();
    private string? _networkWhy;
    private bool _watchingAddresses;
    /// <summary>The addresses this device reached the internet from when the network last changed (or at the start).</summary>
    private (IPAddress? V4, IPAddress? V6) _networkAddresses;

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => NetworkChanged("the network's addresses changed");

    private static (IPAddress? V4, IPAddress? V6) DefaultAddresses() =>
        (SIPSorcery.Sys.NetServices.InternetDefaultAddress, SIPSorcery.Sys.NetServices.InternetDefaultIPv6Address);

    private static string Describe((IPAddress? V4, IPAddress? V6) addresses) =>
        addresses.V4 == null && addresses.V6 == null ? "no address" : string.Join(" and ", new[] { addresses.V4, addresses.V6 }.Where(a => a != null));

    /// <summary>
    /// The device's network changed: the iPhone's path monitor says so, or the desktop's addresses
    /// changed. A change comes as a few reports close together, so this waits
    /// <see cref="NetworkSettleMs"/> after the last before <see cref="ApplyNetworkChange"/>.
    /// </summary>
    public void NetworkChanged(string why)
    {
        lock (_networkLock)
        {
            _networkWhy = why;
            try { _networkTimer.Change(NetworkSettleMs, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// After a change of network: the library forgets the addresses it had worked out and closes TCP
    /// and TLS connections left on the old network (SIPTransport.NetworkChanged). If this device now
    /// reaches the internet from another address, every account that registers registers again, so
    /// the server has the new one, and each call tells the far end: a WebRTC call restarts ICE, and
    /// a plain RTP call sends a re-INVITE with its new address. Either way the re-INVITE's Contact is
    /// the new address, so the far end's requests in the call (its BYE) come there.
    /// </summary>
    private void ApplyNetworkChange()
    {
        string why;
        lock (_networkLock) why = _networkWhy ?? "the network changed";
        try
        {
            var before = _networkAddresses;
            int closed = _transport.NetworkChanged();
            var now = DefaultAddresses();
            _networkAddresses = now;
            string closedNote = closed > 0 ? $"; closed {closed} SIP connection{(closed == 1 ? "" : "s")} on the old network" : "";
            if (closed == 0 && Equals(before.V4, now.V4) && Equals(before.V6, now.V6))
            {
                Log?.Invoke($"network: {why}; this device's addresses are as they were ({Describe(now)})");
                return;
            }
            Log?.Invoke($"network: {why}: now {Describe(now)}, was {Describe(before)}{closedNote}");
            DirectAddress = $"sip:{Ep(new IPEndPoint(now.V4 ?? IPAddress.Loopback, _sipPort))}";
            // While SIP's closed (the iPhone in the background) it registers on the way back.
            if (ChannelsSuspended)
            {
                Changed?.Invoke();
                return;
            }
            lock (_accounts)
            {
                foreach (var reg in _accounts.Values)
                    if (reg.Account.Enabled && reg.Account.Register) StartRegistration(reg, "the network changed");
            }
            foreach (var c in Calls.Where(c => c.State == CallState.Connected)) _ = ReofferAsync(c, why);
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log?.Invoke($"network: dealing with the change failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Tells a call's far end about this device's new address after a change of network: a WebRTC
    /// call restarts ICE (<see cref="RestartIceAsync"/>), a plain RTP call sends a re-INVITE whose SDP
    /// and Contact have the new address. After <see cref="ReofferDelayMs"/>, and after any hold,
    /// video or text re-INVITE that's out, one re-INVITE at a time (RFC 3261 section 14.1).
    /// </summary>
    private async Task ReofferAsync(Call c, string why)
    {
        try
        {
            await Task.Delay(ReofferDelayMs);
            for (int i = 0; i < 20 && (c.HoldTimer != null || c.AddVideoTimer != null || c.AddTextTimer != null); i++) await Task.Delay(500);
            RTPSession? rtp;
            SIPUserAgent? ua;
            lock (_lock)
            {
                if (c.State != CallState.Connected) return;
                rtp = c.Rtp;
                ua = c.Ua;
            }
            if (rtp == null || ua == null) return;
            if (rtp is RTCPeerConnection pc)
            {
                await RestartIceAsync(c, pc, why);
                return;
            }
            Log?.Invoke($"call {c.Id}: re-INVITE with this device's new address ({why})");
            c.Streams.AddEvent("sip", "re-INVITE · new address", "warn");
            StreamsChangedSoon(c);
            if (!ua.SendReInvite()) Log?.Invoke($"call {c.Id}: the re-INVITE couldn't be sent");
        }
        catch (Exception ex)
        {
            Log?.Invoke($"call {c.Id}: telling them the new address failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Restarts ICE on a WebRTC call (RFC 8445 section 9): new credentials and candidates, gathered
    /// from this device's network now (with the STUN and TURN servers', up to
    /// <see cref="CandidatesWaitMs"/>, as SIP has no trickle ICE), offered in a re-INVITE. Media goes on
    /// over the pair in use until the restart's checks find another. After a change of network, or when
    /// the media connection failed (the far end's network changed, say). If it hasn't connected in
    /// <see cref="IceRestartWaitMs"/> and no media's arriving, the call ends, as it would have without it.
    /// </summary>
    private async Task RestartIceAsync(Call c, RTCPeerConnection pc, string why)
    {
        SIPUserAgent? ua;
        lock (_lock)
        {
            if (c.IceRestarting || c.Rtp != pc || c.State != CallState.Connected || c.Ua == null) return;
            c.IceRestarting = true;
        }
        Log?.Invoke($"call {c.Id}: ICE: restarting ({why})");
        c.Streams.AddEvent("ice", $"restart · {why}", "warn");
        StreamsChangedSoon(c);
        try
        {
            pc.restartIce();
            await CandidatesAsync(c, pc, "ICE restart's offer");
            lock (_lock)
            {
                ua = c.Rtp == pc && c.State == CallState.Connected ? c.Ua : null;
                // The call ended, or has another session (a transfer), while the candidates came.
                if (ua == null) c.IceRestarting = false;
            }
            if (ua == null) return;
            if (!ua.SendReInvite()) Log?.Invoke($"call {c.Id}: ICE: the restart's re-INVITE couldn't be sent");
        }
        catch (Exception ex)
        {
            Log?.Invoke($"call {c.Id}: ICE: the restart failed: {ex.GetType().Name}: {ex.Message}");
        }
        var old = Interlocked.Exchange(ref c.IceRestartTimer, new System.Threading.Timer(_ => IceRestartTimedOut(c, pc), null, IceRestartWaitMs, Timeout.Infinite));
        old?.Dispose();
    }

    /// <summary>The restart's checks found a pair: ICE is connected again.</summary>
    private void IceRestartDone(Call c, RTCPeerConnection pc)
    {
        lock (_lock)
        {
            if (!c.IceRestarting || c.Rtp != pc) return;
            c.IceRestarting = false;
        }
        Interlocked.Exchange(ref c.IceRestartTimer, null)?.Dispose();
        Log?.Invoke($"call {c.Id}: ICE: restarted, and connected again");
        c.Streams.AddEvent("ice", "restarted · connected again", "ok");
        StreamsChangedSoon(c);
    }

    /// <summary>
    /// The ICE restart hasn't connected in <see cref="IceRestartWaitMs"/>. Media still arriving (the far
    /// end turned the restart down, and the old pair still works) leaves the call be; otherwise it ends.
    /// </summary>
    private void IceRestartTimedOut(Call c, RTCPeerConnection pc)
    {
        Interlocked.Exchange(ref c.IceRestartTimer, null)?.Dispose();
        bool hearing = c.LastRx.Values.Any(t => (DateTime.Now - t).TotalMilliseconds < 3000);
        lock (_lock)
        {
            if (!c.IceRestarting || c.Rtp != pc || c.State != CallState.Connected) return;
            c.IceRestarting = false;
        }
        if (hearing || pc.iceConnectionState == RTCIceConnectionState.connected)
        {
            Log?.Invoke($"call {c.Id}: ICE: the restart didn't connect in {IceRestartWaitMs / 1000} s, but media's still arriving");
            return;
        }
        Log?.Invoke($"call {c.Id}: ICE: the restart didn't connect in {IceRestartWaitMs / 1000} s, and no media's arriving: hanging up");
        c.TimedOut = "Media connection failed";
        c.Ua?.Hangup();
        End(c, "Media connection failed");
    }

    // ---- Push (the iPhone): RFC 8599 parameters on each registration's Contact ----

    /// <summary>
    /// How a push service reaches this device (RFC 8599): pn-provider, pn-param and
    /// pn-prid, put on each registration's Contact so a server that does push can wake the app for
    /// a call. For Apple's: apns, the team ID, bundle ID and ".voip", and the PushKit token in hex.
    /// </summary>
    public sealed record PushContact(string Provider, string Param, string Prid);

    /// <summary>This device's push address, or null where there's none (the desktop).</summary>
    public PushContact? Push { get; private set; }

    /// <summary>
    /// How long a registration with a push address asks to last: a week, the longest sipsorcery.com
    /// gives. A suspended app can't refresh its registration, so the binding has to outlast the
    /// time between uses; the phone registers again whenever it's opened or pushed.
    /// </summary>
    public const int PushExpirySeconds = 7 * 24 * 3600;

    /// <summary>
    /// The device's push address changed (a token from PushKit, or none any more): each account
    /// registers again with it. A server that doesn't do push ignores the parameters, as it does
    /// any URI parameter it doesn't know.
    /// </summary>
    public void SetPush(PushContact? push)
    {
        lock (_accounts)
        {
            if (Push == push) return;
            var old = Push;
            Push = push;
            if (ChannelsSuspended) return;   // they register with it on the way back
            foreach (var reg in _accounts.Values)
            {
                if (!reg.Account.Enabled || !reg.Account.Register) continue;
                // Another token is another contact (RFC 3261 section 19.1.4 compares parameters
                // both URIs have), so the old binding goes; adding or dropping the parameters is
                // the same contact, which the new REGISTER updates.
                if (old != null && push != null && old.Prid != push.Prid) StopRegistration(reg, unregister: true);
                StartRegistration(reg, push != null ? "push address" : "no push address any more");
            }
        }
        Changed?.Invoke();
    }

    // Whether the server said it does push (RFC 8599: Feature-Caps with sip.pns in its answer to a
    // REGISTER with pn- parameters), logged when it changes.
    private void NotePush(AccountRegistration reg, SIPResponse? resp)
    {
        if (Push == null) return;
        bool pns = resp?.Header.UnknownHeaders.Any(h => h.StartsWith("Feature-Caps", StringComparison.OrdinalIgnoreCase) && h.Contains("sip.pns", StringComparison.OrdinalIgnoreCase)) == true;
        if (reg.PushSupported == pns) return;
        reg.PushSupported = pns;
        Log?.Invoke(pns ? $"{reg.Account.Label}: the server wakes this phone by push for calls"
            : $"{reg.Account.Label}: the server didn't say it does push (no Feature-Caps: sip.pns), so calls reach this phone only while the app's open");
    }

    /// <summary>
    /// Brings the registrations in line with the accounts: registers new and enabled ones, removes
    /// (REGISTER Expires: 0) removed and disabled ones, and registers again any whose server,
    /// credentials or expiry changed. Accounts that only changed their name are left registered.
    /// </summary>
    public void SetAccounts(IReadOnlyList<SipAccount> accounts)
    {
        lock (_accounts)
        {
            foreach (var id in _accounts.Keys.Where(id => accounts.All(a => a.Id != id)).ToList())
            {
                Log?.Invoke($"{_accounts[id].Account.Label}: removed");
                StopRegistration(_accounts[id]);
                _accounts.Remove(id);
            }
            foreach (var account in accounts)
            {
                if (_accounts.TryGetValue(account.Id, out var reg))
                {
                    bool changed = reg.Account.RegistrationKey != account.RegistrationKey;
                    reg.Account = account.Clone();
                    if (changed) StartRegistration(reg, "settings changed");
                }
                else
                {
                    reg = new AccountRegistration { Account = account.Clone() };
                    _accounts[account.Id] = reg;
                    StartRegistration(reg, null);
                }
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Registers the account again now (Re-register), for one that failed or to check it.</summary>
    public void Reregister(string id)
    {
        lock (_accounts)
        {
            if (_accounts.TryGetValue(id, out var reg)) StartRegistration(reg, "re-register");
        }
        Changed?.Invoke();
    }

    /// <summary>(Re)starts an account's registration, or stops it if the account shouldn't register.</summary>
    private void StartRegistration(AccountRegistration reg, string? why)
    {
        var a = reg.Account;
        // Registering the same address again (Re-register, a new password) replaces the binding,
        // so the old agent leaves it be: its Expires: 0 could arrive after the new REGISTER and
        // remove it. A different address, or none, is unregistered.
        // A new transport is a new contact, so the old binding goes.
        bool same = a.Enabled && a.Register && reg.RegisteredAs == $"{a.Username}\n{a.Server}\n{a.Transport}";
        StopRegistration(reg, unregister: !same);
        if (!same) reg.PushSupported = null;   // another server says again whether it does push
        if (!a.Enabled || !a.Register)
        {
            SetRegistration(reg, "off", !a.Enabled ? "Disabled" : "Doesn't register: calls out only");
            return;
        }
        if (string.IsNullOrWhiteSpace(a.Username) || string.IsNullOrWhiteSpace(a.Server))
        {
            SetRegistration(reg, "failed", "Needs a username and a server");
            return;
        }

        if (!SIPURI.TryParse(a.ServerUri, out var serverUri) || serverUri == null)
        {
            SetRegistration(reg, "failed", $"\"{a.Server}\" isn't a server address");
            return;
        }
        var aor = serverUri.CopyOf();
        aor.User = a.Username;
        // The REGISTER goes to the server on the account's transport. The Contact names that
        // transport too: the library leaves it off a REGISTER's Contact, and a contact without
        // one means UDP, so a registrar that took it as given would call back on the wrong one.
        // It names the account's user too: two accounts on one server share this address, and a
        // server that calls us on the contact (rewriting To to it, as sipsorcery.com does) then
        // still says which account the call is for.
        var contact = new SIPURI(aor.Scheme, new SIPEndPoint(a.Protocol, IPAddress.Any, 0)) { User = a.Username };
        if (Push is { } push)
        {
            contact.Parameters.Set("pn-provider", push.Provider);
            contact.Parameters.Set("pn-param", push.Param);
            contact.Parameters.Set("pn-prid", push.Prid);
        }
        var agent = new SIPRegistrationUserAgent(_transport, null, aor, a.AuthUser, a.Password, null, a.RegistrarUri,
            contact, a.Expiry, null);
        // With a push address the REGISTER asks for PushExpirySeconds, until the registrar has said
        // it doesn't do push (then the account's own expiry, as without one). The agent caps its own
        // expiry at 2 hours, so this sets the request's Expires and leaves the agent's refresh timing,
        // which only runs while the app's open. An unregister (Expires: 0) is left alone.
        agent.AdjustRegister = req =>
        {
            if (req.Header.Expires > 0 && Push != null && reg.PushSupported != false) req.Header.Expires = PushExpirySeconds;
            return req;
        };
        reg.Agent = agent;
        reg.RegisteredAs = $"{a.Username}\n{a.Server}\n{a.Transport}";
        // Events from an agent that's since been replaced or stopped are ignored: its final
        // unregister would otherwise show over the new one's state.
        agent.RegistrationSuccessful += (_, resp) =>
        {
            if (reg.Agent != agent) return;
            NotePush(reg, resp);
            SetRegistration(reg, "registered", null);
        };
        agent.RegistrationTemporaryFailure += (_, resp, err) => { if (reg.Agent == agent) SetRegistration(reg, "failed", Explain(a, resp, err) + ". Retrying…"); };
        agent.RegistrationFailed += (_, resp, err) => { if (reg.Agent == agent) SetRegistration(reg, "failed", Explain(a, resp, err)); };
        agent.RegistrationRemoved += (_, _) => { if (reg.Agent == agent) SetRegistration(reg, "off", null); };
        if (why != null) Log?.Invoke($"{a.Label}: registering {a.Aor} ({why})");
        SetRegistration(reg, "registering", null);
        agent.Start();
    }

    private static void StopRegistration(AccountRegistration reg, bool unregister = true)
    {
        var agent = reg.Agent;
        reg.Agent = null;
        reg.RegisteredAs = null;
        // Unregisters (Expires: 0) if it was registered.
        agent?.Stop(unregister);
    }

    /// <summary>A registration failure in plain words, with the server's own response after it.</summary>
    private static string Explain(SipAccount a, SIPResponse? resp, string err)
    {
        if (resp != null)
        {
            var said = $"({resp.StatusCode} {resp.ReasonPhrase})";
            return resp.StatusCode switch
            {
                401 or 403 or 407 => $"Wrong username or password {said}",
                404 => $"{a.Host} doesn't know the user {a.Username} {said}",
                423 => $"The server wants a longer expiry {said}",
                >= 500 => $"The server had a problem {said}",
                _ => $"The server said {resp.StatusCode} {resp.ReasonPhrase}",
            };
        }
        if (err.Contains("Could not resolve", StringComparison.OrdinalIgnoreCase)) return $"Can't find the server {a.Host} (DNS lookup failed)";
        if (err.Contains("Timeout", StringComparison.OrdinalIgnoreCase) || err.Contains("maximum number", StringComparison.OrdinalIgnoreCase))
            return $"No answer from {a.Host}";
        return err.TrimEnd('.');
    }

    private SipAccount? AccountById(string? id)
    {
        lock (_accounts) return id != null && _accounts.TryGetValue(id, out var r) ? r.Account.Clone() : null;
    }

    /// <summary>
    /// The account an incoming call was made to: the one whose user and domain are in its To
    /// header (what a registrar forwards to us), or null for a direct call.
    /// </summary>
    private SipAccount? AccountForIncoming(SIPRequest req)
    {
        lock (_accounts)
        {
            var enabled = _accounts.Values.Select(r => r.Account).Where(a => a.Enabled).ToList();
            SipAccount? ByUser(SIPURI? uri) => uri == null || string.IsNullOrEmpty(uri.User) ? null
                : enabled.FirstOrDefault(a => string.Equals(a.Username, uri.User, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.Domain, uri.HostAddress, StringComparison.OrdinalIgnoreCase))
                ?? enabled.FirstOrDefault(a => string.Equals(a.Username, uri.User, StringComparison.OrdinalIgnoreCase));
            // To names who they called; a server that calls the registered contact may rewrite To
            // to it (sipsorcery.com does), and then the user in our contact (the request URI)
            // says which account. With one account it can only be that one.
            return (ByUser(req.Header.To?.ToURI) ?? ByUser(req.URI) ?? (enabled.Count == 1 ? enabled[0] : null))?.Clone();
        }
    }

    /// <summary>
    /// Turns what was typed into a SIP URI: a full sip: URI as is, user@host as a sip: URI, and a
    /// bare number or name as a user at the account's server.
    /// </summary>
    public static string ResolveAddress(string typed, SipAccount? account)
    {
        typed = typed.Trim();
        if (typed.StartsWith("sip:", StringComparison.OrdinalIgnoreCase) || typed.StartsWith("sips:", StringComparison.OrdinalIgnoreCase)) return typed;
        if (typed.Contains('@')) return "sip:" + typed;
        if (account != null) return $"sip:{typed}@{account.Host}";
        return "sip:" + typed;   // e.g. an IP address or host name
    }

    /// <summary>
    /// A call to the account's own domain goes to its server, so on the account's transport
    /// (TLS to sipsorcery.com, say), unless the address names one.
    /// </summary>
    private static void OnAccountTransport(SIPURI dst, SipAccount a)
    {
        if (a.Protocol != SIPProtocolsEnum.udp && dst.Scheme == SIPSchemesEnum.sip
            && !dst.Parameters.Has("transport")
            && (string.Equals(dst.Host, a.Host, StringComparison.OrdinalIgnoreCase) || string.Equals(dst.HostAddress, a.Domain, StringComparison.OrdinalIgnoreCase)))
        {
            dst.Protocol = a.Protocol;
        }
    }

    /// <summary>Calls that are calling, ringing or connected.</summary>
    private int LiveCount => _calls.Count(c => c.Live);

    private Call NewCall()
    {
        var c = new Call { Id = (++_nextId).ToString(), TextState = _settings.OfferText ? "off" : "disabled" };
        _calls.Add(c);
        return c;
    }

    /// <summary>
    /// Places a call, alongside any others: a video call offers audio and video, an audio call
    /// leaves video out (it can be added later). Returns the new call at once, or null if there
    /// are already <see cref="MaxCalls"/>; the INVITE goes on in the background. If they turn the
    /// offer down because of its media profile (see <see cref="WantsOtherMedia"/>), it's placed
    /// again straight away with the other kind: WebRTC instead of plain RTP, or the other way round.
    /// A bare 488 to plain RTP with SDES keys on RTP/AVP is first tried once more with them on
    /// RTP/SAVP: a phone that requires SRTP (MicroSIP, pjsip, with SRTP mandatory) turns down
    /// RTP/AVP whatever keys it carries. That has to come before WebRTC for such a phone, as
    /// pjsip doesn't do BUNDLE: it answers a WebRTC offer with an ICE and DTLS session per m-line,
    /// of which our one bundled transport only ever completes the first, so there's no video.
    /// <paramref name="media"/> (a contact's, <see cref="ContactMedia"/>) skips all that: the
    /// first INVITE offers it, and a refusal ends the call.
    /// </summary>
    /// <remarks><paramref name="test"/> makes it a connection test call (docs/bandwidth-test.md): no
    /// camera video, and a video line offering only the probe's format instead. <paramref name="relayOnly"/>
    /// puts Always relay on for this call alone (Test through the relay).</remarks>
    public Call? Dial(string typed, bool video, string? accountId, string? media = null, bool test = false, bool relayOnly = false)
    {
        Call c;
        lock (_lock)
        {
            if (LiveCount >= MaxCalls) { Log?.Invoke($"not calling {typed}: already {MaxCalls} calls"); return null; }
            c = NewCall();
            // The chosen account, if it's enabled; with none, a direct call with no credentials.
            c.Account = AccountById(accountId) is { Enabled: true } acct ? acct : null;
            c.Remote = ResolveAddress(typed, c.Account);
            c.Outgoing = true;
            c.Test = test;
            c.TestRelayOnly = test && relayOnly;
            if (test) Log?.Invoke($"connection test call to {c.Remote}{(c.TestRelayOnly ? ", through the relay only" : "")}");
            // WebRTC media for an address that says transport=ws (a browser phone), or for every
            // call with --webrtc. Otherwise plain RTP, and a browser behind a server says so with
            // a 488 (see WantsOtherMedia).
            c.WebRtc = IsWebSocketUri(c.Remote) || _settings.WebRtcCalls;
            if (media != null)
            {
                c.MediaSet = true;
                c.WebRtc = media == ContactMedia.WebRtc;
                c.RequireSrtp = media == ContactMedia.Srtp;
                Log?.Invoke($"calling with {MediaKind(c)} media, as set for the contact");
            }
            c.Ua = NewUserAgent(c);
            c.Rtp = NewSession(c, video && _settings.OfferVideo);
            SetState(c, CallState.Calling);
        }
        _ = Task.Run(() => DialAsync(c, video));
        return c;
    }

    private async Task DialAsync(Call c, bool video)
    {
        // Turned down for its media, the call is placed again with other media, each change at most
        // once: on to RTP/SAVP (after a bare 488 to plain RTP), and over to the other kind of media
        // (WebRTC or plain RTP). So at most three INVITEs. A contact's media (MediaSet) never changes.
        bool switchedKind = false;
        while (true)
        {
            var (ua, rtp) = (c.Ua!, c.Rtp!);
            var (ok, failure, response) = await CallOnceAsync(c, ua, rtp);
            if (ok) { await ConnectedAsync(c, rtp); return; }

            lock (_lock)
            {
                bool stillOurs = c.Ua == ua && c.State == CallState.Calling;   // nobody hung up meanwhile
                bool toSavp = !c.WebRtc && !c.RequireSrtp && _settings.OfferSrtp && IsBare488(response);
                bool changeLeft = toSavp || !switchedKind;
                if (!c.MediaSet && stillOurs && changeLeft && WantsOtherMedia(response, c.WebRtc))
                {
                    string tried = MediaKind(c);
                    if (toSavp) c.RequireSrtp = true;
                    else { c.WebRtc = !c.WebRtc; switchedKind = true; }
                    var why = IsFailedMediaTransport(response!.StatusCode, response.ReasonPhrase) ? response.ReasonPhrase
                        : response.Header.Warning ?? (string.IsNullOrWhiteSpace(response.Body) ? "no reason given" : "their SDP");
                    Log?.Invoke($"they can't take {tried} media ({response.StatusCode}, {why}); calling again with {MediaKind(c)}");
                    rtp.Close("retrying with other media");
                    c.Ua = NewUserAgent(c);
                    c.Rtp = NewSession(c, video && _settings.OfferVideo);
                    continue;
                }
            }
            if (c.Ua == ua) End(c, failure ?? "Call failed");
            return;
        }
    }

    /// <summary>
    /// Waits, up to <see cref="CandidatesWaitMs"/>, for a WebRTC call's candidates from its STUN and
    /// TURN servers, so the offer or answer about to be made has them: SIP has no trickle ICE, and
    /// the SDP the library makes for SIP (CreateOffer, CreateAnswer) has only the candidates
    /// gathered so far. Gathering starts as the session's made.
    /// </summary>
    private async Task CandidatesAsync(Call c, RTPSession rtp, string sdp)
    {
        if (!c.IceServers || rtp is not RTCPeerConnection pc || pc.iceGatheringState == RTCIceGatheringState.complete) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Gathering(RTCIceGatheringState s) { if (s == RTCIceGatheringState.complete) done.TrySetResult(); }
        pc.onicegatheringstatechange += Gathering;
        try
        {
            if (pc.iceGatheringState == RTCIceGatheringState.complete) return;
            var started = DateTime.Now;
            if (await Task.WhenAny(done.Task, Task.Delay(CandidatesWaitMs)) == done.Task)
                Log?.Invoke($"call {c.Id}: ICE: the {sdp} waited {(DateTime.Now - started).TotalMilliseconds:0} ms for the STUN and TURN candidates");
            else
                Log?.Invoke($"call {c.Id}: ICE: still gathering after {CandidatesWaitMs / 1000} s; the {sdp} has the candidates found so far");
            // Only with Always relay, when the relay didn't answer: the far end gets nothing to check.
            if (pc.GetRtpChannel().Candidates.Count == 0)
                Log?.Invoke($"call {c.Id}: ICE: the {sdp} has no candidates: the relay didn't answer, and Always relay leaves out the others");
        }
        finally { pc.onicegatheringstatechange -= Gathering; }
    }

    /// <summary>One INVITE: whether it was answered, and if not, why and the response that said so.</summary>
    private async Task<(bool Ok, string? Failure, SIPResponse? Response)> CallOnceAsync(Call c, SIPUserAgent ua, RTPSession rtp)
    {
        string? failure = null;
        SIPResponse? response = null;
        // A failure with a 2xx is their answer turned down here: media we can't use (e.g. plain RTP
        // to our WebRTC offer, from a SIP phone with --webrtc).
        // When it started ringing: a failure after that, other than a refusal, is the far end (or a
        // server on the way) giving up on an unanswered call, whatever its reason phrase says.
        DateTime? ringing = null;
        ua.ClientCallRinging += (_, _) => ringing ??= DateTime.Now;
        ua.ClientCallFailed += (_, err, resp) =>
        {
            // The same user agent places the call to a transfer's target (see TransferRequested):
            // that's the transfer's business, not this call's.
            if (c.State == CallState.Connected) return;
            response = resp;
            c.FailureResponse = resp is { StatusCode: >= 300 } ? $"{resp.StatusCode} {resp.ReasonPhrase}".TrimEnd() : null;
            string said = resp != null ? $"{resp.StatusCode} {resp.ReasonPhrase}" : "";
            failure = resp is { StatusCode: >= 200 and < 300 } ? "Their answer's media doesn't match ours"
                : resp is { Status: SIPResponseStatusCodesEnum.NotAcceptableHere } ? "They can't take this call's media (488)"
                : resp != null && IsFailedMediaTransport(resp.StatusCode, resp.ReasonPhrase)
                    ? $"They can't take this call's media ({resp.StatusCode})"
                : resp != null && ringing is { } r && resp.StatusCode is 408 or 480 or 487
                    ? $"Not answered: rang for {(DateTime.Now - r).TotalSeconds:0} s, then the far end said {said}"
                : resp != null ? $"The far end said {said}" : err;
        };
        ua.ClientCallAnswered += (_, resp) => c.TheirPhone = resp?.Header.Server ?? resp?.Header.UserAgent;
        var a = c.Account;
        // A test call says it takes the test's results by INFO (RFC 6086's Recv-Info).
        var headers = c.Test ? new List<string> { $"Recv-Info: {PathProbe.InfoPackage}" } : null;
        try
        {
            await CandidatesAsync(c, rtp, "offer");
            if (a == null && headers == null) return (await ua.Call(c.Remote, null, null, rtp), failure, response);
            if (a == null)
            {
                // As the user agent's own Call(dst, …) makes it, with the header.
                var to = SIPURI.ParseSIPURIRelaxed(c.Remote);
                var plain = new SIPCallDescriptor(SIPConstants.SIP_DEFAULT_USERNAME, null, to.ToString(), SIPConstants.SIP_DEFAULT_FROMURI,
                    to.CanonicalAddress, null, headers, null, SIPCallDirection.Out, SDP.SDP_MIME_CONTENTTYPE, null, null);
                return (await ua.Call(plain, rtp), failure, response);
            }
            // From the account's address and display name, with its credentials if challenged.
            var dst = SIPURI.ParseSIPURIRelaxed(c.Remote);
            OnAccountTransport(dst, a);
            var from = new SIPFromHeader(a.DisplayName, SIPURI.ParseSIPURIRelaxed($"sip:{a.Username}@{a.Host}"), null).ToString();
            var descriptor = new SIPCallDescriptor(a.AuthUser, a.Password, dst.ToString(), from, dst.CanonicalAddress,
                null, headers, null, SIPCallDirection.Out, SDP.SDP_MIME_CONTENTTYPE, null, null);
            return (await ua.Call(descriptor, rtp), failure, response);
        }
        catch (Exception ex)
        {
            return (false, ex.Message, response);
        }
    }

    /// <summary>
    /// A 488 that says our media profile was the problem, not the codecs, so the other kind of
    /// media might work: Warning 302 "Incompatible transport protocol" (RFC 3261 20.43; codecs
    /// would be 305), or an SDP of what they can take (21.4.26) on the other kind of profile. The
    /// web softphone sends both when it gets a plain RTP offer. A bare 488, with neither (a server
    /// on the way may drop them), is retried too: one more INVITE is all it costs if it was the
    /// codecs. Any other 488 isn't retried.
    /// Also <c>406 Failed creating media transport</c>: what sipsorcery.com's server says when it
    /// can't set up the media our offer asked for (a browser's DTLS-SRTP, or plain RTP to one), so
    /// the other kind might work. Any other 406 isn't retried. And <c>480 Failed creating media
    /// transport</c>: what pjsip (MicroSIP) says when its account's media encryption is DTLS-SRTP
    /// (as it must be to call the web softphone) and the offer is plain RTP or SDES on RTP/SAVP, so
    /// WebRTC's DTLS-SRTP might work. Any other 480 isn't retried (it's an unanswered call).
    /// </summary>
    private const string FailedMediaTransport = "Failed creating media transport";

    /// <summary>A 406 or 480 "Failed creating media transport": they couldn't set up the media our offer asked for.</summary>
    private static bool IsFailedMediaTransport(int status, string? reason) =>
        status is 406 or 480 && string.Equals(reason?.Trim(), FailedMediaTransport, StringComparison.OrdinalIgnoreCase);

    /// <summary>The kind of media a call offers, for the log.</summary>
    private static string MediaKind(Call c) => c.WebRtc ? "WebRTC" : c.RequireSrtp ? "SRTP (RTP/SAVP)" : "plain RTP";

    /// <summary>A 488 with no Warning and no SDP: no say in what was wrong with our offer.</summary>
    private static bool IsBare488(SIPResponse? resp) =>
        resp is { Status: SIPResponseStatusCodesEnum.NotAcceptableHere } &&
        string.IsNullOrWhiteSpace(resp.Header.Warning) && string.IsNullOrWhiteSpace(resp.Body);

    private static bool WantsOtherMedia(SIPResponse? resp, bool offeredWebRtc)
    {
        if (resp != null && IsFailedMediaTransport(resp.StatusCode, resp.ReasonPhrase)) return true;
        if (resp is not { Status: SIPResponseStatusCodesEnum.NotAcceptableHere }) return false;
        var warning = resp.Header.Warning;
        if (warning is { } w && System.Text.RegularExpressions.Regex.IsMatch(w, @"(^|,)\s*302\s")) return true;
        bool sdp = !string.IsNullOrWhiteSpace(resp.Body) && resp.Header.ContentType?.Contains("sdp", StringComparison.OrdinalIgnoreCase) == true;
        if (!sdp) return string.IsNullOrWhiteSpace(warning);
        return IsWebRtcOffer(resp.Body) != offeredWebRtc;
    }

    public async Task AnswerAsync(string id)
    {
        Call? c;
        SIPUserAgent? ua;
        SIPServerUserAgent? uas;
        RTPSession rtp;
        lock (_lock)
        {
            c = _calls.FirstOrDefault(x => x.Id == id);
            // Once: a second answer while the first is under way (a double click) would make its
            // own media session, fail, and end the call.
            if (c == null || c.State != CallState.Ringing || c.Incoming == null || c.Answering) return;
            c.Answering = true;
            (ua, uas) = (c.Ua, c.Incoming);
            // Video only if they offered it (or sent no offer, so ours is the offer). A WebRTC
            // answer can't add a stream the offer didn't have (RTCPeerConnection would put our
            // video in as an extra m-line, and the browser rejects the answer). On a SIP call a
            // video track they didn't offer stayed in the session unused, and our next offer
            // (putting the call on hold, or calling a transfer target on it) added video to an
            // audio call. Video they add later is still taken (OnRemoteMediaStreamAdded).
            rtp = NewSession(c, c.IncomingVideo, c.IncomingOffer);
            c.Rtp = rtp;
        }
        await CandidatesAsync(c, rtp, "answer");
        var headers = c.Test ? new[] { $"Recv-Info: {PathProbe.InfoPackage}" } : null;
        if (ua != null && uas != null && await ua.Answer(uas, rtp, headers)) await ConnectedAsync(c, rtp);
        else End(c, "Couldn't answer");
    }

    public void Decline(string id)
    {
        var c = Find(id);
        if (c == null) return;
        lock (_lock)
        {
            if (c.State != CallState.Ringing) return;
            c.Incoming?.Reject(SIPResponseStatusCodesEnum.BusyHere, null);
        }
        End(c, "Declined");
    }

    public void Hangup(string id, string reason = "You hung up")
    {
        var c = Find(id);
        if (c == null) return;
        lock (_lock)
        {
            if (c.State == CallState.Ringing) { Decline(id); return; }
            if (c.State is not (CallState.Calling or CallState.Connected)) return;
            // SIPUserAgent raises OnCallHungup from inside its own Hangup, which would record
            // this as "They hung up". (Ending the call here first instead stops the BYE: the
            // user agent only sends one while the call is still up.)
            c.HangingUp = true;
            if (c.State == CallState.Calling) c.Ua?.Cancel();
            // While we're calling a transfer's target, the user agent's call is that one: cancel
            // it, and hang up on the transferor ourselves (its Hangup would do neither).
            else if (c.Transfer is { Role: "in", Status: "calling" } t)
            {
                c.Ua?.Cancel();
                if (!t.TransferorGone) try { t.Dialogue?.Hangup(_transport, null); } catch { }
            }
            else c.Ua?.Hangup();
        }
        End(c, reason);
    }

    /// <summary>
    /// Puts a connected call on hold, or takes it off. With music on hold (the account's Hold,
    /// and the default) nothing is signalled: the page sends them music instead of the microphone
    /// and stops playing theirs, and media keeps flowing both ways. With SIP hold it's a
    /// re-INVITE with our media sendonly (the far end's phone shows it's held), or sendrecv
    /// again, and the page sends silence. One re-INVITE at a time per call: switching calls
    /// quickly (hold, resume, hold) would otherwise send a second while the first is still out,
    /// and the far end answers that 491.
    /// A change asked for meanwhile waits, and only the last one counts.
    /// </summary>
    public void Hold(string id, bool hold, bool resumed = false)
    {
        var c = Find(id);
        if (c == null) return;
        lock (_lock)
        {
            if (c.State != CallState.Connected || c.Ua == null) return;
            // Resume pressed after a failed transfer is the answer to it: the note goes. Switching to
            // the call (which resumes it too) keeps it, so the call's bar can say what went wrong.
            bool cleared = !hold && resumed && c.Transfer is { Role: "out", Status: "failed" } && ClearTransfer(c);
            // (A cancelled one's note stays its few seconds: it's saying what may still happen.)
            if (c.HoldMode != "sip")
            {
                if (c.Held == hold) { if (cleared) Changed?.Invoke(); return; }
                c.Held = c.HoldWanted = hold;
                Log?.Invoke($"{(hold ? "holding" : "resuming")} {c.Remote}: music on hold, nothing signalled");
            }
            else if (c.HoldTimer != null)
            {
                c.HoldWanted = hold;
                Log?.Invoke($"{(hold ? "hold" : "resume")} {c.Remote}: after the re-INVITE that's out");
                return;
            }
            else
            {
                c.HoldWanted = hold;
                if (!SendHold(c)) return;
            }
        }
        Changed?.Invoke();
    }

    /// <summary>Sends the re-INVITE for <see cref="Call.HoldWanted"/>, if it isn't what we have. Under the lock.</summary>
    private bool SendHold(Call c)
    {
        if (c.Held == c.HoldWanted || c.Ua == null) return false;
        c.Held = c.HoldWanted;
        Log?.Invoke($"{(c.Held ? "holding" : "resuming")} {c.Remote}: re-INVITE");
        // Done when their answer sets the remote description (OnRemoteDescriptionChanged), or
        // after a few seconds if it doesn't come (turned down, or lost).
        c.HoldTimer = new System.Threading.Timer(_ => HoldDone(c), null, HoldAnswerMs, Timeout.Infinite);
        if (c.Held) c.Ua.PutOnHold(); else c.Ua.TakeOffHold();
        return true;
    }

    private const int HoldAnswerMs = 4000;
    private const int HoldSettleMs = 250;

    /// <summary>The hold or resume re-INVITE is answered (or gave up): send the next one, if asked for.</summary>
    private void HoldDone(Call c)
    {
        if (Interlocked.Exchange(ref c.HoldTimer, null) is not { } t) return;
        t.Dispose();
        bool sent;
        lock (_lock) sent = c.State == CallState.Connected && SendHold(c);
        if (sent) Changed?.Invoke();
    }

    public void SetPageAnswer(string id, string sdp) => Find(id)?.Media?.SetPageAnswer(sdp);

    // ---- Transfer (RFC 3515 REFER, RFC 5589) ----
    // Ours: blind sends a REFER asking them to call an address; attended sends one asking them to
    // call the party on another of our calls, with Replaces (RFC 3891) so that call is taken over.
    // How it goes comes back in NOTIFYs with a sipfrag ("SIP/2.0 180 Ringing", then 200 OK or why
    // not). Done, they hang up on us (we do, if they don't). Blind, the call isn't held: they may
    // be asked whether to go (a phone like this one asks), and can talk it over with you meanwhile;
    // their phone holds us itself while it calls the target, and if it doesn't go ahead you're
    // simply still talking. Attended, both calls are held (you've put them on hold to speak to the
    // target), and a failed one stays held for you to resume or end. Theirs: a REFER on one of our
    // calls is accepted and you're asked (see TransferRequested and TransferConfirm), and the user
    // agent calls the target on the same media, hanging up on the transferor once it's answered.
    // An INVITE with Replaces for one of our calls is taken over in place by that call's user agent.

    /// <summary>How long our REFER waits for 202 Accepted. A phone that asks its user (as this one does) answers 202 first, and asks after.</summary>
    private const int ReferAnswerMs = 10000;
    /// <summary>How long a transfer to us waits for your Accept or Decline before it's declined (see <see cref="TransferConfirm"/>).</summary>
    private const int TransferDecideMs = 20000;
    /// <summary>
    /// The final NOTIFY when you decline a transfer, after its 202: our own transferor knows it by
    /// its reason phrase, and says they declined it; to another phone it's the transfer failing.
    /// </summary>
    private const string TransferDeclinedFrag = "603 Transfer declined";
    /// <summary>The same, when you didn't answer in time.</summary>
    private const string TransferUnansweredFrag = "603 Transfer not answered";
    /// <summary>How long a transfer they accepted can go without an outcome before we say we don't know.</summary>
    private const int TransferOutcomeMs = 60000;
    /// <summary>How long after a 200 OK NOTIFY we wait for their BYE before hanging up ourselves.</summary>
    private const int TransferByeMs = 3000;
    /// <summary>How long a transfer done to us (or failed) stays on the call's note.</summary>
    private const int TransferNoteMs = 8000;

    /// <summary>
    /// Transfers a connected call to an address (blind). <paramref name="label"/> is what to call
    /// the target ("Dave"); without one, their address's user part. A bare name or number goes to
    /// the call's account's server. No From account comes into it: the REFER goes on the call's
    /// dialog, and the far end places the new call as itself.
    /// </summary>
    public async Task BlindTransfer(string id, string typed, string? label)
    {
        var c = Find(id);
        SIPUserAgent ua;
        SIPURI? uri;
        SipAccount? a;
        lock (_lock)
        {
            if (c == null || c.State != CallState.Connected || c.Ua == null || TransferBusy(c)) return;
            var address = ResolveAddress(typed, c.Account);
            var target = string.IsNullOrWhiteSpace(label) ? ShortName(address) : label.Trim();
            if (string.IsNullOrWhiteSpace(typed) || !SIPURI.TryParse(address, out uri) || uri == null)
            {
                c.Transfer = new TransferInfo { Role = "out", Target = target, Status = "failed", Detail = $"\"{typed}\" isn't an address to transfer to", Reason = $"\"{typed}\" isn't an address" };
                Changed?.Invoke();
                return;
            }
            // On the call's account's own server, its transport goes in the Refer-To (TLS, say), so
            // their phone reaches it the way we would.
            if (c.Account is { } acct) OnAccountTransport(uri, acct);
            c.Transfer = new TransferInfo { Role = "out", Target = target, Status = "asking", Detail = $"Asking {ShortName(c.Remote)}'s phone to call {target}…" };
            (ua, a) = (c.Ua, c.Account);
            Log?.Invoke($"call {c.Id}: blind transfer of {c.Remote} to {uri}: REFER");
        }
        // Not held (see above): they may be deciding, and can talk to you while they do.
        Changed?.Invoke();
        var asked = DateTime.Now;
        bool ok = await ua.BlindTransfer(uri, TimeSpan.FromMilliseconds(ReferAnswerMs), CancellationToken.None, null, a?.AuthUser, a?.Password);
        ReferAnswered(c, ua, ok, DateTime.Now - asked);
    }

    /// <summary>
    /// Joins a connected call to another (attended): <paramref name="id"/>'s far end is asked to
    /// call <paramref name="targetId"/>'s, replacing our call with them. Done, both calls end.
    /// </summary>
    public async Task AttendedTransfer(string id, string targetId)
    {
        Call? c = Find(id), t = Find(targetId);
        SIPUserAgent ua;
        SIPDialogue dialogue;
        SipAccount? a;
        lock (_lock)
        {
            if (c == null || t == null || c == t || c.State != CallState.Connected || t.State != CallState.Connected
                || c.Ua == null || t.Ua?.Dialogue == null || TransferBusy(c) || TransferBusy(t)) return;
            string cName = ShortName(c.Remote), tName = ShortName(t.Remote);
            c.Transfer = new TransferInfo { Role = "out", Target = tName, Attended = true, PartnerId = t.Id, Referred = true, Detail = $"Asking {cName}'s phone to join {tName}…" };
            t.Transfer = new TransferInfo { Role = "out", Target = cName, Attended = true, PartnerId = c.Id, Detail = $"Joining {cName} with {tName}…" };
            (ua, dialogue, a) = (c.Ua, t.Ua.Dialogue, c.Account);
            Log?.Invoke($"call {c.Id}: attended transfer of {c.Remote} to call {t.Id} ({t.Remote}): REFER with Replaces");
        }
        Hold(id, true);
        Hold(targetId, true);
        Changed?.Invoke();
        var asked = DateTime.Now;
        bool ok = await ua.AttendedTransfer(dialogue, TimeSpan.FromMilliseconds(ReferAnswerMs), CancellationToken.None, null, a?.AuthUser, a?.Password);
        ReferAnswered(c, ua, ok, DateTime.Now - asked);
    }

    /// <summary>
    /// Cancel on a transfer under way. Ours: SIP has no way to call off a REFER they've accepted
    /// (RFC 3515), so this is the most we can do: forget the transfer, take the call (both,
    /// attended) off hold and carry on. If their phone still gets through, it hangs up on us as
    /// a transferee does, and the call ends "They hung up"; the note says so for a few seconds.
    /// Theirs (being transferred): see below.
    /// </summary>
    public void CancelTransfer(string id)
    {
        var c = Find(id);
        if (c == null) return;
        if (c.Transfer?.Role == "in") { CancelTransferToUs(c); return; }
        Call? partner;
        bool attended = false;
        lock (_lock)
        {
            if (c.Transfer is not { CanCancel: true, Role: "out" } t) return;
            attended = t.Attended;
            var them = ShortName(c.Remote);
            t.Cancelled = true;
            c.CancelledTransferTo = t.Target;
            partner = t.PartnerId == null ? null : _calls.FirstOrDefault(x => x.Id == t.PartnerId);
            if (partner != null) partner.CancelledTransferTo = ShortName(c.Remote);
            SetTransfer(c, "cancelled", $"Transfer to {t.Target} cancelled. If {them}'s phone still goes ahead with it, it will leave this call.");
            Log?.Invoke($"call {c.Id}: you cancelled the transfer to {t.Target}: back on the call (their phone may still go ahead: SIP can't call back a REFER)");
            _ = ClearTransferLater(c, t);
            if (partner?.Transfer is { } pt) _ = ClearTransferLater(partner, pt);
        }
        // Attended, the transfer held both calls: back on this one. Blind held nothing.
        if (attended)
        {
            Hold(id, false);
            if (partner != null) Hold(partner.Id, false);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Being transferred: you'd rather stay with the transferor. The call to the target is
    /// cancelled (CANCEL), which the user agent takes as the transfer failing: it takes the
    /// transferor off hold and the call carries on with them, who hear "487 Request Terminated".
    /// Before the target's phone has answered anything there's nothing to CANCEL yet: it goes
    /// when the first response comes (see NewUserAgent). Not once the transferor has hung up
    /// (there's no one to go back to: Hang up is the way out then).
    /// </summary>
    private void CancelTransferToUs(Call c)
    {
        ISIPClientUserAgent? uac;
        lock (_lock)
        {
            if (c.Transfer is not { CanCancel: true, Role: "in" } t) return;
            t.Cancelled = true;
            t.Detail = $"Cancelling the transfer to {t.Target}, back to {t.By}…";
            uac = t.TargetCall;
            Log?.Invoke($"call {c.Id}: you cancelled {t.By}'s transfer to {t.Target}{(uac == null ? " (the CANCEL goes once it's answered anything)" : "")}");
        }
        Changed?.Invoke();
        try { uac?.Cancel(); } catch (Exception ex) { Log?.Invoke($"call {c.Id}: cancelling the call to the transfer's target: {ex.Message}"); }
    }

    /// <summary>
    /// Our blind transfer, accepted and under way on their phone: you hang up and leave it to
    /// them, as a blind transfer usually goes (RFC 5589 lets the transferor hang up once it has
    /// its 202). SIP has no way to call the transfer off once it's accepted, so this is the only
    /// choice besides waiting for how it goes, with the call on hold.
    /// </summary>
    public void LeaveTransfer(string id)
    {
        var c = Find(id);
        if (c == null) return;
        string target;
        lock (_lock)
        {
            if (c.State != CallState.Connected || c.Ua == null || c.Transfer is not { CanLeave: true } t) return;
            target = t.Target;
            Log?.Invoke($"call {c.Id}: hanging up, leaving the transfer to {target} to {c.Remote}'s phone");
            c.HangingUp = true;
            c.Ua.Hangup();
        }
        c.TransferNote = $"Transferred to {target} (you left it to their phone)";
        End(c, c.TransferNote);
    }

    /// <summary>Being transferred: your answer to their request (Accept or Decline). See <see cref="TransferRequested"/>.</summary>
    public void AnswerTransfer(string id, bool accept)
    {
        var c = Find(id);
        if (c == null) return;
        TaskCompletionSource<bool>? decision;
        lock (_lock) decision = c.Transfer is { CanAnswer: true } t ? t.Decision : null;
        decision?.TrySetResult(accept);
    }

    /// <summary>Drops a transfer's note (a failed one, once you've seen it).</summary>
    public void DismissTransfer(string id)
    {
        var c = Find(id);
        if (c == null) return;
        bool cleared;
        lock (_lock) cleared = c.Transfer is { Status: "failed" or "done" or "cancelled" or "declined" } && ClearTransfer(c);
        if (cleared) Changed?.Invoke();
    }

    /// <summary>A transfer is under way on the call (ours or theirs). Under the lock.</summary>
    private static bool TransferBusy(Call c) => c.Transfer is { Status: "asking" or "calling" or "offered" };

    /// <summary>Removes a call's transfer, and its partner's if it's the same one. Under the lock.</summary>
    private bool ClearTransfer(Call c)
    {
        if (c.Transfer is not { } t) return false;
        c.Transfer = null;
        if (t.PartnerId != null && _calls.FirstOrDefault(x => x.Id == t.PartnerId) is { Transfer.PartnerId: var p } partner && p == c.Id) partner.Transfer = null;
        return true;
    }

    /// <summary>Sets our transfer's status on the call, and on the other call of an attended one. Under the lock.</summary>
    private void SetTransfer(Call c, string status, string? detail, string? reason = null)
    {
        if (c.Transfer is not { } t) return;
        t.Status = status;
        t.Detail = detail;
        t.Reason = reason;
        if (t.PartnerId != null && _calls.FirstOrDefault(x => x.Id == t.PartnerId) is { Transfer: { } pt } partner && pt.PartnerId == c.Id)
        {
            pt.Status = status;
            pt.Detail = detail;
            pt.Reason = reason;
            pt.Rang = t.Rang;
        }
    }

    /// <summary>Our REFER's answer: 202 Accepted (true), or turned down or unanswered.</summary>
    private void ReferAnswered(Call c, SIPUserAgent ua, bool accepted, TimeSpan took)
    {
        lock (_lock)
        {
            if (c.Ua != ua || c.Transfer is not { Role: "out", Status: "asking" } t) return;
            var them = ShortName(c.Remote);
            if (accepted)
            {
                Log?.Invoke($"call {c.Id}: transfer accepted (202): {them} is calling {t.Target}");
                SetTransfer(c, "calling", t.Attended ? $"Joining {them} with {t.Target}…" : $"Transferring to {t.Target}…");
                // A phone that sends no NOTIFYs (norefersub) still hangs up on us when it's done;
                // one that does neither leaves us not knowing.
                _ = Task.Delay(TransferOutcomeMs).ContinueWith(_ =>
                {
                    lock (_lock)
                    {
                        if (c.Ua != ua || c.Transfer != t || t.Status != "calling") return;
                        SetTransfer(c, "failed", $"No word from {them}'s phone on how the transfer went.{StillThere(t)}", $"no word from {them}'s phone");
                    }
                    Changed?.Invoke();
                });
            }
            else
            {
                bool quick = took.TotalMilliseconds < ReferAnswerMs - 500;
                // Turned down at once: their phone won't take it (a browser phone, say), or a proxy
                // answered for it (sipsorcery.com's 408 when the phone hasn't). A person declining
                // comes later, in a NOTIFY (see OnTransferNotify).
                Log?.Invoke($"call {c.Id}: transfer {(quick ? "turned down" : "not answered")} by {them}'s phone");
                SetTransfer(c, "failed", quick ? $"{them}'s phone turned the transfer down.{StillThere(t)}"
                    : $"{them}'s phone didn't answer the transfer request.{StillThere(t)}",
                    quick ? $"{them}'s phone turned it down" : $"no answer from {them}'s phone");
            }
        }
        Changed?.Invoke();
    }

    /// <summary>After a transfer of ours fails: where the call is. Attended, on hold (the transfer held it); blind, still going.</summary>
    private static string StillThere(TransferInfo t) => t.Attended ? " The call is still on hold: Resume, or Try again." : " You're still on the call: Try again, if you like.";

    /// <summary>A NOTIFY on our transfer: the sipfrag of their call to the target, e.g. "SIP/2.0 180 Ringing".</summary>
    private void OnTransferNotify(Call c, SIPUserAgent ua, string sipfrag)
    {
        var m = System.Text.RegularExpressions.Regex.Match(sipfrag ?? "", @"^SIP/2\.0\s+(?<code>\d{3})\s*(?<reason>[^\r\n]*)");
        if (!m.Success) return;
        int code = int.Parse(m.Groups["code"].Value);
        string reason = m.Groups["reason"].Value.Trim();
        lock (_lock)
        {
            // An outcome after a failure we'd already given (the timeout, say) still counts.
            if (c.Ua != ua || c.State != CallState.Connected || c.Transfer is not { Role: "out", Status: "asking" or "calling" or "failed", Cancelled: false } t) return;
            Log?.Invoke($"call {c.Id}: transfer NOTIFY {code} {reason}");
            var them = ShortName(c.Remote);
            if (code < 200)
            {
                // NOTIFYs can arrive out of order (a phone that sends 100 Trying late): ringing stays.
                if (t.Status == "failed" || (t.Rang && code is not (180 or 183))) return;
                if (code is 180 or 183) t.Rang = true;
                SetTransfer(c, "calling", code is 180 or 183 ? $"{t.Target} is ringing…{(t.Attended ? $" {them} is on hold." : "")}" : t.Attended ? $"Joining {them} with {t.Target}…" : $"Transferring to {t.Target}…");
            }
            else if (code < 300)
            {
                SetTransfer(c, "done", t.Attended ? $"{them} and {t.Target} are talking" : $"Transferred to {t.Target}");
                // They hang up on us now (both of them, attended); if not, we do.
                var partner = t.PartnerId == null ? null : _calls.FirstOrDefault(x => x.Id == t.PartnerId);
                foreach (var leg in new[] { c, partner })
                {
                    if (leg?.Ua is not { } legUa || leg.Transfer is not { } lt) continue;
                    _ = Task.Delay(TransferByeMs).ContinueWith(_ =>
                    {
                        lock (_lock)
                        {
                            if (leg.Ua != legUa || leg.State != CallState.Connected) return;
                            Log?.Invoke($"call {leg.Id}: transferred, and they haven't hung up: hanging up");
                            leg.HangingUp = true;
                            legUa.Hangup();
                        }
                        EndTransferred(leg, lt.Target);
                    });
                }
            }
            // They declined it (a phone like this one asks, after its 202: TransferDeclinedFrag).
            else if (code == 603 && reason.Equals("Transfer declined", StringComparison.OrdinalIgnoreCase))
                SetTransfer(c, "failed", $"{them} declined the transfer.{StillThere(t)}", $"{them} declined it");
            else if (code == 603 && reason.Equals("Transfer not answered", StringComparison.OrdinalIgnoreCase))
                SetTransfer(c, "failed", $"{them} didn't answer the transfer in time.{StillThere(t)}", $"{them} didn't answer it");
            else SetTransfer(c, "failed", code == 487 ? $"{them} stopped the transfer before {t.Target} answered.{StillThere(t)}"
                : $"Couldn't transfer: {TransferFailure(code, reason, t.Target)}.{StillThere(t)}",
                code == 487 ? $"{them} stopped it" : TransferFailure(code, reason, t.Target));
        }
        Changed?.Invoke();
    }

    /// <summary>A call that's been transferred ends: "Transferred to Dave", in its end reason and the history.</summary>
    private void EndTransferred(Call c, string target)
    {
        c.TransferNote = $"Transferred to {target}";
        End(c, c.TransferNote);
    }

    /// <summary>Why the call to a transfer's target failed, in words, from its response.</summary>
    private static string TransferFailure(int code, string reason, string who) => (IsFailedMediaTransport(code, reason)
        ? $"{who}'s phone couldn't take the call" : code switch
    {
        404 or 604 => $"{who} wasn't found",
        486 or 600 => $"{who} is busy",
        // 408: nothing replied at all (no such host, or nothing listening there); 480, 487: it rang out.
        408 => $"nothing answered at {who}'s address",
        480 or 487 => $"{who} didn't answer",
        603 => $"{who} declined the call",
        401 or 403 or 407 => $"the call to {who} wasn't allowed",
        488 or 606 => $"{who}'s phone couldn't take the call",
        502 or 503 or 504 => $"{who} couldn't be reached",
        _ => $"the call to {who} failed",
    }) + $" ({code} {reason})".Replace(" )", ")");

    /// <summary>
    /// The far end asks us to call someone in their place (a REFER on our call with them). One
    /// that can't be taken (not a connected call, a browser phone's, one already under way, not a
    /// SIP address) is turned down straight away (603). Otherwise it's answered 202 Accepted at
    /// once, which only says we'll deal with it, and you decide (see <see cref="TransferConfirm"/>):
    /// a proxy won't wait while you do (sipsorcery.com answers a REFER 408 itself after 8 s), and
    /// neither will most transferors. The call header says who wants to transfer you to whom, with
    /// Accept and Decline.
    /// </summary>
    private bool TransferRequested(Call c, SIPUserAgent ua, SIPUserField referTo, string? referredBy)
    {
        bool attended = referTo.URI.Headers.Has(SIPHeaderAncillary.SIP_REFER_REPLACES);
        string to = !string.IsNullOrWhiteSpace(referTo.Name) ? referTo.Name.Trim('"', ' ') : ShortName(referTo.URI.ToParameterlessString());
        TransferInfo t;
        lock (_lock)
        {
            string by = ShortName(c.Remote);
            string? why = c.Ua != ua || c.State != CallState.Connected ? "the call isn't connected"
                : c.WebRtc ? "a browser phone's call can't be moved to another call"
                : TransferBusy(c) ? "a transfer is already under way on it"
                : referTo.URI.Scheme is not (SIPSchemesEnum.sip or SIPSchemesEnum.sips) ? $"{referTo.URI} isn't a SIP address"
                : null;
            if (why != null)
            {
                Log?.Invoke($"call {c.Id}: {by} asked to transfer us to {referTo.URI}: turned down (603), {why}");
                c.Transfer = new TransferInfo { Role = "in", Target = to, By = by, Attended = attended, Status = "failed", Detail = $"{by} tried to transfer you to {to}, but {why}.", Reason = why };
                _ = ClearTransferLater(c, c.Transfer);
                Changed?.Invoke();
                return false;
            }
            t = c.Transfer = new TransferInfo
            {
                Role = "in", Target = to, By = by, Attended = attended, Status = "offered", Dialogue = ua.Dialogue,
                Detail = $"{by} wants to transfer you to {to}{(attended ? " (they've spoken to them)" : "")}. Accept to be put through; Decline to stay with {by}.",
                Decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
            };
            Log?.Invoke($"call {c.Id}: {by} wants to transfer us to {referTo.URI.ToParameterlessString()}{(attended ? " (attended: replacing their call with them)" : "")}{(referredBy != null ? $", referred by {referredBy}" : "")}: accepted (202), asking you");
        }
        Changed?.Invoke();
        // The first NOTIFY once the 202 is out (the user agent sends it when this returns): we're
        // on it. Not if the target's already ringing (NotifyTransferor has sent 180): it'd go after it.
        _ = Task.Delay(200).ContinueWith(_ => { if (!t.Notified) NotifyTransferor(c, t, "100 Trying", false); });
        return true;
    }

    /// <summary>
    /// A transfer to us, accepted (202): your Accept or Decline, which the user agent waits for
    /// before it does anything (OnTransferConfirmAsync). No answer in 20 s declines it. Declined,
    /// the call carries on as it was and the transferor gets a final NOTIFY, 603 Transfer declined.
    /// Accepted, the user agent holds them and calls the target: from your account, with its
    /// password only to that account's own server (so a transfer can't use your account to reach an
    /// outside number), and the stage says who's transferring you to whom while it rings, with Cancel.
    /// </summary>
    private async Task<bool> TransferConfirm(Call c, SIPUserAgent ua, SIPUserField referTo)
    {
        TransferInfo? t;
        lock (_lock) t = c.Transfer is { Role: "in", Status: "offered", Decision: not null } x && c.Ua == ua ? x : null;
        if (t == null) return false;
        var decided = await Task.WhenAny(t.Decision!.Task, Task.Delay(TransferDecideMs)).ConfigureAwait(false);
        bool accept = decided == t.Decision.Task && t.Decision.Task.Result;
        string to = t.Target, by = t.By!;
        lock (_lock)
        {
            if (c.Transfer != t) return false;
            if (!accept || c.Ua != ua || c.State != CallState.Connected)
            {
                bool gone = c.Ua != ua || c.State != CallState.Connected;
                string why = gone ? "the call ended" : decided == t.Decision.Task ? "you declined it" : "you didn't answer it";
                Log?.Invoke($"call {c.Id}: {by}'s transfer to {referTo.URI.ToParameterlessString()}: not going ahead, {why}");
                if (!gone) NotifyTransferor(c, t, decided == t.Decision.Task ? TransferDeclinedFrag : TransferUnansweredFrag, true);
                t.Status = "declined";
                t.Reason = why;
                t.Detail = decided == t.Decision.Task ? $"You declined {by}'s transfer to {to}: still with {by}." : $"{by}'s transfer to {to} was declined: you didn't answer it in time. Still with {by}.";
                _ = ClearTransferLater(c, t);
            }
            else
            {
                t.Status = "calling";
                t.OldSources = new(c.Sources);
                t.Detail = $"{by} is transferring you to {to}…";
                Log?.Invoke($"call {c.Id}: you accepted {by}'s transfer to {referTo.URI.ToParameterlessString()}: calling {to}");
            }
        }
        Changed?.Invoke();
        return accept;
    }

    /// <summary>
    /// The call to a transfer's target, before it goes: from our account (with its password if
    /// the target is on that account's server, see <see cref="TransferRequested"/>), and with
    /// the transferor named in Referred-By (RFC 3892) so the target can show who sent us.
    /// </summary>
    private void TransferCallDescriptor(Call c, SIPCallDescriptor d, SIPRequest refer)
    {
        // The user agent calls the Refer-To address without its parameters, so a transport it
        // named is lost, and a call to the account's server would go over UDP however the account
        // reaches it (a TLS-only server never answers). Routed as when we dial it.
        if (SIPURI.TryParse(d.Uri, out var dst) && dst != null)
        {
            try
            {
                var named = SIPUserField.ParseSIPUserField(refer.Header.ReferTo).URI;
                if (named.Parameters.Has("transport")) dst.Protocol = named.Protocol;
            }
            catch { }
            if (c.Account is { } acct) OnAccountTransport(dst, acct);
            d.Uri = dst.ToString();
        }
        if (c.Account is { } a)
        {
            d.From = new SIPFromHeader(a.DisplayName, SIPURI.ParseSIPURIRelaxed($"sip:{a.Username}@{a.Host}"), null).ToString();
            if (SIPURI.TryParse(d.Uri, out var uri) && uri != null
                && (string.Equals(uri.HostAddress, a.Host, StringComparison.OrdinalIgnoreCase) || string.Equals(uri.HostAddress, a.Domain, StringComparison.OrdinalIgnoreCase)))
            {
                (d.Username, d.AuthUsername, d.Password) = (a.Username, a.AuthUser, a.Password);
            }
        }
        // A direct call: from the address the transferor reached us at (sip:vtO@host:port, say),
        // so the target sees who's calling rather than the user agent's anonymous default.
        else if (c.Transfer?.Dialogue?.LocalUserField is { URI.User.Length: > 0 } me)
        {
            d.From = new SIPFromHeader(me.Name, me.URI.CopyOf(), null).ToString();
        }
        if (!string.IsNullOrWhiteSpace(refer.Header.ReferredBy))
        {
            d.CustomHeaders ??= new List<string>();
            d.CustomHeaders.Add($"{SIPHeaders.SIP_HEADER_REFERREDBY}: {refer.Header.ReferredBy}");
        }
    }

    /// <summary>
    /// The call to a transfer's target is answered (or not). Answered, the user agent hangs up on
    /// the transferor; this call is now with the target: same id and media, new far end. The
    /// call with the transferor goes into the history as transferred. Not answered, the user
    /// agent takes the transferor off hold, and the call carries on with them.
    /// </summary>
    private void TransferOutcome(Call c, SIPUserAgent ua, bool ok)
    {
        TransferInfo t;
        Call? before = null;
        lock (_lock)
        {
            if (c.Ua != ua || c.Transfer is not { Role: "in", Status: "calling" } tt) return;
            t = tt;
            if (ok)
            {
                // Before the user agent's BYE: the transferor hears how it went first.
                NotifyTransferor(c, t, "200 OK", true);
                before = Snapshot(c, $"{t.By} transferred you to {t.Target}", $"Transferred to {t.Target}");
                var dialogue = ua.Dialogue;
                var them = dialogue?.RemoteUserField;
                c.Remote = them == null ? t.Target : !string.IsNullOrWhiteSpace(them.Name) ? $"{them.Name} <{them.URI.ToParameterlessString()}>"
                    : t.Target != ShortName(them.URI.ToParameterlessString()) ? $"{t.Target} <{them.URI.ToParameterlessString()}>" : them.URI.ToParameterlessString();
                c.Outgoing = true;
                c.StartedAt = DateTime.Now;
                c.ConnectedAt = DateTime.Now;
                c.HeldByThem = false;
                t.Status = "done";
                t.Detail = $"{t.By} transferred you to {t.Target}";
                ForgetOldSources(c, t);
                Log?.Invoke($"call {c.Id}: transferred: now with {c.Remote}");
            }
            else
            {
                var r = t.Failure;
                var (code, reason) = r != null && r.StatusCode >= 300 ? (r.StatusCode, r.ReasonPhrase)
                    : t.FailureError?.Contains("resolve", StringComparison.OrdinalIgnoreCase) == true ? (404, "Not Found")
                    : (408, "Request Timeout");
                if (t.TransferorGone)
                {
                    // No one to go back to (the user agent's re-INVITE to them gets a 481).
                    t.Status = "failed";
                    Log?.Invoke($"call {c.Id}: transfer to {t.Target} failed ({code} {reason}), and {t.By} had hung up");
                    var why = $"Couldn't reach {t.Target}: {TransferFailure(code, reason, t.Target)}, and {t.By} had hung up";
                    _ = Task.Run(() => End(c, why));
                    return;
                }
                if (t.Cancelled) (code, reason) = (487, "Request Terminated");
                NotifyTransferor(c, t, $"{code} {reason}", true);
                t.Status = "failed";
                t.Detail = t.Cancelled ? $"You cancelled the transfer to {t.Target}. You're back with {t.By}."
                    : $"{t.By} tried to transfer you to {t.Target}, but {TransferFailure(code, reason, t.Target)}. You're still with {t.By}.";
                t.Reason = t.Cancelled ? "you cancelled it" : TransferFailure(code, reason, t.Target);
                Log?.Invoke($"call {c.Id}: transfer to {t.Target} failed ({code} {reason}{(t.FailureError != null ? $", {t.FailureError}" : "")}); back with {t.By}");
            }
            _ = ClearTransferLater(c, t);
        }
        if (before != null) RecordEnded(before);
        Changed?.Invoke();
        if (ok && c.Rtp is { } rtp && c.Media is { } media) Details?.Invoke(c, DescribeCall(c, rtp, media));
    }

    /// <summary>
    /// An INVITE with Replaces has arrived for this call (their attended transfer, with us as the
    /// target): the user agent answers it, and once it's up, hangs up the call it replaces.
    /// Nothing to decide: the person we're talking to arranged it, and it's the same call to us.
    /// </summary>
    private void ReplacementArriving(Call c, SIPUserAgent ua, SIPRequest invite)
    {
        lock (_lock)
        {
            if (c.Ua != ua || c.State != CallState.Connected) return;
            var from = invite.Header.From;
            var newRemote = from.FromURI.ToParameterlessString();
            if (!string.IsNullOrWhiteSpace(from.FromName)) newRemote = $"{from.FromName} <{newRemote}>";
            string by = ShortName(c.Remote), to = ShortName(newRemote);
            c.Transfer = new TransferInfo
            {
                Role = "replace", Target = to, By = by, Status = "calling", NewRemote = newRemote, NewPhone = invite.Header.UserAgent, OldSources = new(c.Sources),
                Detail = $"{by} is handing you over to {to}…",
            };
            Log?.Invoke($"call {c.Id}: INVITE with Replaces from {newRemote}{(invite.Header.ReferredBy != null ? $" (referred by {invite.Header.ReferredBy})" : "")}: taking over the call with {c.Remote}");
        }
        AttachStreams(c, invite.Header.CallId);
        Changed?.Invoke();
    }

    /// <summary>The call replacing this one is answered: it's now with them, and the old one goes into the history.</summary>
    private void ReplacementDone(Call c, SIPUserAgent ua)
    {
        Call before;
        lock (_lock)
        {
            if (c.Ua != ua || c.Transfer is not { Role: "replace" } t) return;
            before = Snapshot(c, $"{t.By} handed you over to {t.Target}", $"Transferred to {t.Target}");
            c.Remote = t.NewRemote ?? t.Target;
            c.TheirPhone = t.NewPhone;
            c.Outgoing = false;
            c.Incoming = null;
            c.StartedAt = DateTime.Now;
            c.ConnectedAt = DateTime.Now;
            c.HeldByThem = false;
            t.Status = "done";
            t.Detail = $"{t.By} handed you over to {t.Target}";
            ForgetOldSources(c, t);
            Log?.Invoke($"call {c.Id}: replaced: now with {c.Remote}");
            _ = ClearTransferLater(c, t);
        }
        RecordEnded(before);
        Changed?.Invoke();
        if (c.Rtp is { } rtp && c.Media is { } media) Details?.Invoke(c, DescribeCall(c, rtp, media));
    }

    /// <summary>
    /// After a transfer the user agent carries on with the same media session, and each stream's
    /// RTCP keeps its reception report on the first source it heard: the transferor's. Our
    /// reports would then go on describing a stream that's stopped and never list the new far
    /// end's, which reads to them as their media not reaching us ("isn't getting your audio").
    /// Dropping the old source's report makes the next packet, from the new far end, start a
    /// fresh one; done again a second later in case a late packet from the old one brought it back.
    /// </summary>
    private void ForgetOldSources(Call c, TransferInfo t)
    {
        // Video to and from someone new starts mid-stream: keyframes both ways, now.
        c.Media?.FarEndChanged();
        if (t.OldSources is not { Count: > 0 } old || c.Rtp is not { } rtp) return;
        void Forget()
        {
            if (c.Rtp != rtp) return;
            foreach (var (kind, ssrc) in old)
            {
                MediaStream? stream = kind switch
                {
                    SDPMediaTypesEnum.audio => rtp.AudioStream,
                    SDPMediaTypesEnum.video => rtp.VideoStream,
                    SDPMediaTypesEnum.text => rtp.TextStream,
                    _ => null,
                };
                stream?.RtcpSession?.RemoveReceptionReport(ssrc);
            }
        }
        Forget();
        Log?.Invoke($"call {c.Id}: RTCP: dropped the reports on the transferor's media ({string.Join(", ", old.Select(o => $"{o.Key} {o.Value}"))})");
        _ = Task.Delay(1000).ContinueWith(_ => Forget());
    }

    /// <summary>The part of a call before a transfer, as an ended call of its own, for the history.</summary>
    private static Call Snapshot(Call c, string reason, string note) => new()
    {
        Id = c.Id, State = CallState.Ended, Remote = c.Remote, Outgoing = c.Outgoing, Account = c.Account, WebRtc = c.WebRtc,
        StartedAt = c.StartedAt, ConnectedAt = c.ConnectedAt, EndedAt = DateTime.Now, EndReason = reason, TransferNote = note,
    };

    private void RecordEnded(Call c)
    {
        try { Ended?.Invoke(c); } catch (Exception ex) { Log?.Invoke($"recording call {c.Id} in history failed: {ex.Message}"); }
    }

    /// <summary>A transfer done to us, or a failed one, stays on the call's note for a few seconds.</summary>
    /// <summary>The call to a transfer's target has answered something: kept for Cancel, and cancelled now if you already have.</summary>
    private void TargetCallStarted(Call c, TransferInfo t, ISIPClientUserAgent uac)
    {
        bool cancelNow;
        lock (_lock)
        {
            if (t.TargetCall == uac) return;
            t.TargetCall = uac;
            cancelNow = t.Cancelled;
        }
        if (cancelNow) try { uac.Cancel(); } catch (Exception ex) { Log?.Invoke($"call {c.Id}: cancelling the call to the transfer's target: {ex.Message}"); }
    }

    /// <summary>
    /// The note on a transfer that's over goes after a few seconds, but not one that failed (one
    /// you cancelled isn't a failure): that stays until it's closed (or, ours, until Resume).
    /// </summary>
    private async Task ClearTransferLater(Call c, TransferInfo t)
    {
        await Task.Delay(TransferNoteMs);
        lock (_lock)
        {
            if (c.Transfer != t || t.Status is "asking" or "calling") return;
            if (t.Status == "failed" && t.Reason != "you cancelled it") return;
            c.Transfer = null;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Tells the transferor how their transfer's going: a NOTIFY (Event: refer) in our call with
    /// them, with the call to the target's status line as a sipfrag. The user agent sends none.
    /// </summary>
    /// <summary>
    /// A BYE from the person transferring us, while we call the target. The user agent answers it
    /// but, busy with the new call, doesn't end anything, and that's right: a transferor may
    /// hang up as soon as we've accepted (RFC 5589). So the call to the target goes on; if it
    /// fails there's no one to go back to, and the call ends (see <see cref="TransferOutcome"/>).
    /// </summary>
    private void TransferorHungUp(SIPRequest bye)
    {
        lock (_lock)
        {
            var c = _calls.FirstOrDefault(x => x.Transfer is { Role: "in", Status: "calling", TransferorGone: false } t && t.Dialogue?.CallId == bye.Header.CallId);
            if (c?.Transfer is not { } t) return;
            t.TransferorGone = true;
            t.Detail = $"{t.By} hung up. Still calling {t.Target}…";
            Log?.Invoke($"call {c.Id}: {t.By} hung up during the transfer; still calling {t.Target}");
        }
        Changed?.Invoke();
    }

    private void NotifyTransferor(Call c, TransferInfo t, string status, bool final)
    {
        if (t.Dialogue is not { } dialogue || t.TransferorGone) return;
        t.Notified = true;
        try
        {
            var notify = dialogue.GetInDialogRequest(SIPMethodsEnum.NOTIFY);
            notify.Header.Event = "refer";
            notify.Header.SubscriptionState = final ? "terminated;reason=noresource" : "active;expires=60";
            notify.Header.ContentType = SIPMIMETypes.REFER_CONTENT_TYPE + ";version=2.0";
            notify.Body = $"SIP/2.0 {status}\r\n";
            notify.Header.ContentLength = notify.Body.Length;
            new SIPNonInviteTransaction(_transport, notify, null).SendRequest();
            Log?.Invoke($"call {c.Id}: NOTIFY to {t.By}: {status}");
        }
        catch (Exception ex)
        {
            Log?.Invoke($"call {c.Id}: NOTIFY to {t.By} failed: {ex.Message}");
        }
    }

    /// <summary>Who a call's with, short: the display name, else the address's user part ("dave"), else its host.</summary>
    public static string ShortName(string? remote)
    {
        if (string.IsNullOrWhiteSpace(remote)) return "them";
        var m = System.Text.RegularExpressions.Regex.Match(remote, @"^\s*""?(?<name>[^""<]*?)""?\s*<(?<uri>[^>]*)>");
        if (m.Success && m.Groups["name"].Value.Trim().Length > 0) return m.Groups["name"].Value.Trim();
        var uri = System.Text.RegularExpressions.Regex.Replace(m.Success ? m.Groups["uri"].Value : remote.Trim(), "^(sips?|tel):", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var user = uri.Split('@', ';', '>')[0];
        if (user.Length == 0) return "them";
        return user.All(ch => char.IsDigit(ch) || ch is '+' or '*' or '#' or '.' or ':') ? user : char.ToUpperInvariant(user[0]) + user[1..];
    }

    /// <summary>The far end turned down our request to add video (m=video 0, an error, or no answer).</summary>
    public event Action<Call>? VideoRefused;

    /// <summary>
    /// Adds video to an audio call: our video codecs go on the session and a re-INVITE offers
    /// them. If they accept, the call's media is made again with video (see <see cref="OnRemoteDescriptionChanged"/>);
    /// if they refuse, or don't answer within 8 s, <see cref="VideoRefused"/> is raised.
    /// </summary>
    public void AddVideo(string id)
    {
        var c = Find(id);
        if (c == null) return;
        lock (_lock)
        {
            // A test call's video line is the probe's.
            if (c.State != CallState.Connected || c.Ua == null || c.Rtp == null || !_settings.OfferVideo || c.Test) { VideoRefused?.Invoke(c); return; }
            if (MediaRelay.HasNegotiatedVideo(c.Rtp)) return;
            _media.AddVideoTrack(c.Rtp);
            c.AddVideoTimer?.Dispose();
            c.AddVideoTimer = new System.Threading.Timer(_ => AddVideoDone(c, false), null, 8000, Timeout.Infinite);
            Log?.Invoke("adding video: re-INVITE with m=video");
            c.Ua.AddVideo();
        }
    }

    /// <summary>
    /// The SIP side's media session for a call: WebRTC for a browser phone, with real-time
    /// text on a data channel, or plain RTP with an m=text stream. <paramref name="theirOffer"/>
    /// is the SDP of a call we're answering, or null if we make the offer.
    /// </summary>
    private RTPSession NewSession(Call c, bool video, string? theirOffer = null)
    {
        // SRTP whenever we can: a phone that requires it offers RTP/SAVP, which plain RTP can't
        // answer, so take it even with --no-srtp.
        bool srtp = _settings.OfferSrtp || (theirOffer != null && OffersSavp(theirOffer));
        // A WebRTC call's STUN and TURN servers: plain RTP has no ICE, so no use for them.
        var ice = c.WebRtc ? Network?.ForCall(c.TestRelayOnly) : null;
        c.IceServers = ice != null;
        if (ice != null) Log?.Invoke($"call {c.Id}: ICE: {ice.Describe}");
        // A connection test's video line carries the probe, not the camera.
        var rtp = _media.CreateSession(video && !c.Test, c.WebRtc, srtp, requireSrtp: theirOffer == null && c.RequireSrtp, ice?.Configuration);
        if (c.Test) PathProbe.AddTrack(rtp);
        // Who's sending, per kind: a transfer needs the old far end's sources (ForgetOldSources).
        rtp.OnRtpPacketReceived += (from, kind, pkt) =>
        {
            if (c.Rtp != rtp) return;
            // Their next test starting (they pressed Test again): this end's side of it starts too.
            if (kind == SDPMediaTypesEnum.video && pkt.Header.PayloadType == PathProbe.PayloadType && c.Test && !c.Testing)
                TheirTestStarting(c, rtp, pkt.Payload);
            c.Sources[kind] = pkt.Header.SyncSource;
            c.LastFrom[kind] = from;
            // The debug log's RTP line: when each kind first arrives on this session, and from where.
            if (c.RxPackets.TryAdd(kind, 1))
            {
                Log?.Invoke($"call {c.Id}: RTP: first {kind} from them, from {Ep(from)} (SSRC {pkt.Header.SyncSource}, pt {pkt.Header.PayloadType})");
                c.Streams.AddEvent("rtp", $"first {kind} ↓", "ok");
                c.Streams.Set($"rtpFirst{char.ToUpperInvariant(kind.ToString()[0])}{kind.ToString()[1..]}", StreamLog.PageTime(DateTime.Now));
                StreamsChangedSoon(c);
            }
            else c.RxPackets.AddOrUpdate(kind, 1, (_, n) => n + 1);
            c.LastRx[kind] = DateTime.Now;
            if (kind == SDPMediaTypesEnum.audio) c.TimedOut = null;
        };
        // For the Streams tab: what no SDP says.
        rtp.OnTimeout += kind =>
        {
            // (Text that's gone quiet isn't news: it's quiet most of the time.)
            if (c.Rtp != rtp || kind == SDPMediaTypesEnum.text) return;
            var secs = (StreamFor(rtp, kind)?.RtcpSession?.NoActivityTimeoutMilliseconds ?? 0) / 1000;
            c.Streams.AddNote($"RTP timeout: no {kind} from them in {secs} s", "warn");
            c.Streams.AddEvent("rtp", $"timeout: no {kind} in {secs} s", "bad");
            c.Streams.Set($"rtpTimeout{char.ToUpperInvariant(kind.ToString()[0])}{kind.ToString()[1..]}", secs);
            Log?.Invoke($"call {c.Id}: no {kind} RTP or RTCP from them for {secs} s (RTP timeout)");
            if (kind == SDPMediaTypesEnum.audio) c.TimedOut = $"No audio from them for {secs} s";
            StreamsChangedSoon(c);
        };
        // Their RTP came from somewhere other than their SDP's address, and the session now sends there.
        rtp.OnRtpEndPointSwitched += (index, kind, from, to) =>
        {
            if (c.Rtp != rtp) return;
            var name = $"{char.ToUpperInvariant(kind.ToString()[0])}{kind.ToString()[1..]}";
            Log?.Invoke($"call {c.Id}: RTP: their {kind} comes from {Ep(to)}, not {Ep(from)} as their SDP says: sending there now");
            c.Streams.AddEvent("rtp", $"{kind} moved to {Ep(to)}");
            c.Streams.Set($"rtpMoved{name}", new { from = Ep(from), to = Ep(to), at = StreamLog.PageTime(DateTime.Now) });
            StreamsChangedSoon(c);
        };
        rtp.OnRtcpBye += reason =>
        {
            if (c.Rtp != rtp) return;
            c.Streams.AddNote(string.IsNullOrWhiteSpace(reason) ? "RTCP BYE from them" : $"RTCP BYE from them: {reason}");
            c.Streams.AddEvent("rtcp", "BYE from them", "warn");
            c.Streams.Set("rtcpBye", string.IsNullOrWhiteSpace(reason) ? "" : reason);
            StreamsChangedSoon(c);
        };
        if (rtp is TextPeerConnection pc)
        {
            c.Rtt?.Dispose();
            c.Rtt = null;
            AttachDataChannelText(c, pc, theirOffer);
            LogIceAndDtls(c, pc);
            pc.onconnectionstatechange += state =>
            {
                // The media connection failed: no answers to ICE's checks for a while. A connected
                // call restarts ICE, as the far end's network may have changed (this end's own change
                // restarts it straight away), and ends only if that doesn't get media going again.
                if (state == RTCPeerConnectionState.failed && c.Rtp == pc)
                {
                    bool restart;
                    lock (_lock) restart = !c.IceRestarting && c.State == CallState.Connected && c.Ua != null;
                    if (restart) _ = RestartIceAsync(c, pc, "the media connection failed");
                    else { c.TimedOut = "Media connection failed"; c.Ua?.Hangup(); End(c, "Media connection failed"); }
                }
                // The far end closed its media without a BYE: a browser phone's page reloaded or
                // closed, say (DTLS close_notify, with no BYE sent). The call would otherwise stay
                // up with no media. But the media closes on every hang up too, ours and theirs (the
                // user agent closes it before it reports a BYE), so give those a moment to end the
                // call first.
                if (state == RTCPeerConnectionState.closed && c.Rtp == pc && c.State == CallState.Connected)
                {
                    var ua = c.Ua;
                    _ = Task.Delay(1000).ContinueWith(_ =>
                    {
                        if (c.Rtp != pc || c.Ua != ua || c.State != CallState.Connected) return;
                        Log?.Invoke("WebRTC media closed without a BYE: hanging up");
                        c.HangingUp = true;
                        ua?.Hangup();
                        End(c, "Media connection closed");
                    });
                }
            };
        }
        else AttachText(c, rtp);
        return rtp;
    }

    // The debug log's ICE and DTLS lines for a WebRTC call's SIP leg: candidates gathered, the
    // checks and the pair they settled on, and the DTLS handshake that follows (which sets the
    // SRTP keys). The page tags them by their first word after "call N: ".
    private void LogIceAndDtls(Call c, RTCPeerConnection pc)
    {
        var ice = pc.GetRtpChannel();
        bool iceUp = false;
        var log = c.Streams;
        long Now() => StreamLog.PageTime(DateTime.Now);
        string Addr(RTCIceCandidate? x) => x == null ? "?" : $"{(x.address.Contains(':') ? $"[{x.address}]" : x.address)}:{x.port}";
        string Cand(RTCIceCandidate? x) => x == null ? "?" : $"{x.type} {x.protocol.ToString().ToUpperInvariant()} {Addr(x)}{Via(x)}";
        // A relay candidate is the relay's UDP address whichever way we reach the relay: say which.
        static string Via(RTCIceCandidate x) => x.type != RTCIceCandidateType.relay || x.IceServer is not { } s ? ""
            : s.Uri.Scheme == STUNSchemesEnum.turns ? " (TURN over TLS)"
            : $" (TURN over {(s.Protocol == System.Net.Sockets.ProtocolType.Tcp ? "TCP" : "UDP")})";
        // The checklist, copied: each candidate pair, its state, and the checks each way on it.
        // Copied again as checks go and come; once the channel's closed the copy is empty, so the
        // last one stands. icePeers is the same by their address (what saved diagnostics had before).
        // sent is our checks alone, not the relay permission requests before them, so a pair the
        // library gave up on without checking it reads as not checked (permit says why, on a relay
        // pair: refused, with the relay's reason, or unanswered).
        void Pairs()
        {
            var pairs = ice.GetChecklistSnapshot();
            if (pairs.Count == 0) return;
            log.Set("icePairs", pairs.Select(p => new
            {
                ours = Cand(p.LocalCandidate),
                theirs = Cand(p.RemoteCandidate),
                state = p.State.ToString(),
                selected = p.Selected,
                nominated = p.Nominated || p.RemoteNominated,
                sent = p.BindingChecksSent,
                permit = p.LocalCandidate?.type != RTCIceCandidateType.relay || p.PermissionRequestsSent == 0 ? null
                    : p.PermissionGranted ? "granted" : p.PermissionError ?? "unanswered",
                answers = p.ResponsesReceived,
                received = p.RequestsReceived,
                rtt = p.RoundTripTime is { } t ? Math.Round(t.TotalMilliseconds, 1) : (double?)null,
            }).ToList());
            log.Set("icePeers", pairs.GroupBy(p => Addr(p.RemoteCandidate)).OrderBy(g => g.Key)
                .Select(g => new { ep = g.Key, sent = g.Sum(p => p.BindingChecksSent), answers = g.Sum(p => p.ResponsesReceived), theirs = g.Sum(p => p.RequestsReceived) }).ToList());
            if (pairs.FirstOrDefault(p => p.Selected)?.RoundTripTime is { } rtt) log.Set("iceRtt", Math.Round(rtt.TotalMilliseconds, 1));
        }
        void Stun()
        {
            if (c.Rtp != pc) return;
            Pairs();
            // While it's still checking: the counts are the story. Once it's up they ride on the next update.
            if (log.Get("iceState") is "checking" or "new" or null) StreamsChangedSoon(c);
        }
        ice.OnStunMessageSent += (m, ep, relayed) => { if (m.Header.MessageType == STUNMessageTypesEnum.BindingRequest) Stun(); };
        ice.OnStunMessageReceived += (m, ep, relayed) =>
        {
            if (m.Header.MessageType is STUNMessageTypesEnum.BindingSuccessResponse or STUNMessageTypesEnum.BindingRequest) Stun();
        };
        string Kinds() => ice.Candidates.Count == 0 ? "none" : string.Join(", ", ice.Candidates.GroupBy(x => x.type).Select(g => $"{g.Count()} {g.Key}{Via(g.First())}"));
        pc.onicegatheringstatechange += s =>
        {
            if (c.Rtp != pc) return;
            if (s != RTCIceGatheringState.complete) return;
            Log?.Invoke($"call {c.Id}: ICE: gathered our candidates: {Kinds()}");
            log.Set("iceLocal", Kinds());
            log.AddEvent("ice", $"gathered {Kinds()}");
            StreamsChangedSoon(c);
        };
        pc.onicecandidateerror += (x, err) => { if (c.Rtp == pc) Log?.Invoke($"call {c.Id}: ICE: candidate {Cand(x)}: {err}"); };
        pc.oniceconnectionstatechange += s =>
        {
            if (c.Rtp != pc) return;
            if (s == RTCIceConnectionState.connected) IceRestartDone(c, pc);
            var line = s switch
            {
                RTCIceConnectionState.checking => $"checking, with {Kinds()} of ours; we're {(ice.IsController ? "controlling" : "controlled")}",
                RTCIceConnectionState.connected => $"connected: {Cand(ice.NominatedEntry?.LocalCandidate)} ⇄ {Cand(ice.NominatedEntry?.RemoteCandidate)}",
                RTCIceConnectionState.failed => "failed: no candidate pair got an answer to its checks",
                RTCIceConnectionState.disconnected => "disconnected: checks to them stopped getting answers",
                _ => s.ToString(),
            };
            Log?.Invoke($"call {c.Id}: ICE: {line}");
            log.Set("iceState", s.ToString());
            log.Set("iceLocal", Kinds());
            log.Set("iceControlling", ice.IsController);
            if (s == RTCIceConnectionState.checking) { log.Set("iceStartedAt", Now()); log.AddEvent("ice", "checking"); }
            else if (s == RTCIceConnectionState.connected)
            {
                log.Set("icePair", $"{Cand(ice.NominatedEntry?.LocalCandidate)} ⇄ {Cand(ice.NominatedEntry?.RemoteCandidate)}");
                log.Set("iceDoneAt", Now());
                log.AddEvent("ice", $"connected · {ice.NominatedEntry?.LocalCandidate?.type} ⇄ {ice.NominatedEntry?.RemoteCandidate?.type}", "ok");
            }
            else if (s == RTCIceConnectionState.failed && iceUp) { log.Set("iceLostAt", Now()); log.AddEvent("ice", "lost: no answers to our checks", "bad"); }
            else if (s == RTCIceConnectionState.failed) { log.Set("iceDoneAt", Now()); log.AddEvent("ice", "failed: no pair answered", "bad"); }
            else if (s == RTCIceConnectionState.disconnected) log.AddEvent("ice", "disconnected", "warn");
            Pairs();
            if (s == RTCIceConnectionState.connected) iceUp = true;
            StreamsChangedSoon(c);
        };
        // DTLS, as the peer connection reports it: the handshake starting (once ICE is up), done
        // (with the SRTP profile it agreed), or failed (and why: their certificate not the one their
        // SDP's fingerprint names, an alert, or a timeout).
        pc.ondtlsstatechange += info =>
        {
            if (c.Rtp != pc) return;
            var role = info.IsClient ? "client" : "server";
            switch (info.State)
            {
                case RTCDtlsTransportState.connecting:
                    Log?.Invoke($"call {c.Id}: DTLS: handshake starting, we're the {(info.IsClient ? "client (a=setup:active)" : "server (a=setup:passive)")}");
                    log.Set("dtlsState", "starting");
                    log.Set("dtlsRole", role);
                    log.Set("dtlsStartedAt", Now());
                    log.AddEvent("dtls", $"handshake · we're {role}");
                    break;
                case RTCDtlsTransportState.connected:
                    Log?.Invoke($"call {c.Id}: DTLS: handshake done, their certificate matches their SDP's fingerprint: SRTP keys set ({info.SrtpProtectionProfile ?? "profile unknown"})");
                    log.Set("dtlsState", "connected");
                    log.Set("dtlsRole", role);
                    log.Set("dtlsDoneAt", Now());
                    log.Set("dtlsProfile", info.SrtpProtectionProfile);
                    log.AddEvent("dtls", "connected · fingerprint matches", "ok");
                    log.AddEvent("srtp", $"keys from DTLS{(info.SrtpProtectionProfile != null ? $" · {info.SrtpProtectionProfile}" : "")}", "ok");
                    break;
                case RTCDtlsTransportState.failed:
                    Log?.Invoke($"call {c.Id}: DTLS: the handshake failed: {info.Reason}{(info.LastAlert != null ? $" (alert: {info.LastAlert})" : "")}");
                    log.Set("dtlsState", "failed");
                    log.Set("dtlsRole", role);
                    log.Set("dtlsDoneAt", Now());
                    log.Set("dtlsError", info.Reason);
                    log.Set("dtlsAlert", info.LastAlert);
                    log.Set("dtlsExpected", info.ExpectedFingerprint);
                    log.Set("dtlsRemote", info.RemoteFingerprint);
                    log.AddEvent("dtls", $"failed{(info.Reason != null ? $": {info.Reason}" : "")}", "bad");
                    break;
                case RTCDtlsTransportState.closed:
                    // Closed after it was up: by a hang up, or their close_notify. An alert says otherwise.
                    if (info.LastAlert != null) log.Set("dtlsAlert", info.LastAlert);
                    log.AddEvent("dtls", $"closed{(info.LastAlert != null ? $" · {info.LastAlert}" : "")}", info.LastAlert != null ? "warn" : "info");
                    break;
                default:
                    return;
            }
            StreamsChangedSoon(c);
        };
        pc.onconnectionstatechange += s =>
        {
            if (c.Rtp != pc) return;
            if (s is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed) Log?.Invoke($"call {c.Id}: media connection {s}");
        };
    }

    private static bool OffersSavp(string sdp)
    {
        try { return SDP.ParseSDPDescription(sdp).Media.Any(m => m.Port != 0 && m.Transport == "RTP/SAVP"); }
        catch { return false; }
    }

    private static bool IsWebSocketUri(string uri) =>
        SIPURI.TryParse(uri, out var u) && u!.Protocol is SIPProtocolsEnum.ws or SIPProtocolsEnum.wss;

    /// <summary>
    /// Gives a new SIP session a text track (RED with T.140 inside, and plain T.140) and an
    /// <see cref="RttEndPoint"/> to send and receive on it, wired the way VoIPMediaSession does.
    /// It's offered on every call (unless --no-text), and only started once it's agreed.
    /// </summary>
    private void AttachText(Call c, RTPSession rtp)
    {
        c.Rtt?.Dispose();
        c.Rtt = null;
        c.TextState = _settings.OfferText ? "off" : "disabled";
        if (!_settings.OfferText) return;
        var rtt = new RttEndPoint();
        var red = rtt.GetTextSourceFormat();
        var formats = new List<TextFormat> { red };
        if (T140RedPayload.TryParseFmtp(red.Parameters, out int t140, out _) && t140 != red.FormatID)
            formats.Add(new TextFormat(TextCodecsEnum.T140, t140));
        rtp.addTrack(new MediaStreamTrack(formats));
        rtt.OnTextSourceEncodedSample += rtp.SendText;
        rtp.OnTextFormatsNegotiated += agreed =>
        {
            var send = agreed.First();
            rtt.SetTextSourceFormat(send);
            // They can send any agreed format; with RED the sink knows both payload types.
            rtt.SetTextSinkFormat(agreed.Where(f => f.Codec == TextCodecsEnum.RED).DefaultIfEmpty(send).First());
        };
        rtp.OnRtpPacketReceived += (from, kind, pkt) =>
        {
            if (kind != SDPMediaTypesEnum.text) return;
            var h = pkt.Header;
            rtt.GotTextRtp(from, h.SyncSource, h.SequenceNumber, h.Timestamp, h.PayloadType, h.MarkerBit, pkt.GetPayloadBytes());
        };
        rtt.OnTextReceived += e => TextReceived?.Invoke(c, e.Text);
        c.Rtt = rtt;
    }

    /// <summary>
    /// Real-time text on a WebRTC call: a T.140 data channel (RFC 8865), in our offer on the
    /// stream we pick, or in our answer on the stream their offer has. An offer without one
    /// (a browser phone that doesn't do it) means no text, unless they open one in band.
    /// </summary>
    private void AttachDataChannelText(Call c, TextPeerConnection pc, string? theirOffer)
    {
        c.TextState = _settings.OfferText ? "off" : "disabled";
        if (!_settings.OfferText) return;
        pc.TextReceived += text => { if (c.Rtp == pc) TextReceived?.Invoke(c, text); };
        pc.TextOpened += () =>
        {
            if (Interlocked.Exchange(ref c.AddTextTimer, null) is { } t) t.Dispose();
            if (c.Rtp != pc || c.TextState == "on") return;
            // A negotiated channel opens here once SCTP is up, whether or not they have one on
            // that stream: it only counts if their SDP agreed to it. One they opened in band does.
            if (pc.T140?.negotiated == true && TextPeerConnection.FindT140(pc.RemoteDescription) == null) return;
            c.TextState = "on";
            Log?.Invoke($"real-time text on (RFC 8865, T.140 data channel on stream {pc.T140?.id})");
            Changed?.Invoke();
        };
        ushort? stream = string.IsNullOrWhiteSpace(theirOffer) ? TextPeerConnection.OfferStreamId : TextPeerConnection.FindT140(theirOffer);
        if (stream is ushort id) { pc.AddT140(id); c.TextState = "adding"; }
        else c.TextState = "refused";
    }

    /// <summary>
    /// A connected WebRTC call's text: on if the channel's open already; refused if their SDP has
    /// no T.140 channel; otherwise it's opening, and refused if it isn't open within 10 s.
    /// </summary>
    private void StartDataChannelText(Call c, TextPeerConnection pc)
    {
        if (c.TextState != "adding" || pc.TextOpen) return;
        if (TextPeerConnection.FindT140(pc.RemoteDescription) == null)
        {
            c.TextState = "refused";
            Log?.Invoke("they didn't take text (no T.140 data channel in their SDP)");
            Changed?.Invoke();
            return;
        }
        Log?.Invoke("real-time text agreed: opening the T.140 data channel");
        c.AddTextTimer?.Dispose();
        c.AddTextTimer = new System.Threading.Timer(_ =>
        {
            if (Interlocked.Exchange(ref c.AddTextTimer, null) is not { } t) return;
            t.Dispose();
            if (c.Rtp != pc || c.TextState != "adding") return;
            c.TextState = "refused";
            Log?.Invoke("the T.140 data channel didn't open: no text on this call");
            Changed?.Invoke();
        }, null, 10000, Timeout.Infinite);
    }

    /// <summary>Text is agreed on the session: their SDP has a text line with a port, and it isn't inactive.</summary>
    private static bool HasNegotiatedText(RTPSession rtp) =>
        rtp.RemoteDescription?.Media.Any(m => m.Media == SDPMediaTypesEnum.text && m.Port != 0) == true &&
        rtp.TextStream?.RemoteTrack != null && rtp.TextStream.RemoteTrack.StreamStatus != MediaStreamStatusEnum.Inactive;

    /// <summary>Starts sending and receiving text if it's agreed and not already on.</summary>
    private async Task StartTextIfAgreed(Call c, RTPSession rtp)
    {
        if (rtp is TextPeerConnection pc) { StartDataChannelText(c, pc); return; }
        if (c.Rtt == null || c.TextState == "on" || !HasNegotiatedText(rtp)) return;
        await c.Rtt.Start();
        if (Interlocked.Exchange(ref c.AddTextTimer, null) is { } t) t.Dispose();
        c.TextState = "on";
        Log?.Invoke("real-time text on (RFC 4103)");
        Changed?.Invoke();
    }

    /// <summary>Sends what was typed (letters, backspaces, line separators) as real-time text.</summary>
    public void SendText(string id, string text)
    {
        var c = Find(id);
        if (c == null || c.TextState != "on") return;
        if (c.Rtp is TextPeerConnection pc) pc.SendText(text);
        else if (c.Rtt?.CanSendText == true) c.Rtt.SendText(text);
    }

    // ---- DTMF: the keypad ----
    // Sent as RFC 4733 telephone-events in the call's audio when the far end's SDP has
    // telephone-event (we always offer it: SIPSorcery adds it to every audio track), otherwise
    // as SIP INFO (application/dtmf-relay), which many PBXs and IVRs also take. Received either
    // way, and reported through DtmfReceived for the call's log.

    /// <summary>A keypad digit they sent on a call, and how: "RFC 4733" or "SIP INFO".</summary>
    public event Action<Call, string, string>? DtmfReceived;

    /// <summary>The DTMF event codes, in order (RFC 4733 section 3.2): 0–9, then *, #, A–D.</summary>
    private const string DtmfDigits = "0123456789*#ABCD";

    /// <summary>The far end's telephone-event format (e.g. 101 telephone-event/8000), or null if their SDP has none.</summary>
    private static SDPAudioVideoMediaFormat? NegotiatedDtmf(RTPSession rtp)
    {
        var audio = rtp.RemoteDescription?.Media.FirstOrDefault(m => m.Media == SDPMediaTypesEnum.audio && m.Port != 0);
        // As nullable: FirstOrDefault on the struct itself gives a default format, not "none".
        return audio?.MediaFormats.Values
            .Where(f => string.Equals(f.Name(), SDP.TELEPHONE_EVENT_ATTRIBUTE, StringComparison.OrdinalIgnoreCase))
            .Select(f => (SDPAudioVideoMediaFormat?)f).FirstOrDefault();
    }

    /// <summary>
    /// Sends a keypad digit (0–9, *, #) on a connected call that isn't on hold either way:
    /// RFC 4733 if they agreed telephone-event, otherwise SIP INFO. Presses queue, one tone at a time.
    /// </summary>
    public async Task SendDtmf(string id, string digit)
    {
        var c = Find(id);
        int code = digit?.Length == 1 ? DtmfDigits.IndexOf(char.ToUpperInvariant(digit[0])) : -1;
        if (c == null || code < 0) return;
        if (c.State != CallState.Connected || c.Held || c.HeldByThem)
        {
            Log?.Invoke($"call {c.Id}: DTMF '{digit}' not sent: the call is {(c.State != CallState.Connected ? "not connected" : "on hold")}");
            return;
        }
        var (rtp, media, ua) = (c.Rtp, c.Media, c.Ua);
        if (rtp != null && NegotiatedDtmf(rtp) is { } ev)
        {
            bool sent = media != null && await media.SendDtmfAsync((byte)code, ev.ID, ev.ClockRate());
            Log?.Invoke(sent ? $"call {c.Id}: DTMF '{digit}' sent (RFC 4733, telephone-event/{ev.ClockRate()} pt {ev.ID})"
                : $"call {c.Id}: DTMF '{digit}' not sent: no audio going to them yet");
            if (sent) ToneLogged(c, true, char.ToUpperInvariant(digit![0]).ToString(), "RFC 4733");
            return;
        }
        if (ua?.Dialogue is not { } dialogue)
        {
            Log?.Invoke($"call {c.Id}: DTMF '{digit}' not sent: no SIP dialog");
            return;
        }
        var info = dialogue.GetInDialogRequest(SIPMethodsEnum.INFO);
        info.Body = $"Signal={digit}\r\nDuration=160\r\n";
        info.Header.ContentType = "application/dtmf-relay";
        info.Header.ContentLength = info.Body.Length;
        var tx = new SIPNonInviteTransaction(_transport, info, null);
        tx.NonInviteTransactionFinalResponseReceived += (_, _, _, resp) =>
        {
            Log?.Invoke($"call {c.Id}: DTMF '{digit}' by SIP INFO: {resp.ShortDescription}");
            return Task.FromResult(System.Net.Sockets.SocketError.Success);
        };
        Log?.Invoke($"call {c.Id}: DTMF '{digit}': their SDP has no telephone-event, sending SIP INFO");
        tx.SendRequest();
        ToneLogged(c, true, char.ToUpperInvariant(digit![0]).ToString(), "SIP INFO");
    }

    /// <summary>A tone sent or received, in the call's StreamLog: the Streams tab's timeline shows it, and it's saved with the call.</summary>
    private void ToneLogged(Call c, bool sent, string digit, string via)
    {
        c.Streams.AddTone(sent, digit, via, c.Held || c.HeldByThem);
        StreamsChangedSoon(c);
    }

    /// <summary>
    /// A SIP INFO in one of our calls. SIPSorcery's user agent leaves INFO alone (it doesn't own
    /// the transport), so it's answered here: 200 for DTMF (application/dtmf-relay "Signal=5", or
    /// application/dtmf "5"), 415 for anything else, 481 if it isn't in a call of ours.
    /// </summary>
    private async Task OnInfo(SIPRequest req)
    {
        var c = Calls.FirstOrDefault(x => x.Live && x.Ua?.Dialogue?.CallId == req.Header.CallId);
        if (OtherHeader(req.Header, "Info-Package") is { Length: > 0 } package) { await OnInfoPackage(req, c, package); return; }
        string? digit = null;
        var type = req.Header.ContentType ?? "";
        if (type.StartsWith("application/dtmf-relay", StringComparison.OrdinalIgnoreCase))
        {
            var line = (req.Body ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Signal", StringComparison.OrdinalIgnoreCase));
            digit = line?.Split('=', 2).ElementAtOrDefault(1)?.Trim();
        }
        else if (type.StartsWith("application/dtmf", StringComparison.OrdinalIgnoreCase)) digit = req.Body?.Trim();
        bool ok = digit?.Length == 1 && DtmfDigits.Contains(char.ToUpperInvariant(digit[0]));
        var status = c == null ? SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist
            : ok ? SIPResponseStatusCodesEnum.Ok : SIPResponseStatusCodesEnum.UnsupportedMediaType;
        await _transport.SendResponseAsync(SIPResponse.GetResponse(req, status, null));
        if (c != null && ok) OnDtmfIn(c, char.ToUpperInvariant(digit![0]).ToString(), "SIP INFO");
    }

    private void OnDtmfIn(Call c, string digit, string via)
    {
        Log?.Invoke($"call {c.Id}: DTMF '{digit}' received ({via})");
        ToneLogged(c, false, digit, via);
        c.PluginLink?.Dtmf(digit);
        DtmfReceived?.Invoke(c, digit, via);
    }

    /// <summary>
    /// Adds text to a call that doesn't have it: a re-INVITE with m=text. If they accept, text
    /// starts (see <see cref="OnRemoteDescriptionChanged"/>); if not within 8 s, it's refused.
    /// </summary>
    public void AddText(string id)
    {
        var c = Find(id);
        if (c == null) return;
        lock (_lock)
        {
            if (c.State != CallState.Connected || c.Ua == null || c.Rtp == null || c.Rtt == null || c.TextState is "on" or "adding") return;
            c.TextState = "adding";
            c.AddTextTimer?.Dispose();
            c.AddTextTimer = new System.Threading.Timer(_ =>
            {
                if (Interlocked.Exchange(ref c.AddTextTimer, null) is not { } t) return;
                t.Dispose();
                if (c.TextState != "adding") return;
                c.TextState = "refused";
                Log?.Invoke("they didn't take text");
                Changed?.Invoke();
            }, null, 8000, Timeout.Infinite);
            Log?.Invoke("adding text: re-INVITE with m=text");
            c.Ua.AddText();
        }
        Changed?.Invoke();
    }

    private void AddVideoDone(Call c, bool ok)
    {
        if (Interlocked.Exchange(ref c.AddVideoTimer, null) is not { } timer) return;
        timer.Dispose();
        if (!ok)
        {
            Log?.Invoke("they didn't take video; the call carries on as audio");
            VideoRefused?.Invoke(c);
        }
    }

    /// <summary>
    /// Any new SDP from the far end: an answer to our re-INVITE, or their re-INVITE. If it adds
    /// video to a call that didn't have it, the call's media is made again with video (on the
    /// desktop, so the page gets a video line).
    /// </summary>
    private void OnRemoteDescriptionChanged(Call c, RTPSession rtp)
    {
        bool video = MediaRelay.HasNegotiatedVideo(rtp);
        // Our hold or resume is answered: the next one (if asked for) goes shortly, once this
        // re-INVITE is ACKed, not while it's still open.
        if (c.Rtp == rtp) try { c.HoldTimer?.Change(HoldSettleMs, Timeout.Infinite); } catch (ObjectDisposedException) { }
        if (c.AddVideoTimer != null) AddVideoDone(c, video);
        // Text added by either side: start it once the user agent has finished with the SDP.
        if (c.Rtp == rtp && c.TextState != "on" && HasNegotiatedText(rtp))
            _ = Task.Run(async () => { await Task.Delay(200); if (c.Rtp == rtp) await StartTextIfAgreed(c, rtp); });
        // Their answer to our adding text turned it down (m=text with port 0): say so now, not at the timeout.
        else if (c.Rtp == rtp && rtp is not TextPeerConnection && c.TextState == "adding" && Interlocked.Exchange(ref c.AddTextTimer, null) is { } t)
        {
            t.Dispose();
            c.TextState = "refused";
            Log?.Invoke("they turned down text");
            Changed?.Invoke();
        }
        if (!video || c.Rtp != rtp || c.Media == null || c.Media.Video.HasValue) return;
        // Let the SIP user agent finish (send its answer, start the stream) before rebuilding.
        _ = Task.Run(async () =>
        {
            await Task.Delay(200);
            lock (_lock)
            {
                if (c.Rtp != rtp || c.State != CallState.Connected) return;
                c.Media?.Dispose();
                c.Media = null;
            }
            Log?.Invoke("video added to the call");
            await StartMediaAsync(c, rtp);
        });
    }

    private async Task ConnectedAsync(Call c, RTPSession rtp)
    {
        rtp.OnRemoteDescriptionChanged += _ => OnRemoteDescriptionChanged(c, rtp);
        c.ConnectedAt ??= DateTime.Now;
        // A test call their phone answered with the probe turned down (m=video 0): it can't do
        // tests, so it's an ordinary audio call now.
        if (c.Test && !PathProbe.Negotiated(rtp))
        {
            c.Test = false;
            var why = $"{ShortName(c.Remote)}'s phone can't do connection tests: this is an ordinary call now";
            Log?.Invoke($"call {c.Id}: {why}");
            PathTestNote?.Invoke(c, why);
        }
        SetState(c, CallState.Connected);
        await StartTextIfAgreed(c, rtp);
        await StartMediaAsync(c, rtp);
        if (c.Test) StartPathTest(c, rtp, 1);
    }

    // ---- Connection tests (PathTest.cs, PathTestRunner.cs, docs/bandwidth-test.md) ----

    /// <summary>A connection test as it goes, four times a second: the phase, the rates, and the windows since the last.</summary>
    public event Action<Call, PathProgress>? PathTestProgress;
    /// <summary>A connection test's result: both ends' reports put together (or what there is).</summary>
    public event Action<Call, PathSummary>? PathTestDone;
    /// <summary>Something to tell the user about a test call: their phone can't do tests, say.</summary>
    public event Action<Call, string>? PathTestNote;

    /// <summary>
    /// Whether this device is on a metered network (mobile data, a hotspot), where a test is light:
    /// a lower ceiling and byte budget (see <see cref="PathCaps"/>). Null for never (the desktop).
    /// </summary>
    public Func<bool>? MeteredNetwork { get; set; }

    /// <summary>
    /// Starts test <paramref name="n"/> on a test call (1 as it connects, the next for Test again),
    /// unless it has already started (their hello can start it first) or one is still running.
    /// <paramref name="theirId"/>: the test id from their hello, when theirs started it; otherwise
    /// a new one (PathTest.TestId says why it isn't from the Call-ID).
    /// </summary>
    private void StartPathTest(Call c, RTPSession rtp, int n, uint theirId = 0)
    {
        PathTestRunner run;
        lock (_lock)
        {
            if (c.Rtp != rtp || c.State != CallState.Connected || !c.Test || n != c.TestCount + 1 || c.Testing) return;
            uint id;
            lock (c.TestIds)
            {
                if (theirId != 0 && !c.TestIds.Add(theirId)) return;
                id = theirId != 0 ? theirId : PathTest.NewId(c.TestIds.Contains);
                c.TestIds.Add(id);
            }
            c.PathRun?.Dispose();
            c.TestCount = n;
            bool metered = false;
            try { metered = MeteredNetwork?.Invoke() == true; } catch { }
            run = new PathTestRunner(rtp, c.Outgoing, n, id, metered, ShortName(c.Remote),
                s => Log?.Invoke($"call {c.Id}: {s}"), report => SendPathReportAsync(c, report));
            run.Test.ClaimId = other => { lock (c.TestIds) return c.TestIds.Add(other); };
            run.Progress += p => { if (c.PathRun == run) PathTestProgress?.Invoke(c, p); };
            run.Done += s =>
            {
                if (c.PathRun != run) return;
                c.PathResult = s;
                PathTestDone?.Invoke(c, s);
                Changed?.Invoke();
            };
            c.PathRun = run;
            c.PathResult = null;
        }
        run.Start();
        Changed?.Invoke();
    }

    /// <summary>
    /// A probe packet while no test is running: their hello for a test this call hasn't had starts
    /// ours, with its id (Test again at their end, or their first test's hello before ours started).
    /// </summary>
    private void TheirTestStarting(Call c, RTPSession rtp, byte[] payload)
    {
        if (!PathProbe.Header.TryRead(payload, out var h) || h.Type != PathProbe.Kind.Hello || h.TestId == 0) return;
        lock (c.TestIds)
            if (c.TestIds.Contains(h.TestId)) return;
        int next = c.TestCount + 1;
        _ = Task.Run(() => StartPathTest(c, rtp, next, h.TestId));
    }

    /// <summary>Test again: the next test on a test call, once the last one's done. The far end's side starts on our hello.</summary>
    public void TestAgain(string id)
    {
        var c = Find(id);
        if (c?.Rtp is not { } rtp || c.State != CallState.Connected || !c.Test || c.Testing) return;
        Log?.Invoke($"call {c.Id}: testing again");
        StartPathTest(c, rtp, c.TestCount + 1);
    }

    /// <summary>Stops the test running on a call: the far end's told, and both get what there is.</summary>
    public void StopTest(string id)
    {
        if (Find(id) is { Testing: true } c) c.PathRun?.Stop(1);
    }

    /// <summary>
    /// Test through the relay: this test call ends, and another to them starts with Always relay on
    /// for it alone. WebRTC only (plain RTP has no relay): it's a WebRTC call whatever the first was.
    /// </summary>
    public Call? TestThroughRelay(string id)
    {
        var c = Find(id);
        if (c == null) return null;
        var to = c.Outgoing ? c.Remote : c.CallerUri ?? c.Remote;
        var account = c.Account?.Id;
        Hangup(id, "Testing through the relay");
        return Dial(to, false, account, ContactMedia.WebRtc, test: true, relayOnly: true);
    }

    /// <summary>Sends our test results to the far end: an INFO in the call's dialog (RFC 6086 Info Package). True once they've taken it.</summary>
    private async Task<bool> SendPathReportAsync(Call c, PathReport report)
    {
        if (c.Ua?.Dialogue is not { } dialogue) return false;
        var info = dialogue.GetInDialogRequest(SIPMethodsEnum.INFO);
        info.Body = report.ToWireJson();
        info.Header.ContentType = PathProbe.InfoContentType;
        info.Header.ContentLength = System.Text.Encoding.UTF8.GetByteCount(info.Body);
        info.Header.UnknownHeaders.Add($"Info-Package: {PathProbe.InfoPackage}");
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tx = new SIPNonInviteTransaction(_transport, info, null);
        tx.NonInviteTransactionFinalResponseReceived += (_, _, _, resp) =>
        {
            Log?.Invoke($"call {c.Id}: path test: our results by INFO: {resp.ShortDescription}");
            done.TrySetResult(resp.StatusCode is >= 200 and < 300);
            return Task.FromResult(System.Net.Sockets.SocketError.Success);
        };
        tx.NonInviteTransactionFailed += (_, reason) =>
        {
            Log?.Invoke($"call {c.Id}: path test: our results by INFO failed: {reason}");
            done.TrySetResult(false);
        };
        tx.SendRequest();
        // (A non-INVITE transaction gives up after 32 s, so this is only in case it says nothing.)
        return await Task.WhenAny(done.Task, Task.Delay(40_000)) == done.Task && done.Task.Result;
    }

    /// <summary>A header's value from a request's unrecognised headers, or null.</summary>
    private static string? OtherHeader(SIPHeader h, string name) =>
        h.UnknownHeaders.Select(l => l.Split(':', 2)).FirstOrDefault(p => p.Length == 2 && p[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))?[1].Trim();

    /// <summary>
    /// An INFO with an Info-Package (RFC 6086): the far end's test results, on a test call (which
    /// said Recv-Info: sipsorcery-pathtest). Any other package, or ours on a call that isn't a
    /// test, is answered 469 Bad Info Package, as section 4.2.2 has it.
    /// </summary>
    private async Task OnInfoPackage(SIPRequest req, Call? c, string package)
    {
        if (c == null)
        {
            await _transport.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist, null));
            return;
        }
        if (!string.Equals(package, PathProbe.InfoPackage, StringComparison.OrdinalIgnoreCase) || !c.Test)
        {
            await _transport.SendResponseAsync(SIPResponse.GetResponse(req, (SIPResponseStatusCodesEnum)469, "Bad Info Package"));
            return;
        }
        var report = PathReport.FromJson(req.Body ?? "");
        await _transport.SendResponseAsync(SIPResponse.GetResponse(req,
            report != null ? SIPResponseStatusCodesEnum.Ok : SIPResponseStatusCodesEnum.BadRequest, report != null ? null : "Unreadable test results"));
        if (report == null) { Log?.Invoke($"call {c.Id}: path test: their results by INFO couldn't be read"); return; }
        Log?.Invoke($"call {c.Id}: path test: their results by INFO ({req.Body?.Length ?? 0} bytes)");
        c.PathRun?.TheirReport(report);
    }

    private async Task StartMediaAsync(Call c, RTPSession rtp)
    {
        var media = _media.Create(rtp, s => Log?.Invoke(s));
        media.AudioLossPercent = AudioLossPercent;
        media.VideoLossPercent = VideoLossPercent;
        media.TxLostChanged += lost => TxLostChanged?.Invoke(c, lost);
        media.Quality += sample =>
        {
            Quality?.Invoke(c, sample);
            // Their RTCP reports (on what we send): when the first and the latest came, and the round trip.
            if (sample.Dir != "sent") return;
            var now = StreamLog.PageTime(DateTime.Now);
            if (c.Streams.Get("rtcpFirstAt") == null)
            {
                c.Streams.Set("rtcpFirstAt", now);
                c.Streams.AddEvent("rtcp", "their first report ↓", "ok");
            }
            c.Streams.Set("rtcpLastAt", now);
            c.Streams.Count("rtcpReports");
            if (sample.RttMs is { } rtt) c.Streams.Set("rtcpRtt", Math.Round(rtt, 1));
            // Every report, not just the first: the page only gets the facts when told they
            // changed, and without this its last report time stays at the first (so "Stopped").
            StreamsChangedSoon(c);
        };
        c.Media = media;
        Log?.Invoke($"call connected: {media.Describe()}");
        Details?.Invoke(c, DescribeCall(c, rtp, media));
        if (await media.PageOfferAsync() is { } offer) MediaOffer?.Invoke(c, offer);
        else MediaNative?.Invoke(c, media.Video.HasValue);
    }

    private static MediaStream? StreamFor(RTPSession rtp, SDPMediaTypesEnum kind) => kind switch
    {
        SDPMediaTypesEnum.audio => rtp.AudioStream,
        SDPMediaTypesEnum.video => rtp.VideoStream,
        SDPMediaTypesEnum.text => rtp.TextStream,
        _ => null,
    };

    private static CallDetails DescribeCall(Call c, RTPSession rtp, ICallMedia callMedia)
    {
        var dialogue = c.Ua?.Dialogue;
        var ep = dialogue?.RemoteSIPEndPoint;
        var a = c.Account;
        var media = rtp.RemoteDescription?.Media.Where(m => m.Port != 0).ToList() ?? new();
        bool mediaEncrypted = media.Count > 0 && media.All(m => m.Transport.Contains("TLS", StringComparison.OrdinalIgnoreCase)
            || StreamFor(rtp, m.Media)?.IsSecurityContextReady() == true);
        static string? Codec(SDPAudioVideoMediaFormat? f) =>
            f is { } x ? $"{x.Name()} {(x.ClockRate() % 1000 == 0 ? $"{x.ClockRate() / 1000} kHz" : $"{x.ClockRate()} Hz")}" : null;
        return new CallDetails(
            Direction: c.Outgoing ? "outgoing" : "incoming",
            Account: a?.Aor,
            Signalling: ep == null ? null : $"{ep.Protocol.ToString().ToUpperInvariant()} {ep.Address}:{ep.Port}",
            TheirPhone: string.IsNullOrWhiteSpace(c.TheirPhone) ? null : c.TheirPhone,
            CallId: dialogue?.CallId,
            TheirMedia: rtp.HasAudio ? rtp.AudioStream.DestinationEndPoint?.ToString() : null,
            // Every stream encrypted: WebRTC's DTLS (UDP/TLS/RTP/SAVP, and the data channel's
            // DTLS/SCTP), or SRTP with keys agreed in the SDP, which best effort does on RTP/AVP
            // lines too, so it's the stream that says. SIP over TLS shows as tls.
            MediaEncrypted: mediaEncrypted,
            SignallingEncrypted: ep?.Protocol is SIPProtocolsEnum.tls or SIPProtocolsEnum.wss,
            Audio: Codec(callMedia.Audio),
            Video: callMedia.Video is { } v ? v.Name() : null,
            // How: "DTLS + SRTP" when the keys came from a DTLS handshake on the media path
            // (WebRTC, a browser phone), "SRTP" when they were in the SDP (SDES), which is only as
            // private as the SIP.
            MediaSecurity: !mediaEncrypted ? null
                : media.All(m => m.Transport.Contains("TLS", StringComparison.OrdinalIgnoreCase)) ? "DTLS + SRTP" : "SRTP");
    }

    private async Task OnRequest(SIPEndPoint local, SIPEndPoint remote, SIPRequest req)
    {
        // Not a registrar: browser phones register with a SIP server (sipsorcery.com) and can
        // call this app directly over its WebSocket without registering.
        if (req.Method == SIPMethodsEnum.REGISTER)
        {
            await _transport.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.MethodNotAllowed, "Not a registrar"));
            return;
        }
        if (req.Method == SIPMethodsEnum.INFO) { await OnInfo(req); return; }
        if (req.Method == SIPMethodsEnum.BYE) { TransferorHungUp(req); return; }
        if (req.Method != SIPMethodsEnum.INVITE || !string.IsNullOrEmpty(req.Header.To.ToTag)) return;
        // An INVITE with Replaces (RFC 3891) is someone's attended transfer taking over one of
        // our calls: that call's user agent answers it (ReplacementArriving). One for a call we
        // don't have is answered 481, as the RFC says.
        if (!string.IsNullOrWhiteSpace(req.Header.Replaces))
        {
            var replaces = SIPReplacesParameter.Parse(req.Header.Replaces);
            if (replaces != null && Calls.Any(x => x.State == CallState.Connected && x.Ua?.Dialogue?.CallId == replaces.CallID)) return;
            Log?.Invoke($"INVITE with Replaces for a call we don't have ({req.Header.Replaces}): 481");
            await _transport.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist, "No call to replace"));
            return;
        }

        // Do not disturb: a new call is answered 486 Busy Here without ringing; the calls you're
        // on carry on. It's still recorded, as an incoming call noted "Do not disturb" (not a
        // missed call: you chose not to be disturbed, so no badge), so you can see who called.
        // Unless a plugin answers calls while you're busy: then it goes to the plugin, without
        // ringing here, and gets busy only if no plugin takes it.
        // A connection test (its offer's video line has only the probe) rings as one, and never
        // goes to a plugin: a test needs this softphone at the far end.
        bool test = PathProbe.Offers(req.Body);
        bool toPlugin = !test && DoNotDisturb && Plugins?.Takes(PluginProtocol.OfferReasons.Busy) == true;
        if (DoNotDisturb && !toPlugin)
        {
            await _transport.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.BusyHere, null));
            var from = req.Header.From.FromURI.ToString();
            Call away;
            lock (_lock)
            {
                away = new Call
                {
                    Id = (++_nextId).ToString(), State = CallState.Ended, Outgoing = false, Account = AccountForIncoming(req),
                    Remote = string.IsNullOrWhiteSpace(req.Header.From.FromName) ? from : $"{req.Header.From.FromName} <{from}>",
                    EndedAt = DateTime.Now, EndReason = DoNotDisturbReason,
                };
            }
            Log?.Invoke($"do not disturb: turned away a call from {away.Remote} (486 Busy Here)");
            RecordEnded(away);
            return;
        }

        Call c;
        lock (_lock)
        {
            if (LiveCount >= MaxCalls)
            {
                _ = _transport.SendResponseAsync(SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.BusyHere, null));
                return;
            }
            c = NewCall();
            // A browser phone's Contact is an address nothing can reach (sip:x@y.invalid;transport=ws,
            // RFC 7118): our requests in the call (BYE, re-INVITEs) only get to it over the
            // WebSocket connection its INVITE came on. As the outbound proxy, they go there.
            var ua = NewUserAgent(c, remote.Protocol is SIPProtocolsEnum.ws or SIPProtocolsEnum.wss ? remote : null);
            c.Ua = ua;
            c.Incoming = ua.AcceptCall(req);
            ua.ServerCallCancelled += (_, _) => End(c, "Missed call");
            c.Remote = req.Header.From.FromURI.ToString();
            c.Outgoing = false;
            c.Account = AccountForIncoming(req);
            c.CallerAor = AorOf(req.Header.From.FromURI);
            c.CalledAor = AorOf(req.Header.To.ToURI);
            c.TheirPhone = req.Header.UserAgent;
            c.IncomingOffer = req.Body;
            AttachStreams(c, req.Header.CallId);
            // A call from a browser phone is answered with WebRTC media: one over WebSocket, or
            // one whose offer is WebRTC's (it came through a server, so over UDP, TCP or TLS).
            c.WebRtc = remote.Protocol is SIPProtocolsEnum.ws or SIPProtocolsEnum.wss || IsWebRtcOffer(req.Body);
            var name = req.Header.From.FromName;
            c.CallerUri = c.Remote;
            c.CallerName = string.IsNullOrWhiteSpace(name) ? null : name;
            if (!string.IsNullOrWhiteSpace(name)) c.Remote = $"{name} <{c.Remote}>";
            c.Test = test;
            c.IncomingVideo = !test && _settings.OfferVideo && OffersVideo(req.Body);
            if (test) Log?.Invoke($"connection test call from {c.Remote}");
            if (toPlugin)
            {
                // Shown as the plugin's from the start, so it never rings here.
                c.Quiet = true;
                // (A plugin that's just gone still shows here until the offer finds none, and it gets busy.)
                c.Agent = Plugins!.Answerer ?? "A plugin";
                c.AgentStatus = "Answering…";
            }
            SetState(c, CallState.Ringing);
            // Relay passwords a suspended iPhone app let go stale: new ones while it rings.
            Network?.Refresh("a call is ringing");
        }
        c.Incoming!.Progress(SIPResponseStatusCodesEnum.Ringing, null, null, null, null);
        if (toPlugin) _ = SendToPluginAsync(c.Id, PluginProtocol.OfferReasons.Busy);
        else if (!test && Plugins is { } plugins && plugins.Takes(PluginProtocol.OfferReasons.Unanswered))
        {
            // Not answered in time: offered to a plugin (if one's there by then).
            var id = c.Id;
            c.PluginTimer = new System.Threading.Timer(_ => _ = SendToPluginAsync(id, PluginProtocol.OfferReasons.Unanswered), null, plugins.RingSeconds * 1000, Timeout.Infinite);
        }
    }

    // ---- Plugins: a call a plugin answers for you (PluginHost.cs, PluginMedia.cs) ----

    /// <summary>
    /// Gives a ringing call to a plugin: offered to those allowed, and answered with the first
    /// that takes it, its audio to and from the plugin, and video too if the caller offered it
    /// and the plugin sends video, in the codecs it sends. <paramref name="reason"/>
    /// is why (see <see cref="PluginProtocol.OfferReasons"/>): unanswered (it rang long enough),
    /// busy (Do not disturb) or sent (you sent it, from its card). If none takes it, it rings on,
    /// or a call under Do not disturb gets busy as it would have.
    /// </summary>
    public async Task SendToPluginAsync(string id, string reason)
    {
        var c = Find(id);
        var host = Plugins;
        if (c == null || host == null) return;
        lock (_lock)
        {
            Interlocked.Exchange(ref c.PluginTimer, null)?.Dispose();
            if (c.State != CallState.Ringing || c.Answering || c.Offering || c.Incoming == null) return;
            c.Offering = true;
        }
        var link = int.TryParse(c.Id, out int n)
            ? await host.OfferAsync(n, c.CallerUri ?? c.Remote, c.CallerName, c.CalledAor, c.Account?.Label, reason, c.IncomingVideo)
            : null;
        SIPUserAgent? ua = null;
        SIPServerUserAgent? uas = null;
        RTPSession? rtp = null;
        bool busy = false;
        lock (_lock)
        {
            c.Offering = false;
            if (link == null || c.State != CallState.Ringing || c.Answering || c.Incoming == null)
            {
                link?.End(PluginProtocol.EndReasons.Ended);
                link = null;
                if (c.State == CallState.Ringing && c.Quiet)
                {
                    c.Incoming?.Reject(SIPResponseStatusCodesEnum.BusyHere, null);
                    busy = true;
                }
                else c.Agent = null;
            }
            else
            {
                c.Answering = true;
                (ua, uas) = (c.Ua, c.Incoming);
                // Video only in the codecs the plugin sends (it encodes, we only packetise), and
                // only if it sends any: else the answer turns their video down.
                rtp = NewSession(c, false, c.IncomingOffer);
                if (c.IncomingVideo && link.VideoCodecs.Count > 0) MediaRelay.AddVideoTrack(rtp, link.VideoCodecs);
                c.Rtp = rtp;
                c.PluginLink = link;
                c.Agent = c.AnsweredBy = link.Name;
                c.AgentStatus = "Answering…";
            }
        }
        if (link == null || rtp == null)
        {
            if (busy)
            {
                Log?.Invoke($"do not disturb: no plugin took the call from {c.Remote} (486 Busy Here)");
                End(c, DoNotDisturbReason);
            }
            else Changed?.Invoke();
            return;
        }
        WireLink(c, link);
        Changed?.Invoke();
        await CandidatesAsync(c, rtp, "answer");
        if (ua != null && uas != null && await ua.Answer(uas, rtp)) PluginConnected(c, rtp, link);
        else End(c, "Couldn't answer");
    }

    private void PluginConnected(Call c, RTPSession rtp, PluginCallLink link)
    {
        rtp.OnRemoteDescriptionChanged += _ => OnRemoteDescriptionChanged(c, rtp);
        PluginMedia media;
        lock (_lock)
        {
            // They may have hung up while it was being answered.
            if (c.State != CallState.Ringing || c.PluginLink != link) return;
            c.ConnectedAt ??= DateTime.Now;
            media = new PluginMedia(rtp, link, s => Log?.Invoke(s));
            c.PluginMedia = media;
            SetState(c, CallState.Connected);
        }
        media.Start();
        link.Start(media.SampleRate, media.Codec, media.VideoCodec);
        Log?.Invoke($"call {c.Id}: {link.Name} has it ({media.Codec}, {media.SampleRate} Hz{(media.VideoCodec != null ? $", video {media.VideoCodec}" : link.VideoCodecs.Count > 0 ? ", no video: their phone took none of its codecs" : "")})");
    }

    /// <summary>What a plugin does on a call: hang up, say how it's going, what's been said, and what it came to.</summary>
    private void WireLink(Call c, PluginCallLink link)
    {
        link.HangupAsked += () => { if (c.PluginLink == link) Hangup(c.Id, $"{link.Name} hung up"); };
        link.Status += text => { if (c.PluginLink != link) return; c.AgentStatus = text; Changed?.Invoke(); };
        link.Transcript += (speaker, text) =>
        {
            if (c.PluginLink != link) return;
            lock (c.AgentTranscript)
            {
                c.AgentTranscript.Add((speaker, text));
                if (c.AgentTranscript.Count > AgentLinesKept) c.AgentTranscript.RemoveAt(0);
            }
            Changed?.Invoke();
        };
        // (Also once the call's over: a plugin often says what it came to as it finishes.)
        link.Notes += text => { c.AgentNotes = text; c.NotesArrived.TrySetResult(); Changed?.Invoke(); };
        // The plugin went (it stopped, or plugins were turned off): its call ends. (Ringing you
        // instead would put a caller you didn't pick on your microphone.)
        link.Gone += () =>
        {
            if (c.PluginLink != link) return;
            Log?.Invoke($"call {c.Id}: {link.Name} went away");
            if (c.State == CallState.Connected) Hangup(c.Id, $"{link.Name} stopped");
            else End(c, "Couldn't answer");
        };
    }

    /// <summary>
    /// You take a call over from the plugin on it: the plugin's told and its audio stops, and the
    /// call is yours as any other, its media relayed to the page (which then answers the relay's
    /// offer, and puts the call you were on on hold).
    /// </summary>
    public async Task TakeOverAsync(string id)
    {
        var c = Find(id);
        if (c == null) return;
        PluginCallLink link;
        PluginMedia? media;
        RTPSession rtp;
        lock (_lock)
        {
            if (c.State != CallState.Connected || c.PluginLink is not { } l || c.Rtp is not { } r) return;
            (link, media, rtp) = (l, c.PluginMedia, r);
            c.PluginLink = null;
            c.PluginMedia = null;
            c.Agent = null;
            c.TakenOver = true;
        }
        media?.Dispose();
        link.End(PluginProtocol.EndReasons.TakenOver);
        Log?.Invoke($"call {c.Id}: you took it over from {link.Name}");
        Changed?.Invoke();
        await StartTextIfAgreed(c, rtp);
        await StartMediaAsync(c, rtp);
    }

    /// <summary>
    /// The offer is a WebRTC one: its media is DTLS-SRTP (UDP/TLS/RTP/SAVPF from browsers,
    /// UDP/TLS/RTP/SAVP from SIPSorcery's RTCPeerConnection). A plain SIP phone offers RTP/AVP, or
    /// RTP/SAVP with SDES keys.
    /// </summary>
    private static bool IsWebRtcOffer(string? sdp)
    {
        if (string.IsNullOrWhiteSpace(sdp)) return false;
        try { return SDP.ParseSDPDescription(sdp).Media.Any(m => m.Port != 0 && m.Transport.Contains("TLS/RTP/SAVP", StringComparison.OrdinalIgnoreCase)); }
        catch { return false; }
    }

    private static bool OffersVideo(string? sdp)
    {
        if (string.IsNullOrWhiteSpace(sdp)) return true;
        try { return SDP.ParseSDPDescription(sdp).Media.Any(m => m.Media == SDPMediaTypesEnum.video && m.Port != 0); }
        catch { return true; }
    }

    /// <summary>A user agent for a call, sending its requests via <paramref name="outboundProxy"/> if given.</summary>
    private SIPUserAgent NewUserAgent(Call c, SIPEndPoint? outboundProxy = null)
    {
        var ua = new SIPUserAgent(_transport, outboundProxy);
        // Every call this user agent places is this call's (a retry, a transfer's call to its
        // target): its Call-ID's messages go to the call's offers and answers.
        ua.ClientCallTrying += (_, resp) => AttachStreams(c, resp?.Header.CallId);
        ua.ClientCallRinging += (_, resp) => AttachStreams(c, resp?.Header.CallId);
        ua.ClientCallAnswered += (_, resp) => AttachStreams(c, resp?.Header.CallId);
        ua.ClientCallFailed += (_, _, resp) => AttachStreams(c, resp?.Header.CallId);
        // Only the call's current user agent, once connected. The user agent raises this too when
        // a call we place fails with WebRTC media (closing the RTCPeerConnection), and for a
        // turned-down attempt DialAsync retries; there, DialAsync gives the real reason.
        ua.OnCallHungup += _ =>
        {
            if (c.HangingUp || c.Ua != ua || c.State != CallState.Connected) return;
            // They'd hung up during their transfer, and its target couldn't be reached: TransferOutcome
            // is ending the call, and says why.
            if (c.Transfer is { Role: "in", Status: "failed", TransferorGone: true }) return;
            // Hanging up on us while our transfer's going (and hasn't failed) is it done: the
            // transferee does when the target answers, and so does the target of an attended one.
            if (c.Transfer is { Role: "out", Status: "calling" or "done" } t) EndTransferred(c, t.Target);
            // A transfer you'd cancelled that their phone went ahead with (SIP can't call one back).
            else if (c.CancelledTransferTo is { } to)
            {
                c.TransferNote = $"Transferred to {to} (their phone went ahead after you cancelled)";
                End(c, c.TransferNote);
            }
            // The user agent hangs up itself when their audio stops (an RTP timeout): not them.
            else End(c, c.TimedOut ?? "They hung up");
        };
        // Transfer (see BlindTransfer and TransferRequested).
        ua.OnTransferNotify += sipfrag => OnTransferNotify(c, ua, sipfrag);
        ua.OnTransferRequested += (referTo, referredBy) => TransferRequested(c, ua, referTo, referredBy);
        ua.OnTransferConfirmAsync += (referTo, _) => TransferConfirm(c, ua, referTo);
        ua.OnTransferCallDescriptorCreated += (d, refer) => TransferCallDescriptor(c, d, refer);
        ua.OnTransferToTargetSuccessful += _ => TransferOutcome(c, ua, true);
        ua.OnTransferToTargetFailed += _ => TransferOutcome(c, ua, false);
        ua.ClientCallTrying += (uac, _) => { if (c.Transfer is { Role: "in", Status: "calling" } t && c.Ua == ua) TargetCallStarted(c, t, uac); };
        ua.ClientCallRinging += (uac, _) =>
        {
            if (c.Transfer is not { Role: "in", Status: "calling" } t || c.Ua != ua) return;
            TargetCallStarted(c, t, uac);
            if (t.Cancelled) return;
            t.Rang = true;
            NotifyTransferor(c, t, "180 Ringing", false);
            t.Detail = t.TransferorGone ? $"{t.By} hung up. {t.Target} is ringing…" : $"{t.By} is transferring you to {t.Target}: ringing…";
            Changed?.Invoke();
        };
        ua.ClientCallFailed += (_, err, resp) => { if (c.Transfer is { Role: "in", Status: "calling" } t && c.Ua == ua) (t.Failure, t.FailureError) = (resp, err); };
        ua.OnAttendedTransferRequested += invite => ReplacementArriving(c, ua, invite);
        ua.OnAttendedTransferAccepted += _ => ReplacementDone(c, ua);
        ua.RemotePutOnHold += () => { if (c.Ua != ua) return; c.HeldByThem = true; Log?.Invoke($"{c.Remote} put the call on hold"); Changed?.Invoke(); };
        ua.RemoteTookOffHold += () => { if (c.Ua != ua) return; c.HeldByThem = false; Log?.Invoke($"{c.Remote} took the call off hold"); Changed?.Invoke(); };
        // Keypad tones they send as RFC 4733 telephone-events: once per tone, at its start.
        ua.OnDtmfTone += (tone, _) => { if (c.Ua == ua && tone < DtmfDigits.Length) OnDtmfIn(c, DtmfDigits[tone].ToString(), "RFC 4733"); };
        // They add video to a call that has none of ours yet (an audio call we placed: its
        // session was made without video): put our video codecs on it before the answer is
        // written, or the answer turns video down (m=video 0). Video they add starts with our
        // camera off (see the page's onMediaOffer). Not on a WebRTC call, whose connection can't
        // take a track like this mid-call.
        ua.OnRemoteMediaStreamAdded += kind =>
        {
            if (kind != SDPMediaTypesEnum.video || c.Ua != ua || c.WebRtc || !_settings.OfferVideo || c.Rtp is not { } rtp || rtp is RTCPeerConnection) return false;
            // A plugin's call: its video is settled when it's answered (a plugin sends what it
            // said it would then). Video can be added once you've taken it over.
            if (c.PluginLink != null)
            {
                Log?.Invoke($"{c.Remote} is adding video: {c.Agent ?? "a plugin"} has the call, so it's turned down");
                return false;
            }
            // A video stream already there is one we declined before (port 0, so with no RTP
            // channel; video they offered while putting the call on hold, say): a track can't be
            // put on it now, and the answer declines the video again.
            if (rtp.HasVideo && !rtp.VideoStream.HasRtpChannel())
            {
                Log?.Invoke($"{c.Remote} is adding video: we declined it earlier in the call, and can't take it now");
                return false;
            }
            _media.AddVideoTrack(rtp);
            Log?.Invoke($"{c.Remote} is adding video: taking it");
            return true;
        };
        return ua;
    }

    private void End(Call c, string reason)
    {
        lock (_lock)
        {
            if (c.State is CallState.Idle or CallState.Ended) return;
            c.EndReason = reason;
            // The SRTP failures since the last tick: the saved diagnostics have them all.
            if (c.Rtp is { } ended) try { CountSrtpErrors(c, ended); } catch { }
            Interlocked.Exchange(ref c.AddVideoTimer, null)?.Dispose();
            Interlocked.Exchange(ref c.AddTextTimer, null)?.Dispose();
            Interlocked.Exchange(ref c.HoldTimer, null)?.Dispose();
            Interlocked.Exchange(ref c.PluginTimer, null)?.Dispose();
            Interlocked.Exchange(ref c.IceRestartTimer, null)?.Dispose();
            c.IceRestarting = false;
            // A test still running stops, with what this end has (it says the call ended).
            c.PathRun?.Dispose();
            // A plugin on the call: its audio stops, and it's told the call's over, and why.
            c.PluginMedia?.Dispose();
            c.PluginMedia = null;
            c.PluginLink?.End(reason == "They hung up" ? PluginProtocol.EndReasons.HungUp : PluginProtocol.EndReasons.Ended);
            c.PluginLink = null;
            c.Agent = null;
            c.Rtt?.Dispose();
            c.Rtt = null;
            c.Media?.Dispose();
            c.Media = null;
            try { c.Rtp?.Close(reason); } catch { }
            c.Rtp = null;
            c.Ua = null;
            c.Incoming = null;
            c.Held = c.HeldByThem = c.HoldWanted = false;
            c.EndedAt = DateTime.Now;
            // One call of an attended transfer ending any other way than by the transfer (you hung
            // up on it before it went through, say) is the transfer over: the call left isn't
            // being transferred any more, and can be again. (Before, it stayed "under way", with
            // Transfer disabled on it until it ended.)
            if (c.TransferNote == null && c.Transfer is { PartnerId: { } pid }
                && _calls.FirstOrDefault(x => x.Id == pid) is { Transfer: { } pt } partner && pt.PartnerId == c.Id && partner.State != CallState.Ended)
            {
                partner.Transfer = null;
                Log?.Invoke($"call {partner.Id}: the transfer with call {c.Id} is over: that call ended ({reason})");
            }
            SetState(c, CallState.Ended);
        }
        // A plugin that had the call says what it came to as it finishes ("left a 12 s message"),
        // once it's been told the call's over: the history waits a moment for that.
        if (c.AnsweredBy != null && !c.TakenOver && c.AgentNotes == null)
            _ = Task.WhenAny(c.NotesArrived.Task, Task.Delay(PluginNotesWaitMs)).ContinueWith(_ => RecordEnded(c));
        else RecordEnded(c);
        // Kept for a moment, so the page can say how it ended, then dropped from the list.
        _ = Task.Delay(EndedKeepMs).ContinueWith(_ =>
        {
            lock (_lock) _calls.Remove(c);
            Changed?.Invoke();
        });
        // Its SIP keeps going to its log a while longer (WireLingerMs), for the ladder.
        int wireAtEnd = c.Streams.WireCount;
        _ = Task.Delay(WireLingerMs).ContinueWith(_ =>
        {
            ForgetStreams(c);
            if (c.Streams.WireCount > wireAtEnd) LateWire?.Invoke(c, c.Streams.Build().Wire);
        });
    }

    private const int PluginNotesWaitMs = 2000;

    private void SetState(Call c, CallState state)
    {
        c.State = state;
        if (state != CallState.Ended) c.EndReason = null;
        Log?.Invoke($"call {c.Id} {state.ToString().ToLowerInvariant()} {c.Remote} {c.EndReason}".TrimEnd());
        Changed?.Invoke();
    }

    private void SetRegistration(AccountRegistration reg, string state, string? detail)
    {
        if (reg.State == state && reg.Detail == detail) return;
        reg.State = state;
        reg.Detail = detail;
        Log?.Invoke($"{reg.Account.Label}: registration {state} {detail}".TrimEnd());
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _streamsTick?.Dispose();
        if (_watchingAddresses) System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        lock (_networkLock) _networkTimer.Dispose();
        foreach (var c in Calls.Where(c => c.State == CallState.Connected)) c.Ua?.Hangup();
        lock (_accounts) foreach (var reg in _accounts.Values) StopRegistration(reg);
        Thread.Sleep(300);
        _transport.Shutdown();
    }
}
