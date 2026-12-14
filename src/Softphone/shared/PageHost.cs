using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using SIPSorcery.Softphone.Plugins;

namespace SIPSorcery.Softphone;

/// <summary>
/// The message bridge between the page (<c>wwwroot</c>) and <see cref="Phone"/>, shared by every
/// app that shows the page: the desktop's window (WebView2) and the iPhone's (WKWebView). Each app
/// subclasses it with its own part: how a message reaches the page (<see cref="SendToPage"/>), the
/// log file, its main thread, and the messages only it understands (<see cref="OnHostMessageAsync"/>).
/// Page → host: ready, dial, answer, decline, hangup, hold, add-video, text, add-text, loss,
/// media-answer, transfer {id, target} or {id, address, label}, transfer-dismiss, transfer-answer,
/// transfer-cancel, transfer-leave, for accounts account-select, account-save, account-enable,
/// account-remove, account-register, and for the call history history-remove {ids} and
/// history-restore {ids} (Undo). Host → page: state (every call, with the accounts and their
/// registrations), history (every past call, newest first: on ready and whenever it changes),
/// media-offer (again when video is added), media-health, quality (RTCP reception reports, for
/// diagnostics), details, text, video-refused, account-saved, account-error, log. Messages about
/// one call carry its <c>id</c>. Contacts (the address field's suggestions): contact-save {name,
/// uri, account?, media?} and contact-remove from the page, contacts {contacts: [{name, uri,
/// account?, media?}]} to it. dial {address, video, account?, media?}: media is the contact's
/// (Contacts.cs ContactMedia), when it has one.
/// </summary>
public abstract class PageHost : IDisposable
{
    protected static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    protected Settings Settings { get; }
    public Phone Phone { get; }
    protected AccountStore Accounts { get; }
    protected CallHistory History { get; }
    protected ContactStore Contacts { get; }
    protected LiveStreams Live { get; }
    /// <summary>Plugins that answer calls (PluginHost.cs): the desktop's; null where there are none.</summary>
    protected PluginHost? Plugins { get; }
    /// <summary>STUN, and the TURN relay where the app has it, for WebRTC calls (Settings › Network).</summary>
    protected NetworkSettings Network { get; }

    /// <summary>The page has said it's ready: messages to it now arrive.</summary>
    public bool PageReady { get; private set; }

    private readonly List<object> _pendingMedia = new();   // media-offer and media-native made before the page was ready
    private readonly Dictionary<string, Phone.CallState> _lastStates = new();   // each call's state at the last Changed
    private int _dialsLeft;
    private string? _dialCallId;   // the call --dial placed, to place it again when it ends (--dial-count)
    // Call id -> its history entry's id (this run's calls), and snapshots that came before their entry.
    private readonly Dictionary<string, string> _diagEntry = new();
    private readonly Dictionary<string, string> _diagPending = new();

    /// <param name="media">How calls' media is done: by default the page's WebRTC (see <see cref="Phone"/>'s).</param>
    /// <param name="canRelay">The app offers a TURN relay at Cloudflare in Settings (the desktop and the iPhone do).</param>
    /// <param name="dualStack">SIP listens on IPv6 as well as IPv4 (the iPhone, which may be on an IPv6-only network).</param>
    protected PageHost(Settings settings, PluginHost? plugins = null, ICallMediaFactory? media = null, bool canRelay = false, bool dualStack = false)
    {
        Settings = settings;
        _dialsLeft = settings.DialCount;
        Phone = new Phone(settings, media, dualStack);
        Network = new NetworkSettings(settings.Profile, canRelay, settings.TurnApi, settings.RelayOnly);
        Network.Log += WriteLog;
        Network.Changed += PostState;
        Phone.Network = Network;
        Accounts = new AccountStore(settings.Profile, settings.Account);
        History = new CallHistory(settings.Profile);
        Contacts = new ContactStore(settings.Profile);
        Live = new LiveStreams(settings.Profile);
        // Plugins (PluginHost.cs): programs on this PC that answer calls for you. Off until
        // turned on in Settings; the pipe opens once the page is there.
        Plugins = plugins;
        if (plugins != null)
        {
            plugins.Log += WriteLog;
            plugins.Changed += PostState;
            Phone.Plugins = plugins;
        }

        Phone.Changed += () =>
        {
            PostState();
            lock (_lastStates)
            {
                foreach (var c in Phone.Calls)
                {
                    var state = c.State;
                    _lastStates.TryGetValue(c.Id, out var last);
                    if (state == last) continue;
                    _lastStates[c.Id] = state;
                    var id = c.Id;
                    // Once per call, on starting to ring: Changed comes again while it rings.
                    // Answered alongside any other calls; holding them is the page's choice.
                    // (Not a call under Do not disturb going to a plugin: it doesn't ring here.)
                    bool quiet = c.Agent != null;
                    if (Settings.AutoAnswer && state == Phone.CallState.Ringing && !quiet)
                        _ = Task.Delay(1000).ContinueWith(_ => Phone.AnswerAsync(id));
                    // A call coming in while the app's out of sight: the app's to bring it back.
                    if (state == Phone.CallState.Ringing && !c.Outgoing && !quiet) IncomingCallRinging(c);
                    // Testing switches: hang up after a while, and dial again once a call has ended.
                    if (state == Phone.CallState.Connected && Settings.HangupAfter is { } secs)
                        _ = Task.Delay(secs * 1000).ContinueWith(_ => Phone.Hangup(id));
                    if (state == Phone.CallState.Ended && id == _dialCallId && --_dialsLeft > 0 && !string.IsNullOrWhiteSpace(Settings.Dial))
                        _ = Task.Delay(2000).ContinueWith(_ => DialAtStart());
                }
                // Calls the phone has dropped from its list.
                foreach (var gone in _lastStates.Keys.Where(k => Phone.Find(k) == null).ToList()) _lastStates.Remove(gone);
            }
        };
        Phone.Log += WriteLog;
        // Every call that ends goes into the history, which the page is sent again.
        Phone.Ended += c =>
        {
            // Its broadcast, if it was live: the page stops it too, but it may not get the chance.
            _ = Live.StopAsync(c.Id);
            var e = HistoryEntry.From(c);
            History.Add(e);
            // Its diagnostics, which the page sends as the call ends: before this, or after.
            string? diag;
            lock (_diagPending) { _diagEntry[c.Id] = e.Id; _diagPending.Remove(c.Id, out diag); }
            if (diag != null) SaveDiagnostics(c.Id, e.Id, diag);
            LogLine($"{DateTime.Now:HH:mm:ss.fff} history: call {c.Id} {e.Dir} {e.Uri} {e.Note ?? (e.Duration > 0 ? $"{e.Duration / 1000} s" : "")}".TrimEnd());
            Post(HistoryMessage());
        };
        LibraryLog.Line += WriteLog;
        // Whole SIP messages: to the log file, and to the page, whose debug log shows them under
        // each message's line when "Full SIP messages" is on.
        Phone.Trace += t => { LogLine(t); Post(new { type = "log", text = t, full = true }); };
        Phone.TxLostChanged += (c, lost) => Post(new { type = "media-health", id = c.Id, txLost = lost });
        Phone.Quality += (c, q) => Post(new { type = "quality", id = c.Id, q.Dir, q.Kind, q.LossPct, q.Lost, q.JitterMs, q.RttMs });
        Phone.DtmfReceived += (c, digit, via) => Post(new { type = "dtmf-in", id = c.Id, digit, via });
        Phone.TextReceived += (c, text) =>
        {
            // The log file only, and only how much: what they type stays out of the log.
            LogLine($"{DateTime.Now:HH:mm:ss.fff} real-time text in on call {c.Id}: {text.Length} characters");
            Post(new { type = "text", id = c.Id, text });
        };
        Phone.Details += (c, d) => Post(new
        {
            type = "details", id = c.Id, d.Direction, d.Account, d.Signalling, d.TheirPhone, d.CallId, d.TheirMedia,
            d.MediaEncrypted, d.SignallingEncrypted, d.Audio, d.Video, d.MediaSecurity,
        });
        // Diagnostics' Streams tab: each call's offers and answers as they change, and its RTP
        // packets each way once a second.
        Phone.StreamsChanged += (c, v) => { if (PageReady) Post(StreamsMessage(c, v)); };
        Phone.LateWire += (c, wire) => OnMainThread(() => SaveLateWire(c.Id, wire));
        Phone.StreamRates += rates => { if (PageReady) Post(new { type = "stream-rates", rates }); };
        Phone.VideoRefused += c => Post(new { type = "video-refused", id = c.Id });
        // Connection tests (docs/bandwidth-test.md): the test as it goes (four times a second, with
        // the windows since the last), its result, and notes (their phone can't do tests).
        Phone.PathTestProgress += (c, p) => { if (PageReady) Post(new { type = "pathtest", id = c.Id, number = c.TestCount, p.Phase, p.UpMode, p.UpKbps, p.DownMode, p.RttMs, p.Up, p.Down }); };
        Phone.PathTestDone += (c, s) => Post(new { type = "pathtest-result", id = c.Id, number = c.TestCount, summary = s });
        Phone.PathTestNote += (c, text) => Post(new { type = "pathtest-note", id = c.Id, text });
        Phone.MediaOffer += (c, sdp) => PostMedia(new { type = "media-offer", id = c.Id, sdp });
        // The app's own media (the iPhone's): the page draws the call without a connection of its own.
        Phone.MediaNative += (c, video) => PostMedia(new { type = "media-native", id = c.Id, video });
    }

    // ---- The app's part ----

    /// <summary>A message for the page, as JSON: the app passes it to its web view, from any thread.</summary>
    protected abstract void SendToPage(string json);

    /// <summary>A line for the app's log file, from any thread.</summary>
    protected abstract void LogLine(string text);

    /// <summary>Runs on the app's main thread, later.</summary>
    protected abstract void OnMainThread(Action action);

    /// <summary>A call has started ringing here (not one a plugin took): the app comes forward, if it can.</summary>
    protected virtual void IncomingCallRinging(Phone.Call call) { }

    /// <summary>
    /// A page message the shared host doesn't handle: the app's own (the desktop's network input,
    /// copy, save-png, open-url). Called on the thread the page's message came on.
    /// </summary>
    protected virtual Task OnHostMessageAsync(string type, JsonObject msg) => Task.CompletedTask;

    /// <summary>The page is ready (its "ready" message), after the shared host's notes: the app starts what waited for it.</summary>
    protected virtual void OnPageReady() { }

    /// <summary>Network input's state for the page (the desktop's NetInput.cs), or null where there's none.</summary>
    protected virtual object? NetInputState() => null;

    // ---- Starting, and the page's messages ----

    /// <summary>Registers the accounts: once the app has its web view and has navigated to the page.</summary>
    public void Start()
    {
        try
        {
            if (Accounts.LoadNote != null) WriteLog(Accounts.LoadNote);
            if (History.LoadNote != null) WriteLog(History.LoadNote);
            Phone.SetAccounts(Accounts.All);
        }
        catch (Exception ex)
        {
            WriteLog($"SIP start failed: {ex.Message}");
        }
    }

    /// <summary>
    /// "10.0.18-pre+aacda38…": the app's version (its assembly's) and the library's before the +,
    /// the commit (SourceLink's) after it, cut to 7. For the foot of Settings.
    /// </summary>
    public static object VersionInfo(Assembly app)
    {
        static string Informational(Assembly a) =>
            a.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
             .OfType<AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "";
        var lib = Informational(typeof(SIPSorcery.SIP.SIPTransport).Assembly).Split('+');
        var version = Informational(app).Split('+');
        var commit = version.Length > 1 ? version[1] : lib.Length > 1 ? lib[1] : "";
        return new { app = version[0], sipsorcery = lib[0], commit = commit.Length > 7 ? commit[..7] : commit };
    }

    /// <summary>A message from the page, as JSON (its <c>chrome.webview.postMessage</c>).</summary>
    public async Task OnPageMessage(string json)
    {
        var msg = JsonNode.Parse(json)!.AsObject();
        try
        {
            switch ((string?)msg["type"])
            {
                case "ready":
                    PageReady = true;
                    if (Phone.PortNote != null) WriteLog(Phone.PortNote);
                    WriteLog($"SIP listening on {Phone.ListeningOn}");
                    if (Phone.WebSocketAddress != null) WriteLog($"browser phones: connect to {Phone.WebSocketAddress} (from this PC, ws://localhost:{Settings.WsPort})");
                    Post(HistoryMessage());
                    PostState();
                    lock (_pendingMedia) { _pendingMedia.ForEach(Post); _pendingMedia.Clear(); }
                    foreach (var c in Phone.Calls) Post(StreamsMessage(c, Phone.StreamsOf(c)));
                    if (Contacts.LoadNote != null) WriteLog(Contacts.LoadNote);
                    if (Live.LoadNote != null) WriteLog(Live.LoadNote);
                    if (Network.LoadNote != null) WriteLog(Network.LoadNote);
                    Network.Start();
                    OnPageReady();
                    if (Plugins != null)
                    {
                        if (Plugins.LoadNote != null) WriteLog(Plugins.LoadNote);
                        Plugins.Start();
                    }
                    PostState();
                    PostContacts();
                    if (!string.IsNullOrWhiteSpace(Settings.Dial)) _ = DialAtStartAsync();
                    break;
                case "network-stun":
                    // Settings › Network: STUN on WebRTC calls, and its server.
                    Network.SetStun((bool?)msg["on"] ?? true, (string?)msg["server"]);
                    break;
                case "network-turn":
                    // Settings › Network: the relay (where the app has it). A new API token comes
                    // once, as it's typed (null keeps the saved one); it's never sent back.
                    Network.SetTurn((bool?)msg["on"] ?? false, (string?)msg["keyId"], (string?)msg["token"], (bool?)msg["relayOnly"] ?? false);
                    break;
                case "dnd":
                    // Do not disturb, the page's button: the page keeps the setting and sends it
                    // with every change, and once it's loaded.
                    Phone.DoNotDisturb = (bool?)msg["on"] ?? false;
                    WriteLog($"do not disturb {(!Phone.DoNotDisturb ? "off" : Plugins?.Takes(PluginProtocol.OfferReasons.Busy) == true ? "on: new calls go to a plugin, or are answered 486 Busy Here" : "on: new calls are answered 486 Busy Here")}");
                    break;
                case "log":
                    LogLine($"{DateTime.Now:HH:mm:ss.fff} page: {msg["text"]}");
                    break;
                case "dial":
                    // Call back from History says which account the call was on, if it's still
                    // there and enabled; otherwise the call goes from Call from's account.
                    var from = Accounts.Find((string?)msg["account"]) is { Enabled: true } back ? back.Id : Accounts.SelectedId;
                    // {test: true}: Test the connection (a connection test call), {relay: true} through the relay only.
                    Phone.Dial((string)msg["address"]!, (bool?)msg["video"] ?? false, from, ContactMedia.Parse((string?)msg["media"]),
                        test: (bool?)msg["test"] ?? false, relayOnly: (bool?)msg["relay"] ?? false);
                    break;
                case "pathtest-again":
                    Phone.TestAgain(Id(msg));
                    break;
                case "pathtest-stop":
                    Phone.StopTest(Id(msg));
                    break;
                case "pathtest-relay":
                    Phone.TestThroughRelay(Id(msg));
                    break;
                case "history-remove":
                    WriteLog($"history: removed {History.Remove(Ids(msg))} call(s)");
                    Post(HistoryMessage());
                    break;
                case "history-restore":
                    WriteLog($"history: restored {History.Restore(Ids(msg))} call(s)");
                    Post(HistoryMessage());
                    break;
                case "account-select":
                    Accounts.Select((string?)msg["id"]);
                    PostState();
                    break;
                case "account-save":
                    SaveAccount(msg["account"]!.AsObject());
                    break;
                case "account-enable":
                    if (Accounts.Find((string?)msg["id"]) is { } toggled)
                    {
                        toggled.Enabled = (bool?)msg["enabled"] ?? true;
                        Accounts.Save(toggled);
                        WriteLog($"{toggled.Label}: {(toggled.Enabled ? "enabled" : "disabled")}");
                        Phone.SetAccounts(Accounts.All);
                    }
                    break;
                case "account-remove":
                    Accounts.Remove((string)msg["id"]!);
                    Phone.SetAccounts(Accounts.All);
                    break;
                case "account-register":
                    Phone.Reregister((string)msg["id"]!);
                    break;
                case "add-video":
                    Phone.AddVideo(Id(msg));
                    break;
                case "text":
                    Phone.SendText(Id(msg), (string)msg["text"]!);
                    break;
                case "dtmf":
                    _ = Phone.SendDtmf(Id(msg), (string?)msg["digit"] ?? "");
                    break;
                case "add-text":
                    Phone.AddText(Id(msg));
                    break;
                case "answer":
                    await Phone.AnswerAsync(Id(msg));
                    break;
                case "decline":
                    Phone.Decline(Id(msg));
                    break;
                case "hangup":
                    Phone.Hangup(Id(msg));
                    break;
                case "hold":
                    Phone.Hold(Id(msg), (bool?)msg["hold"] ?? true, (bool?)msg["resumed"] ?? false);
                    break;
                case "transfer":
                    // To another of our calls (attended, {target}), or to an address (blind, {address, label?}).
                    if ((string?)msg["target"] is { Length: > 0 } target) await Phone.AttendedTransfer(Id(msg), target);
                    else await Phone.BlindTransfer(Id(msg), (string?)msg["address"] ?? "", (string?)msg["label"]);
                    break;
                case "transfer-dismiss":
                    Phone.DismissTransfer(Id(msg));
                    break;
                case "transfer-answer":
                    // Being transferred: Accept ({accept: true}) or Decline.
                    Phone.AnswerTransfer(Id(msg), (bool?)msg["accept"] ?? false);
                    break;
                case "transfer-cancel":
                    // Ours: stop and take the call back. Being transferred: stay with the transferor.
                    Phone.CancelTransfer(Id(msg));
                    break;
                case "transfer-leave":
                    // Our blind transfer, ringing: hang up and leave it to their phone.
                    Phone.LeaveTransfer(Id(msg));
                    break;
                case "diag-save":
                {
                    // A call's Call details, Streams and Call quality as it ended, for its history entry.
                    var callId = Id(msg);
                    var snapJson = msg["snapshot"]?.ToJsonString();
                    if (snapJson == null) break;
                    string? entryId;
                    lock (_diagPending)
                    {
                        if (!_diagEntry.TryGetValue(callId, out entryId))
                        {
                            _diagPending[callId] = snapJson;
                            if (_diagPending.Count > 16) _diagPending.Remove(_diagPending.Keys.First());
                        }
                    }
                    if (entryId != null) SaveDiagnostics(callId, entryId, snapJson);
                    break;
                }
                case "diag-get":
                {
                    var entryId = Id(msg);
                    string? saved = null;
                    try { saved = History.ReadDiagnostics(entryId); } catch (Exception ex) { WriteLog($"history: couldn't read the diagnostics: {ex.Message}"); }
                    Post(new { type = "diag-snapshot", id = entryId, snapshot = saved == null ? null : JsonNode.Parse(saved) });
                    break;
                }
                case "loss":
                    Phone.SetLoss((int?)msg["audio"] ?? 0, (int?)msg["video"] ?? 0);
                    break;
                case "contact-save":
                    // account: the SIP account to call them from (its id), or none for Call from's;
                    // media: what to offer them (ContactMedia), or none to work it out.
                    Contacts.Save((string?)msg["name"] ?? "", (string)msg["uri"]!, (string?)msg["account"], (string?)msg["media"]);
                    PostContacts();
                    break;
                case "contact-remove":
                    Contacts.Remove((string)msg["uri"]!);
                    PostContacts();
                    break;
                case "media-answer":
                    Phone.SetPageAnswer(Id(msg), (string)msg["sdp"]!);
                    break;
                case "live-start":
                    await GoLive(Id(msg), (string?)msg["url"] ?? "", (string?)msg["token"], (string)msg["sdp"]!);
                    break;
                // Plugins (PluginHost.cs), from Settings: on or off, which calls go to one, your
                // answer to a plugin asking to answer calls, and forgetting one.
                case "plugins":
                    Plugins?.SetOn((bool?)msg["on"] ?? false);
                    break;
                case "plugin-rules":
                    if (Plugins != null) Plugins.SetRules((int?)msg["ringSeconds"] ?? Plugins.RingSeconds, (bool?)msg["whenBusy"] ?? Plugins.AnswerWhenBusy);
                    break;
                case "plugin-decide":
                    Plugins?.Decide((int?)msg["link"] ?? 0, (bool?)msg["allow"] ?? false);
                    break;
                case "plugin-forget":
                    Plugins?.Forget((string?)msg["name"] ?? "");
                    break;
                // A call: send it, ringing, to the plugin; or take it over from the plugin on it.
                case "plugin-send":
                    await Phone.SendToPluginAsync(Id(msg), PluginProtocol.OfferReasons.Sent);
                    break;
                case "take-over":
                    await Phone.TakeOverAsync(Id(msg));
                    break;
                case "live-stop":
                    await Live.StopAsync(Id(msg));
                    WriteLog($"call {Id(msg)}: live broadcast stopped");
                    break;
                case { } other:
                    await OnHostMessageAsync(other, msg);
                    break;
            }
        }
        catch (Exception ex)
        {
            WriteLog($"{msg["type"]} failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The app was asked to dial (launched again with <c>--dial</c>): placed now, or by the page's
    /// ready message if it isn't there yet, as the app's own <c>--dial</c> is.
    /// </summary>
    public void DialFromLaunch(string address, bool video)
    {
        WriteLog($"launched again to dial {address}");
        if (PageReady) Phone.Dial(address, video, Accounts.SelectedId);
        else
        {
            Settings.Dial = address;
            Settings.VideoCall = video;
        }
    }

    /// <summary>
    /// Adds or updates an account from the Manage accounts form. An empty password keeps the
    /// saved one. The page gets account-saved (with the id, for a new one) or account-error.
    /// </summary>
    private void SaveAccount(JsonObject a)
    {
        var id = (string?)a["id"];
        var existing = string.IsNullOrEmpty(id) ? null : Accounts.Find(id);
        var account = new SipAccount
        {
            Id = existing?.Id ?? "",
            Name = ((string?)a["name"] ?? "").Trim(),
            DisplayName = NullIfBlank((string?)a["displayName"]),
            Username = ((string?)a["username"] ?? "").Trim(),
            Server = ((string?)a["server"] ?? "").Trim(),
            Transport = ((string?)a["transport"] ?? SipAccount.DefaultTransport).Trim().ToLowerInvariant(),
            AuthUsername = NullIfBlank((string?)a["authUsername"]),
            Password = (string?)a["password"] ?? "",
            Register = (bool?)a["register"] ?? true,
            Expiry = Math.Clamp((int?)a["expiry"] ?? 300, 60, 7200),
            Hold = ((string?)a["hold"] ?? SipAccount.DefaultHold).Trim().ToLowerInvariant(),
            Enabled = existing?.Enabled ?? true,
        };
        var missing = new[] { ("username", account.Username), ("server", account.Server) }.Where(f => f.Item2.Length == 0).Select(f => f.Item1).ToList();
        if (missing.Count > 0)
        {
            Post(new { type = "account-error", text = $"Fill in the {string.Join(" and ", missing)}." });
            return;
        }
        if (account.Server.Contains(' ') || account.Username.Contains(' '))
        {
            Post(new { type = "account-error", text = "The username and server can't contain spaces." });
            return;
        }
        if (!SipAccount.Transports.Contains(account.Transport))
        {
            Post(new { type = "account-error", text = $"The transport has to be one of {string.Join(", ", SipAccount.Transports.Select(t => t.ToUpperInvariant()))}." });
            return;
        }
        if (!SipAccount.HoldModes.Contains(account.Hold)) account.Hold = SipAccount.DefaultHold;
        // A server typed as sip:host;transport=tcp says which transport it means.
        account.TakeTransportFromServer();
        var saved = Accounts.Save(account);
        WriteLog($"{saved.Label}: account {(existing == null ? "added" : "saved")}");
        Phone.SetAccounts(Accounts.All);
        Post(new { type = "account-saved", id = saved.Id });
        PostState();
    }

    /// <summary>
    /// Go live on a call: the page's offer to the WHIP endpoint, and its answer (live-answer) or
    /// why not (live-failed) back to the page.
    /// </summary>
    private async Task GoLive(string id, string url, string? token, string sdp)
    {
        try
        {
            var answer = await Live.StartAsync(id, url, token, sdp);
            WriteLog($"call {id}: live to {url}");
            Post(new { type = "live-answer", id, sdp = answer });
            PostState();   // the endpoint's saved now
        }
        catch (Exception ex)
        {
            WriteLog($"call {id}: going live to {url} failed: {ex.Message}");
            Post(new { type = "live-failed", id, text = ex.Message });
        }
    }

    /// <summary>The call a page message is about.</summary>
    protected static string Id(JsonObject msg) => (string?)msg["id"] ?? "";

    /// <summary>A history message's entry ids.</summary>
    private static IEnumerable<string> Ids(JsonObject msg) =>
        msg["ids"]?.AsArray().Select(n => (string?)n).OfType<string>().ToList() ?? new List<string>();

    private void SaveDiagnostics(string callId, string entryId, string json)
    {
        try
        {
            if (!History.SaveDiagnostics(entryId, json)) return;
            WriteLog($"history: call {callId}'s diagnostics saved ({json.Length / 1024} KB)");
            Post(HistoryMessage());
            // The page links to them from Diagnostics, as the call's just ended.
            Post(new { type = "diag-saved", id = callId, entry = entryId });
        }
        catch (Exception ex) { WriteLog($"history: couldn't save call {callId}'s diagnostics: {ex.Message}"); }
    }

    /// <summary>
    /// The SIP that came after a call ended (a BYE going again to a phone that's gone), into its saved
    /// diagnostics: the page took them as it ended, so they'd stop short of it.
    /// </summary>
    private void SaveLateWire(string callId, IReadOnlyList<StreamLog.Wire> wire)
    {
        try
        {
            string? entryId, pending;
            lock (_diagPending) { _diagEntry.TryGetValue(callId, out entryId); _diagPending.TryGetValue(callId, out pending); }
            var json = pending ?? (entryId != null ? History.ReadDiagnostics(entryId) : null);
            if (json == null || JsonNode.Parse(json) is not JsonObject snap || snap["streams"] is not JsonObject streams) return;
            streams["wire"] = JsonSerializer.SerializeToNode(WireOf(wire), JsonOpts);
            var patched = snap.ToJsonString();
            if (pending != null) lock (_diagPending) _diagPending[callId] = patched;
            else if (entryId != null && History.SaveDiagnostics(entryId, patched))
                WriteLog($"history: call {callId}'s SIP ladder: {wire.Count} messages, with those after it ended");
        }
        catch (Exception ex) { WriteLog($"history: couldn't add call {callId}'s late SIP: {ex.Message}"); }
    }

    private static object WireOf(IEnumerable<StreamLog.Wire> wire) =>
        wire.Select(w => new { at = PageTime(w.At), w.Out, w.Local, w.Remote, w.CallId, w.CSeq, w.CSeqMethod, w.Label, w.Uri, w.From, w.Response, w.Attempt, w.Text }).ToList();

    /// <summary>Every past call, newest first, with the cap so the page can say when old ones go.</summary>
    private object HistoryMessage() => new { type = "history", entries = History.All, max = CallHistory.MaxEntries };

    /// <summary>--dial (testing): places its call, and remembers it for --dial-count.</summary>
    // --dial: once the relay's passwords are in, while they're being fetched (5 s at most), so a
    // test of the relay doesn't race them.
    private async Task DialAtStartAsync()
    {
        for (int i = 0; i < 50 && Network.Fetching; i++) await Task.Delay(100);
        DialAtStart();
    }

    private void DialAtStart() => _dialCallId = Phone.Dial(Settings.Dial!, Settings.VideoCall, Accounts.SelectedId)?.Id;

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>A line for the log file and the page's debug log, from any thread.</summary>
    public void WriteLog(string line)
    {
        var text = $"{DateTime.Now:HH:mm:ss.fff} {line}";
        LogLine(text);
        Post(new { type = "log", text });
    }

    /// <summary>Sends the page the state again (every call, the accounts, and so on).</summary>
    public void PostState() => Post(StateMessage());

    private object StateMessage()
    {
        var selected = Accounts.Selected;
        var (registration, registrationDetail) = Phone.RegistrationOf(selected?.Id);
        // Our name, for the placeholder the page sends while the camera is off: the call's
        // account's, else the one calls go out from.
        var calls = Phone.Calls;
        var me = calls.LastOrDefault(c => c.Live && c.Account != null)?.Account ?? selected;
        var regs = Phone.Registrations.ToDictionary(r => r.Account.Id);
        return new
        {
            type = "state",
            // Every call, oldest first: calling, ringing, connected, or ended (for a few seconds).
            calls = calls.Select(c => new
            {
                id = c.Id,
                // "agent" while a plugin has it (answering it, or on it), until you take it over.
                call = c.Agent != null && c.Live ? "agent" : c.State.ToString().ToLowerInvariant(),
                remote = c.Remote,
                // The call's account, or null for a direct call: the page shows the address short
                // with an account (the user part on its domain) and in full without.
                account = c.Account?.Aor,
                reason = c.EndReason,
                outgoing = c.Outgoing,
                // A call to yourself: the other leg's id. Switching to or resuming one doesn't hold the other.
                pair = Phone.SelfCallPartner(c),
                incomingVideo = c.IncomingVideo,
                held = c.Held,
                heldByThem = c.HeldByThem,
                // A hold or resume re-INVITE is out (the page shows "Holding…" or "Resuming…").
                holdBusy = c.HoldBusy,
                // How it's held: "music" (sent by the page, nothing signalled) or "sip" (a re-INVITE).
                holdMode = c.HoldMode,
                // Our name on this call (its account's), for the camera-off placeholder and hold card.
                me = c.Account is { } ca ? (string.IsNullOrWhiteSpace(ca.DisplayName) ? ca.Username : ca.DisplayName) : null,
                // Real-time text on the call: off, adding, on, refused or disabled.
                text = c.TextState,
                // A transfer on the call, ours or theirs: { role: out | in | replace, target, by,
                // attended, partner, status: asking | calling | done | failed, detail (in words) }.
                transfer = c.Transfer is { } t ? new { t.Role, t.Target, t.By, t.Attended, partner = t.PartnerId, t.Referred, t.Status, t.Detail, t.Reason, t.Rang, t.TransferorGone, t.CanCancel, t.CanLeave, t.CanAnswer } : null,
                // A plugin has the call (PluginHost.cs): its name, what it says is happening, and
                // the conversation's last lines. The page shows the call as "agent", not ringing
                // or connected: no ring, and none of your media on it until you take it over.
                agent = c.Live ? c.Agent : null,
                agentStatus = c.Agent != null ? c.AgentStatus : null,
                agentLines = c.Agent != null ? c.AgentLines.TakeLast(4).Select(l => new { speaker = l.Speaker, text = l.Text }).ToList() : null,
                // A connection test call: which test (Test again makes the next), whether one's
                // running, the last one's result, and whether it went through the relay only.
                // WebRTC: Test through the relay needs ICE.
                test = c.Test,
                testCount = c.TestCount,
                testing = c.Testing,
                testRelay = c.TestRelayOnly,
                pathResult = c.PathResult,
                webRtc = c.WebRtc,
            }).ToList(),
            maxCalls = Phone.MaxCalls,
            // This host can transfer calls (the web softphone's doesn't, and the page hides Transfer).
            canTransfer = true,
            // Go live: the endpoint last used, and whether it has a saved token (kept here).
            live = new { url = Live.SavedUrl, hasToken = Live.HasSavedToken },
            // Network input (the desktop's NetInput.cs): on, where publishers post and with what
            // key, why it isn't listening, and the publisher sending now. Null where there's none.
            netInput = NetInputState(),
            // Settings › Network: STUN on WebRTC calls (stunError: why the last server typed wasn't
            // taken), and the TURN relay where the app has it (the desktop's; null elsewhere): its
            // key's ID, whether an API token is saved (never the token), Always relay (forced: by
            // --relay-only), and how it stands (status, tone ok or bad).
            network = new
            {
                stun = Network.Stun, stunServer = Network.StunServer, stunError = Network.StunError,
                turn = !Network.CanRelay ? null : new
                {
                    on = Network.Turn, keyId = Network.TurnKeyId, hasToken = Network.HasTurnToken,
                    relayOnly = Network.RelayOnly, forced = Network.RelayOnlyForced,
                    status = Network.TurnStatus, tone = Network.TurnTone,
                },
            },
            // Plugins (PluginHost.cs): on, which calls go to one, the pipe, why it isn't open,
            // the plugin calls would go to now, those connected (asking, or allowed), and the
            // names allowed. Null where there are none.
            plugins = Plugins is not { } plugins ? null : new
            {
                on = plugins.On, ringSeconds = plugins.RingSeconds, whenBusy = plugins.AnswerWhenBusy,
                pipe = plugins.PipeName, error = plugins.Error, answerer = plugins.Answerer,
                connected = plugins.Links.Where(l => l.State != "hello").Select(l => new { id = l.Id, name = l.Name, description = l.Description, state = l.State }).ToList(),
                allowed = plugins.Allowed,
            },
            // The account calls go out from (Call from), and its registration.
            registration = selected == null ? "none" : registration,
            registrationDetail,
            account = selected?.Aor,
            // What the header copies for others to call us on: the account's address, or with no
            // account, this device's address and SIP port.
            address = selected != null ? $"sip:{selected.Aor}" : Phone.DirectAddress,
            // This device's own address and SIP port, for direct calls (the note on Manage accounts).
            localAddress = Phone.DirectAddress,
            me = me == null ? null : string.IsNullOrWhiteSpace(me.DisplayName) ? me.Username : me.DisplayName,
            // Every account, for Call from and Manage accounts (the web softphone sends none, and
            // shows neither). Passwords stay here: the page only learns whether there is one.
            accountId = selected?.Id,
            accounts = Accounts.All.Select(a => new
            {
                a.Id, name = a.Label, a.DisplayName, a.Username, a.Server, a.Transport, a.AuthUsername, hasPassword = a.Password.Length > 0,
                a.Register, a.Expiry, a.Enabled, a.Hold,
                reg = regs.TryGetValue(a.Id, out var r) ? r.State : "off",
                regDetail = regs.TryGetValue(a.Id, out var rd) ? rd.Detail : null,
            }).ToList(),
            videoAllowed = Settings.OfferVideo,
            lossAudio = Phone.AudioLossPercent,
            lossVideo = Phone.VideoLossPercent,
        };
    }

    private void PostContacts() => Post(new { type = "contacts", contacts = Contacts.All });

    // Times as the page's clock has them (ms since 1970), so it can place them on its timeline.
    private static long PageTime(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();

    private static object StreamsMessage(Phone.Call c, StreamLog.View v) => new
    {
        type = "streams",
        id = c.Id,
        exchanges = v.Exchanges.Select(x => new
        {
            x.N, at = PageTime(x.At), x.ByUs, x.Label, x.OfferMsg, x.AnswerMsg, x.Status, x.Ok, x.Pending, x.Session, x.Offer, x.Answer, x.AnswerMs,
        }),
        v.Streams,
        notes = v.Notes.Select(n => new { at = PageTime(n.At), n.Text, n.Level }),
        sip = v.Sip.Select(s => new { at = PageTime(s.At), s.Out, s.Text, s.CSeq }),
        events = v.Events.Select(e => new { at = PageTime(e.At), e.Layer, e.Text, e.Level }),
        facts = v.Facts,
        // The SIP ladder tab's (sipladder.js): every message of the call, whole.
        wire = WireOf(v.Wire),
        // Keypad tones each way, for the Streams tab's timeline (streams.js).
        tones = v.Tones.Select(t => new { at = PageTime(t.At), t.Out, t.Digit, t.Via, t.Held }),
    };

    /// <summary>A message for the page, from any thread: serialised here, passed on by the app.</summary>
    public void Post(object message) => SendToPage(JsonSerializer.Serialize(message, JsonOpts));

    /// <summary>A call's media starting: to the page, or held until it's ready (a call auto-answered as the app starts).</summary>
    private void PostMedia(object message)
    {
        if (PageReady) Post(message);
        else lock (_pendingMedia) _pendingMedia.Add(message);
    }

    /// <summary>
    /// Ends the calls and lets go of the stores and plugins. The library goes on logging from its
    /// own threads after this (TCP and TLS connections dropping as the process ends), so the log
    /// stops being taken from it first; the app closes its log file after this.
    /// </summary>
    public virtual void Dispose()
    {
        Phone.Dispose();
        Network.Dispose();
        Live.Dispose();
        Plugins?.Dispose();
        try { History.DropRemovedDiagnostics(); } catch (Exception ex) { WriteLog($"history: {ex.Message}"); }
        LibraryLog.Line -= WriteLog;
        GC.SuppressFinalize(this);
    }
}
