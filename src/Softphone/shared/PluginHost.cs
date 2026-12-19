using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using SIPSorcery.Softphone.Plugins;
using M = SIPSorcery.Softphone.Plugins.PluginProtocol.Messages;

namespace SIPSorcery.Softphone;

/// <summary>
/// Plugins: programs on this PC that answer calls for you (an answering machine, an AI
/// receptionist). See PLUGINS.md.
///
/// A plugin is a process of its own that connects here, over a named pipe
/// (<see cref="PluginProtocol.PipeName"/>), rather than one the app starts: the app is a Store
/// package, which shouldn't run programs it didn't ship, and a plugin someone writes is easiest
/// to run and debug as their own program. The pipe takes the same Windows user only. Plugins are
/// off until turned on in Settings, and the first time a plugin of a given name connects, you're
/// asked there whether it may answer calls; the answer is kept, per profile, with the rules for
/// which calls go to one (<see cref="RingSeconds"/>, <see cref="AnswerWhenBusy"/>).
///
/// The app offers a call that's still ringing to the plugins allowed, oldest connection first,
/// each with <see cref="PluginProtocol.OfferTimeout"/> to take it; the first that does gets it
/// (<see cref="PluginCallLink"/>), and <see cref="Phone"/> answers it with the call's audio going
/// to and from the plugin as PCM, and its video, if the plugin sends some, as encoded frames
/// (<see cref="PluginMedia"/>).
/// </summary>
public sealed class PluginHost : IDisposable
{
    public const int DefaultRingSeconds = 20;
    /// <summary>How long a plugin has to say hello once connected.</summary>
    private static readonly TimeSpan HelloWithin = TimeSpan.FromSeconds(10);
    private const int MaxNameLength = 60;

    private sealed class FileModel
    {
        public bool On { get; set; }
        public int RingSeconds { get; set; } = DefaultRingSeconds;
        public bool AnswerWhenBusy { get; set; }
        public List<string> Allowed { get; set; } = [];
        public List<string> Denied { get; set; } = [];
    }

    /// <summary>A plugin connected now.</summary>
    public sealed class Link
    {
        internal Link(int id, PluginFrameStream frames) { Id = id; Frames = frames; }
        public int Id { get; }
        /// <summary>What it calls itself (in its hello), or empty before that.</summary>
        public string Name { get; internal set; } = "";
        public string? Description { get; internal set; }
        /// <summary>"hello" (not said who it is yet), "waiting" (for your answer in Settings), "allowed".</summary>
        public string State { get; internal set; } = "hello";
        public DateTime Since { get; } = DateTime.Now;
        internal readonly PluginFrameStream Frames;
        /// <summary>Calls offered, waiting for an answer: null to pass, else the video codecs it sends (empty: none).</summary>
        internal readonly ConcurrentDictionary<int, TaskCompletionSource<IReadOnlyList<string>?>> Offers = new();
        internal readonly ConcurrentDictionary<int, PluginCallLink> Calls = new();
        internal readonly CancellationTokenSource Closing = new();
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly object _lock = new();
    private readonly List<Link> _links = [];
    private readonly string _path;
    private readonly bool _save;        // false while a testing switch has set it up: nothing's written
    private readonly bool _allowAll;    // --plugins (testing): every plugin is allowed without asking
    private FileModel _file = new();
    private CancellationTokenSource? _listening;
    private int _nextLink;

    public PluginHost(string profile, int? testRingSeconds)
    {
        PipeName = PluginProtocol.PipeName(profile);
        var dir = AppData.Directory;
        _path = Path.Combine(dir, $"plugins-{profile}.json");
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<FileModel>(File.ReadAllText(_path), JsonOpts) is { } f) _file = f;
        }
        catch (Exception ex)
        {
            LoadNote = $"plugins: couldn't read {Path.GetFileName(_path)} ({ex.Message}); they start off";
        }
        if (testRingSeconds != null)
        {
            // --plugins <seconds>: on for this run, calls unanswered that long go to a plugin, any
            // plugin is allowed, and nothing is saved.
            _save = false;
            _allowAll = true;
            _file = new FileModel { On = true, RingSeconds = testRingSeconds.Value };
        }
        else _save = true;
    }

    /// <summary>Turned on in Settings: the pipe is open for plugins.</summary>
    public bool On => _file.On;
    /// <summary>How long a call rings unanswered before it's offered to a plugin; 0 for never.</summary>
    public int RingSeconds => _file.RingSeconds;
    /// <summary>Under Do not disturb, a call goes to a plugin rather than getting busy.</summary>
    public bool AnswerWhenBusy => _file.AnswerWhenBusy;
    /// <summary>The pipe plugins connect to.</summary>
    public string PipeName { get; }
    /// <summary>Why the pipe isn't open, while it's on but couldn't be.</summary>
    public string? Error { get; private set; }
    /// <summary>A note for the log if the file couldn't be read.</summary>
    public string? LoadNote { get; }
    /// <summary>The names of the plugins allowed to answer calls (connected or not).</summary>
    public IReadOnlyList<string> Allowed { get { lock (_lock) return _file.Allowed.ToList(); } }
    /// <summary>The plugins connected now, oldest first.</summary>
    public IReadOnlyList<Link> Links { get { lock (_lock) return _links.ToList(); } }

    /// <summary>The plugin a call would go to now (the first connected and allowed), or null.</summary>
    public string? Answerer { get { lock (_lock) return On ? _links.FirstOrDefault(l => l.State == "allowed")?.Name : null; } }

    /// <summary>Something Settings shows has changed.</summary>
    public event Action? Changed;
    public event Action<string>? Log;

    /// <summary>Whether a call would go to a plugin for this reason (see <see cref="PluginProtocol.OfferReasons"/>).</summary>
    public bool Takes(string reason) => Answerer != null && reason switch
    {
        PluginProtocol.OfferReasons.Unanswered => RingSeconds > 0,
        PluginProtocol.OfferReasons.Busy => AnswerWhenBusy,
        _ => true,
    };

    /// <summary>Opens the pipe, if plugins are on. Once the page is there to show them.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (!On || _listening != null) return;
            _listening = new CancellationTokenSource();
            Error = null;
            _ = Listen(_listening.Token);
        }
        Log?.Invoke($"plugins: listening on \\\\.\\pipe\\{PipeName}");
    }

    public void SetOn(bool on)
    {
        if (on == On) return;
        _file.On = on;
        Save();
        if (on) Start();
        else
        {
            CancellationTokenSource? listening;
            List<Link> links;
            lock (_lock)
            {
                listening = _listening;
                _listening = null;
                links = _links.ToList();
            }
            listening?.Cancel();
            foreach (var l in links) Drop(l, "Plugins were turned off in the softphone's Settings.");
            Log?.Invoke("plugins: off");
        }
        Changed?.Invoke();
    }

    /// <summary>Which calls go to a plugin: unanswered for <paramref name="ringSeconds"/> (0: never), and under Do not disturb.</summary>
    public void SetRules(int ringSeconds, bool answerWhenBusy)
    {
        _file.RingSeconds = Math.Clamp(ringSeconds, 0, 300);
        _file.AnswerWhenBusy = answerWhenBusy;
        Save();
        Log?.Invoke($"plugins: calls unanswered {(RingSeconds > 0 ? $"after {RingSeconds} s" : "never")} go to a plugin{(AnswerWhenBusy ? ", and calls under Do not disturb" : "")}");
        Changed?.Invoke();
    }

    /// <summary>Your answer in Settings to a plugin waiting: it may answer calls, or not (it's disconnected, and turned away if it comes back).</summary>
    public void Decide(int linkId, bool allow)
    {
        Link? link;
        lock (_lock)
        {
            link = _links.FirstOrDefault(l => l.Id == linkId);
            if (link == null || link.State != "waiting") return;
            _file.Allowed.RemoveAll(n => n.Equals(link.Name, StringComparison.OrdinalIgnoreCase));
            _file.Denied.RemoveAll(n => n.Equals(link.Name, StringComparison.OrdinalIgnoreCase));
            (allow ? _file.Allowed : _file.Denied).Add(link.Name);
            if (allow) link.State = "allowed";
        }
        Save();
        Log?.Invoke($"plugins: {link.Name} {(allow ? "may answer calls" : "turned away")}");
        if (allow) link.Frames.Send(new { type = M.Approved });
        else Drop(link, "You didn't allow this plugin in the softphone's Settings.");
        Changed?.Invoke();
    }

    /// <summary>Forgets a plugin's name, allowed or turned away: if it's connected it's disconnected, and asked about again when it next connects.</summary>
    public void Forget(string name)
    {
        List<Link> links;
        lock (_lock)
        {
            _file.Allowed.RemoveAll(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            _file.Denied.RemoveAll(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            links = _links.Where(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        Save();
        foreach (var l in links) Drop(l, "You removed this plugin in the softphone's Settings.");
        Log?.Invoke($"plugins: forgot {name}");
        Changed?.Invoke();
    }

    /// <summary>
    /// Offers a ringing call to the plugins allowed, one at a time, oldest connection first.
    /// Returns the one that took it, or null if none did (or none is there). <paramref name="video"/>:
    /// the caller offered video we'd take, so the plugin may answer with video.
    /// </summary>
    public async Task<PluginCallLink?> OfferAsync(int callId, string from, string? name, string? to, string? account, string reason, bool video = false)
    {
        foreach (var link in Links.Where(l => l.State == "allowed"))
        {
            var answer = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
            link.Offers[callId] = answer;
            link.Frames.Send(new { type = M.CallOffer, id = callId, from, name, to, account, reason, video });
            var done = await Task.WhenAny(answer.Task, Task.Delay(PluginProtocol.OfferTimeout)).ConfigureAwait(false);
            link.Offers.TryRemove(callId, out _);
            if (done == answer.Task && answer.Task.Result is { } codecs && !link.Frames.IsClosed)
            {
                var call = new PluginCallLink(link, callId, video ? codecs : []);
                link.Calls[callId] = call;
                Log?.Invoke($"plugins: {link.Name} took call {callId} ({reason}{(call.VideoCodecs.Count > 0 ? $", with video: {string.Join(" ", call.VideoCodecs)}" : "")})");
                return call;
            }
            Log?.Invoke($"plugins: {link.Name} {(done == answer.Task ? "passed on" : "didn't answer in time for")} call {callId}");
        }
        return null;
    }

    private async Task Listen(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception ex)
            {
                Error = $"Couldn't open the plugin pipe: {ex.Message}";
                Log?.Invoke($"plugins: {Error}");
                Changed?.Invoke();
                return;
            }
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                continue;
            }
            _ = Task.Run(() => RunLink(pipe));
        }
    }

    private async Task RunLink(NamedPipeServerStream pipe)
    {
        var link = new Link(Interlocked.Increment(ref _nextLink), new PluginFrameStream(pipe));
        lock (_lock) _links.Add(link);
        Log?.Invoke($"plugins: a plugin connected (link {link.Id})");
        using var helloTimer = new CancellationTokenSource(HelloWithin);
        try
        {
            while (!link.Closing.IsCancellationRequested)
            {
                PluginFrame? frame;
                if (link.State == "hello")
                {
                    using var both = CancellationTokenSource.CreateLinkedTokenSource(helloTimer.Token, link.Closing.Token);
                    frame = await link.Frames.ReadAsync(both.Token).ConfigureAwait(false);
                }
                else frame = await link.Frames.ReadAsync(link.Closing.Token).ConfigureAwait(false);
                if (frame is not { } f) break;
                if (f.Kind == PluginProtocol.AudioFrame)
                {
                    if (PluginProtocol.TryReadAudio(f.Body, out int id, out int rate, out var pcm) && link.Calls.TryGetValue(id, out var call)) call.RaiseAudio(pcm, rate);
                }
                else if (f.Kind == PluginProtocol.VideoFrame)
                {
                    if (PluginProtocol.TryReadVideo(f.Body, out int id, out uint ts, out var video) && link.Calls.TryGetValue(id, out var call)) call.RaiseVideo(ts, video);
                }
                else if (f.Json is { } msg) OnMessage(link, msg);
                else if (link.State == "hello") break;   // not this protocol
            }
        }
        catch (OperationCanceledException) when (helloTimer.IsCancellationRequested && link.State == "hello")
        {
            Log?.Invoke($"plugins: link {link.Id} said nothing in {HelloWithin.TotalSeconds:0} s: disconnected");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
        {
            if (ex is InvalidDataException) Log?.Invoke($"plugins: {Who(link)}: {ex.Message}");
        }
        lock (_lock) _links.Remove(link);
        foreach (var offer in link.Offers.Values) offer.TrySetResult(null);
        foreach (var call in link.Calls.Values) call.RaiseGone();
        link.Calls.Clear();
        await link.Frames.DisposeAsync().ConfigureAwait(false);
        Log?.Invoke($"plugins: {Who(link)} disconnected");
        Changed?.Invoke();
    }

    private static string Who(Link l) => l.Name.Length > 0 ? l.Name : $"link {l.Id}";

    private void OnMessage(Link link, JsonObject msg)
    {
        string? type = (string?)msg["type"];
        int id = msg["id"] is JsonValue v && v.TryGetValue(out int n) ? n : 0;
        if (link.State == "hello")
        {
            if (type != M.Hello) { Drop(link, "Say hello first."); return; }
            Hello(link, msg);
            return;
        }
        PluginCallLink? call = id != 0 && link.Calls.TryGetValue(id, out var c) ? c : null;
        switch (type)
        {
            case M.CallAccept:
                // The video codecs it sends, if it sends video: the ones we know, in its order.
                var codecs = msg["videoCodecs"] is JsonArray list ? PluginProtocol.VideoCodecs.Known(list.Select(n => n is JsonValue jv && jv.TryGetValue(out string? name) ? name : null)) : [];
                if (link.Offers.TryGetValue(id, out var accepted)) accepted.TrySetResult(codecs);
                break;
            case M.CallPass:
                if (link.Offers.TryGetValue(id, out var passed)) passed.TrySetResult(null);
                break;
            case M.CallKeyframe:
                call?.RaiseKeyframeAsked();
                break;
            case M.CallHangup:
                call?.RaiseHangup();
                break;
            case M.CallStatus:
                call?.RaiseStatus(Short((string?)msg["text"], 120));
                break;
            case M.CallTranscript:
                call?.RaiseTranscript((string?)msg["speaker"] == "agent" ? "agent" : "caller", Short((string?)msg["text"], 500));
                break;
            case M.CallNotes:
                call?.RaiseNotes(Short((string?)msg["text"], 500));
                break;
            case M.Log:
                Log?.Invoke($"plugin {link.Name}: {Short((string?)msg["text"], 1000)}");
                break;
        }
    }

    private static string Short(string? text, int max)
    {
        text = (text ?? "").Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }

    private void Hello(Link link, JsonObject msg)
    {
        string name = Short((string?)msg["name"], MaxNameLength);
        int protocol = (int?)msg["protocol"] ?? 0;
        if (name.Length == 0) { Drop(link, "A plugin needs a name."); return; }
        if (protocol < 1) { Drop(link, $"This softphone speaks plugin protocol {PluginProtocol.Version}."); return; }
        bool allowed, denied;
        lock (_lock)
        {
            link.Name = name;
            link.Description = Short((string?)msg["description"], 200) is { Length: > 0 } d ? d : null;
            allowed = _allowAll || _file.Allowed.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            denied = !allowed && _file.Denied.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            link.State = allowed ? "allowed" : "waiting";
        }
        if (denied) { Drop(link, "You didn't allow this plugin in the softphone's Settings. Remove it from the list there to be asked again."); return; }
        link.Frames.Send(new { type = M.Welcome, protocol = PluginProtocol.Version, approved = allowed });
        Log?.Invoke($"plugins: {name} connected{(allowed ? "" : ": waiting for you to allow it in Settings")}");
        Changed?.Invoke();
    }

    /// <summary>Turns a plugin away: tells it why, and closes its connection.</summary>
    private void Drop(Link link, string reason)
    {
        link.Frames.Send(new { type = M.Denied, reason });
        // A moment for the message to go before the pipe closes under it.
        _ = Task.Delay(200).ContinueWith(_ => link.Closing.Cancel());
    }

    private void Save()
    {
        if (!_save) return;
        try
        {
            FileModel copy;
            lock (_lock) copy = new FileModel { On = _file.On, RingSeconds = _file.RingSeconds, AnswerWhenBusy = _file.AnswerWhenBusy, Allowed = _file.Allowed.ToList(), Denied = _file.Denied.ToList() };
            File.WriteAllText(_path, JsonSerializer.Serialize(copy, JsonOpts));
        }
        catch (Exception ex)
        {
            Log?.Invoke($"plugins: couldn't save {Path.GetFileName(_path)}: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _listening?.Cancel();
        foreach (var l in Links) l.Closing.Cancel();
    }
}

/// <summary>
/// One call a plugin took: what goes to it (start, audio, video, keys, keyframe requests, end) and
/// what comes from it (audio, video, keyframe requests, hang up, status, transcript, notes).
/// <see cref="Gone"/>: the plugin disconnected.
/// </summary>
public sealed class PluginCallLink
{
    private readonly PluginHost.Link _link;
    private int _ended;

    internal PluginCallLink(PluginHost.Link link, int callId, IReadOnlyList<string> videoCodecs)
    {
        _link = link;
        CallId = callId;
        VideoCodecs = videoCodecs;
    }

    /// <summary>The plugin's name.</summary>
    public string Name => _link.Name;
    public int CallId { get; }
    /// <summary>The video codecs the plugin sends on this call, best first; empty if it's audio only.</summary>
    public IReadOnlyList<string> VideoCodecs { get; }

    public event Action<short[], int>? Audio;
    /// <summary>One of the plugin's encoded video frames, and its timestamp on the plugin's own 90 kHz clock.</summary>
    public event Action<uint, byte[]>? Video;
    /// <summary>The plugin wants a keyframe of the caller's video.</summary>
    public event Action? KeyframeAsked;
    public event Action? HangupAsked;
    public event Action<string>? Status;
    public event Action<string, string>? Transcript;
    public event Action<string>? Notes;
    public event Action? Gone;

    /// <summary>The call's answered: audio flows at <paramref name="sampleRate"/>, and video in <paramref name="videoCodec"/> if it isn't null.</summary>
    public void Start(int sampleRate, string codec, string? videoCodec) => _link.Frames.Send(new { type = M.CallStart, id = CallId, sampleRate, codec, videoCodec });

    /// <summary>The caller's audio, at the call's rate. False if the plugin is behind and it was dropped.</summary>
    public bool SendAudio(short[] pcm, int sampleRate) => _ended == 0 && _link.Frames.SendAudio(CallId, sampleRate, pcm);

    /// <summary>One of the caller's encoded video frames, with its RTP timestamp. False if the plugin is behind and it was dropped.</summary>
    public bool SendVideo(uint timestamp, byte[] frame) => _ended == 0 && _link.Frames.SendVideo(CallId, timestamp, frame);

    /// <summary>The caller's phone wants a keyframe of the plugin's video.</summary>
    public void KeyframeWanted() { if (_ended == 0) _link.Frames.Send(new { type = M.CallKeyframe, id = CallId }); }

    public void Dtmf(string digit) { if (_ended == 0) _link.Frames.Send(new { type = M.CallDtmf, id = CallId, digit }); }

    /// <summary>
    /// The call's over for the plugin (see <see cref="PluginProtocol.EndReasons"/>). Once. What
    /// it says about the call a few seconds after (its notes, as it finishes) still counts.
    /// </summary>
    public void End(string reason)
    {
        if (Interlocked.Exchange(ref _ended, 1) == 1) return;
        _link.Frames.Send(new { type = M.CallEnd, id = CallId, reason });
        _ = Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => _link.Calls.TryRemove(new KeyValuePair<int, PluginCallLink>(CallId, this)));
    }

    internal void RaiseAudio(short[] pcm, int rate) { if (_ended == 0) Audio?.Invoke(pcm, rate); }
    internal void RaiseVideo(uint timestamp, byte[] frame) { if (_ended == 0) Video?.Invoke(timestamp, frame); }
    internal void RaiseKeyframeAsked() { if (_ended == 0) KeyframeAsked?.Invoke(); }
    internal void RaiseHangup() => HangupAsked?.Invoke();
    internal void RaiseStatus(string text) => Status?.Invoke(text);
    internal void RaiseTranscript(string speaker, string text) => Transcript?.Invoke(speaker, text);
    internal void RaiseNotes(string text) => Notes?.Invoke(text);
    internal void RaiseGone()
    {
        if (Interlocked.Exchange(ref _ended, 1) == 1) return;
        Gone?.Invoke();
    }
}
