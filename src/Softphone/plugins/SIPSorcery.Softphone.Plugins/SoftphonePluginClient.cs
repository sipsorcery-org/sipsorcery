//-----------------------------------------------------------------------------
// Filename: SoftphonePluginClient.cs
//
// Description: The plugin's end of the pipe: connect to a softphone, be offered
// its calls, and handle the ones taken.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 09 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using M = SIPSorcery.Softphone.Plugins.PluginProtocol.Messages;

namespace SIPSorcery.Softphone.Plugins;

/// <summary>A call the softphone offers, still ringing.</summary>
/// <param name="Id">The call's id, for the rest of its messages.</param>
/// <param name="From">The caller's SIP address.</param>
/// <param name="Name">The caller's display name, if they sent one.</param>
/// <param name="To">Who they called: the account's address, if it came in on one.</param>
/// <param name="Reason">Why it's offered: see <see cref="PluginProtocol.OfferReasons"/>.</param>
/// <param name="Video">The caller offered video: taken with <see cref="SoftphonePluginClient.VideoCodecs"/> set, the call is answered with video.</param>
public sealed record PluginCallOffer(int Id, string From, string? Name, string? To, string Reason, bool Video = false);

/// <summary>
/// Connects a plugin to the softphone and runs its side of the pipe.
/// <code>
/// await using var plugin = new SoftphonePluginClient("Answering machine", "Takes a message when you don't answer.");
/// plugin.CallStarted += call => _ = HandleAsync(call);
/// await plugin.ConnectAsync(TimeSpan.FromSeconds(10));
/// await plugin.RunAsync();   // until the softphone goes
/// </code>
/// Events are raised on the pipe's reader, one at a time and in order: handle them quickly, and
/// do anything slow (a whole conversation) on a task of its own.
/// </summary>
public sealed class SoftphonePluginClient : IAsyncDisposable
{
    private readonly ConcurrentDictionary<int, PluginCall> _calls = new();
    private NamedPipeClientStream? _pipe;
    private PluginFrameStream? _frames;

    /// <param name="name">What the user sees, and approves, in the softphone's Settings. Keep it the same between runs.</param>
    /// <param name="description">A line saying what it does, under its name.</param>
    public SoftphonePluginClient(string name, string? description = null)
    {
        Name = string.IsNullOrWhiteSpace(name) ? throw new ArgumentException("A plugin needs a name.", nameof(name)) : name.Trim();
        Description = description;
    }

    public string Name { get; }
    public string? Description { get; }

    /// <summary>The softphone profile to connect to: <c>default</c> unless it was started with <c>--profile</c>.</summary>
    public string Profile { get; init; } = PluginProtocol.DefaultProfile;

    /// <summary>The user has let this plugin answer calls. Until then it's offered none.</summary>
    public bool Approved { get; private set; }

    /// <summary>
    /// Whether to take a call offered. Called on the reader; answer within
    /// <see cref="PluginProtocol.OfferTimeout"/>. Takes every call by default.
    /// </summary>
    public Func<PluginCallOffer, bool> AcceptCall { get; set; } = _ => true;

    /// <summary>
    /// The video codecs this plugin sends, best first (see <see cref="PluginProtocol.VideoCodecs"/>).
    /// A call it takes whose caller offered video is answered with video in one of these, if the
    /// caller's phone has one; empty (the default), its calls are audio only.
    /// </summary>
    public IReadOnlyList<string> VideoCodecs { get; init; } = [];

    /// <summary>The user has let this plugin answer calls (after it connected and waited).</summary>
    public event Action? ApprovedChanged;

    /// <summary>A call it took is answered: its audio starts flowing.</summary>
    public event Action<PluginCall>? CallStarted;

    /// <summary>The softphone turned the plugin down (the user said no, or turned plugins off): why.</summary>
    public event Action<string>? Denied;

    /// <summary>
    /// Connects to the softphone, says hello, and waits for its welcome: then
    /// <see cref="Approved"/> says whether the user has let it answer calls yet. Throws
    /// <see cref="TimeoutException"/> if no softphone is listening (not running, or plugins are
    /// off in its Settings), and <see cref="UnauthorizedAccessException"/> if it turns the plugin
    /// down (the user said no).
    /// </summary>
    public async Task ConnectAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_frames != null) throw new InvalidOperationException("Already connected.");
        // CurrentUserOnly: the pipe must belong to this user, so nothing else can pose as the softphone.
        var pipe = new NamedPipeClientStream(".", PluginProtocol.PipeName(Profile), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync((int)timeout.TotalMilliseconds, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        _pipe = pipe;
        _frames = new PluginFrameStream(pipe);
        _frames.Send(new { type = M.Hello, protocol = PluginProtocol.Version, name = Name, description = Description });
        // Its answer: welcome (approved or not yet), or denied.
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(timeout);
        PluginFrame? first;
        try { first = await _frames.ReadAsync(wait.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new TimeoutException("The softphone didn't answer the plugin's hello."); }
        if (first?.Json is not { } msg || ((string?)msg["type"] != M.Welcome && (string?)msg["type"] != M.Denied))
            throw new IOException("The softphone closed the pipe, or answered with something other than welcome.");
        if ((string?)msg["type"] == M.Denied) throw new UnauthorizedAccessException((string?)msg["reason"] ?? "The softphone turned this plugin down.");
        OnMessage(msg);
    }

    /// <summary>Reads from the softphone until it goes (or turns the plugin down), raising the events. Calls still going end.</summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        var frames = _frames ?? throw new InvalidOperationException("Connect first.");
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = await frames.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (frame is not { } f) break;
                if (f.Kind == PluginProtocol.AudioFrame)
                {
                    if (PluginProtocol.TryReadAudio(f.Body, out int id, out int rate, out var pcm) && _calls.TryGetValue(id, out var call)) call.RaiseAudio(pcm, rate);
                }
                else if (f.Kind == PluginProtocol.VideoFrame)
                {
                    if (PluginProtocol.TryReadVideo(f.Body, out int id, out uint ts, out var video) && _calls.TryGetValue(id, out var call)) call.RaiseVideo(ts, video);
                }
                else if (f.Json is { } msg && !OnMessage(msg))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (IOException) { }
        finally
        {
            foreach (var call in _calls.Values) call.EndWith(PluginProtocol.EndReasons.Ended);
            _calls.Clear();
        }
    }

    /// <summary>A line for the softphone's log (its Diagnostics), to see what the plugin is doing.</summary>
    public void Log(string text) => _frames?.Send(new { type = M.Log, text });

    /// <summary>Handles one message; false once the softphone has turned the plugin down.</summary>
    private bool OnMessage(JsonObject msg)
    {
        string? type = (string?)msg["type"];
        int id = msg["id"] is JsonValue v && v.TryGetValue(out int n) ? n : 0;
        switch (type)
        {
            case M.Welcome:
            case M.Approved:
                bool approved = type == M.Approved || ((bool?)msg["approved"] ?? false);
                if (approved && !Approved)
                {
                    Approved = true;
                    ApprovedChanged?.Invoke();
                }
                return true;
            case M.Denied:
                Approved = false;
                Denied?.Invoke((string?)msg["reason"] ?? "The softphone turned this plugin down.");
                return false;
            case M.CallOffer:
                var offer = new PluginCallOffer(id, (string?)msg["from"] ?? "", (string?)msg["name"], (string?)msg["to"], (string?)msg["reason"] ?? "",
                    msg["video"] is JsonValue vv && vv.TryGetValue(out bool video) && video);
                bool take;
                try { take = AcceptCall(offer); }
                catch { take = false; }
                if (!take) { _frames!.Send(new { type = M.CallPass, id }); return true; }
                _calls[id] = new PluginCall(this, offer);
                var codecs = offer.Video ? PluginProtocol.VideoCodecs.Known(VideoCodecs) : [];
                if (codecs.Count > 0) _frames!.Send(new { type = M.CallAccept, id, videoCodecs = codecs });
                else _frames!.Send(new { type = M.CallAccept, id });
                return true;
            case M.CallStart:
                if (_calls.TryGetValue(id, out var started))
                {
                    started.Start((int?)msg["sampleRate"] ?? 8000, (string?)msg["codec"], (string?)msg["videoCodec"]);
                    CallStarted?.Invoke(started);
                }
                return true;
            case M.CallKeyframe:
                if (_calls.TryGetValue(id, out var wanting)) wanting.RaiseKeyframeRequested();
                return true;
            case M.CallDtmf:
                if (_calls.TryGetValue(id, out var keyed) && ((string?)msg["digit"]) is { Length: > 0 } d) keyed.RaiseDtmf(d[0]);
                return true;
            case M.CallEnd:
                if (_calls.TryRemove(id, out var ended)) ended.EndWith((string?)msg["reason"] ?? PluginProtocol.EndReasons.Ended);
                return true;
            default:
                return true;   // a newer softphone's message: ignored
        }
    }

    internal void Send(object message) => _frames?.Send(message);
    internal bool SendAudio(int id, int rate, ReadOnlySpan<short> pcm) => _frames?.SendAudio(id, rate, pcm) ?? false;
    internal bool SendVideo(int id, uint timestamp, ReadOnlySpan<byte> frame) => _frames?.SendVideo(id, timestamp, frame) ?? false;

    public async ValueTask DisposeAsync()
    {
        foreach (var call in _calls.Values) call.EndWith(PluginProtocol.EndReasons.Ended);
        _calls.Clear();
        if (_frames != null) await _frames.DisposeAsync().ConfigureAwait(false);
        else if (_pipe != null) await _pipe.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// A call the plugin took. Audio arrives in <see cref="AudioReceived"/> at
/// <see cref="SampleRate"/>; send yours with <see cref="SendAudio"/> (paced by you) or
/// <see cref="PlayAsync"/> (paced for you). With video (<see cref="VideoCodec"/> isn't null), the
/// caller's encoded frames arrive in <see cref="VideoReceived"/>, and yours go with
/// <see cref="SendVideo(ReadOnlySpan{byte})"/>. <see cref="Ended"/> fires when it's over, whoever
/// ended it.
/// </summary>
public sealed class PluginCall
{
    private readonly SoftphonePluginClient _client;
    private readonly CancellationTokenSource _ended = new();
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private int _endedOnce;

    internal PluginCall(SoftphonePluginClient client, PluginCallOffer offer)
    {
        _client = client;
        Offer = offer;
    }

    public PluginCallOffer Offer { get; }
    public int Id => Offer.Id;
    /// <summary>The caller's SIP address.</summary>
    public string From => Offer.From;
    /// <summary>The caller's name if they sent one, else null.</summary>
    public string? Name => Offer.Name;

    /// <summary>The rate of the audio both ways: the call's codec's (8000 for G.711, 16000 for G.722, 48000 for Opus).</summary>
    public int SampleRate { get; private set; } = 8000;
    /// <summary>The call's codec, for information: "PCMU", "G722", "OPUS"…</summary>
    public string? Codec { get; private set; }

    /// <summary>
    /// The video codec agreed (see <see cref="PluginProtocol.VideoCodecs"/>): send video encoded in
    /// it, and the caller's arrives in it. Null if the call has no video.
    /// </summary>
    public string? VideoCodec { get; private set; }

    /// <summary>Cancelled when the call ends.</summary>
    public CancellationToken EndedToken => _ended.Token;
    /// <summary>Why it ended (see <see cref="PluginProtocol.EndReasons"/>), once it has.</summary>
    public string? EndReason { get; private set; }

    /// <summary>The caller's audio: 16-bit mono PCM and its rate, 20 ms at a time. The array is the handler's to keep.</summary>
    public event Action<short[], int>? AudioReceived;
    /// <summary>A key the caller pressed.</summary>
    public event Action<char>? DtmfReceived;
    /// <summary>
    /// One of the caller's encoded video frames, in <see cref="VideoCodec"/>, and its RTP timestamp
    /// (at <see cref="PluginProtocol.VideoClockRate"/>). The array is the handler's to keep. A
    /// frame lost on the way leaves those after it undecodable: ask for a keyframe with
    /// <see cref="RequestKeyframe"/>.
    /// </summary>
    public event Action<uint, byte[]>? VideoReceived;
    /// <summary>The caller's phone wants a keyframe of the plugin's video: make the next frame one.</summary>
    public event Action? KeyframeRequested;
    /// <summary>The call is over: why (see <see cref="PluginProtocol.EndReasons"/>).</summary>
    public event Action<string>? Ended;

    /// <summary>Sends audio at <see cref="SampleRate"/>. Send it in real time: the softphone keeps at most 200 ms.</summary>
    public void SendAudio(ReadOnlySpan<short> pcm)
    {
        if (EndReason != null || pcm.IsEmpty) return;
        _client.SendAudio(Id, SampleRate, pcm);
    }

    /// <summary>
    /// Plays audio at <see cref="SampleRate"/> in real time, 20 ms at a time and a little ahead,
    /// and returns when it's all gone (or the call ends, or <paramref name="cancellationToken"/>
    /// fires: then the rest isn't sent).
    /// </summary>
    public async Task PlayAsync(short[] pcm, CancellationToken cancellationToken = default)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _ended.Token);
        int frame = SampleRate / 50;
        const int aheadMs = 60;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            for (int offset = 0, n = 0; offset < pcm.Length; offset += frame, n++)
            {
                long dueMs = n * 20L - aheadMs;
                long waitMs = dueMs - clock.ElapsedMilliseconds;
                if (waitMs > 0) await Task.Delay((int)waitMs, both.Token).ConfigureAwait(false);
                SendAudio(pcm.AsSpan(offset, Math.Min(frame, pcm.Length - offset)));
            }
            // Until the last of it has been heard.
            long leftMs = (pcm.Length * 1000L / SampleRate) - clock.ElapsedMilliseconds;
            if (leftMs > 0) await Task.Delay((int)leftMs, both.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Sends one encoded video frame, in <see cref="VideoCodec"/>, as it's made: a VP8 or VP9 frame,
    /// or an H.264 access unit in Annex B form. <paramref name="timestamp"/> is its time at
    /// <see cref="PluginProtocol.VideoClockRate"/> on the plugin's own clock (any start, wrapping
    /// as RTP's do). Start with a keyframe, and send one every few seconds besides, and whenever
    /// <see cref="KeyframeRequested"/> asks. False if it wasn't sent (no video on the call, or
    /// the softphone is behind): make the next frame a keyframe.
    /// </summary>
    public bool SendVideo(ReadOnlySpan<byte> frame, uint timestamp)
    {
        if (EndReason != null || VideoCodec == null || frame.IsEmpty) return false;
        return _client.SendVideo(Id, timestamp, frame);
    }

    /// <summary>Sends one encoded video frame (see <see cref="SendVideo(ReadOnlySpan{byte}, uint)"/>), timestamped now.</summary>
    public bool SendVideo(ReadOnlySpan<byte> frame) =>
        SendVideo(frame, (uint)(_clock.ElapsedTicks * PluginProtocol.VideoClockRate / System.Diagnostics.Stopwatch.Frequency));

    /// <summary>Asks the caller's phone for a keyframe of its video: after a frame was lost, or to start decoding.</summary>
    public void RequestKeyframe()
    {
        if (EndReason == null && VideoCodec != null) _client.Send(new { type = M.CallKeyframe, id = Id });
    }

    /// <summary>What's happening on the call, in a few words, for the softphone's call card.</summary>
    public void SetStatus(string text) => _client.Send(new { type = M.CallStatus, id = Id, text });

    /// <summary>A line of the conversation for the call card: what the caller (<paramref name="caller"/> true) or the plugin said.</summary>
    public void AddTranscript(bool caller, string text) => _client.Send(new { type = M.CallTranscript, id = Id, speaker = caller ? "caller" : "agent", text });

    /// <summary>What the call came to, kept with its call history entry ("Left a 12 s message").</summary>
    public void SetNotes(string text) => _client.Send(new { type = M.CallNotes, id = Id, text });

    /// <summary>Hangs up on the caller. <see cref="Ended"/> follows, when the softphone has.</summary>
    public void Hangup() => _client.Send(new { type = M.CallHangup, id = Id });

    internal void Start(int sampleRate, string? codec, string? videoCodec)
    {
        SampleRate = sampleRate > 0 ? sampleRate : 8000;
        Codec = codec;
        VideoCodec = PluginProtocol.VideoCodecs.Known([videoCodec]).FirstOrDefault();
        _clock.Start();
    }

    internal void RaiseAudio(short[] pcm, int rate) => AudioReceived?.Invoke(pcm, rate);
    internal void RaiseVideo(uint timestamp, byte[] frame) => VideoReceived?.Invoke(timestamp, frame);
    internal void RaiseKeyframeRequested() => KeyframeRequested?.Invoke();
    internal void RaiseDtmf(char digit) => DtmfReceived?.Invoke(digit);

    internal void EndWith(string reason)
    {
        if (Interlocked.Exchange(ref _endedOnce, 1) == 1) return;
        EndReason = reason;
        _ended.Cancel();
        Ended?.Invoke(reason);
    }
}
