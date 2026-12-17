//-----------------------------------------------------------------------------
// Filename: RealtimeCall.cs
//
// Description: One call the softphone gave the plugin, talking to an OpenAI
// Realtime session over a WebSocket: the caller's audio goes up as 24 kHz PCM,
// the model's comes back and is played to the caller in real time.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 17 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using SIPSorcery.Softphone.Plugins;

namespace OpenAIRealtimePlugin;

/// <summary>What every call's Realtime session is set up with.</summary>
public sealed record RealtimeOptions
{
    /// <summary>The Realtime WebSocket endpoint, without the model.</summary>
    public required Uri Endpoint { get; init; }
    public required string ApiKey { get; init; }
    public required string Model { get; init; }
    public required string Voice { get; init; }
    /// <summary>Who the agent is and what it does on a call. The caller's details are added per call.</summary>
    public required string Instructions { get; init; }
    /// <summary>The model that writes down what the caller says, for the call's card; null for none.</summary>
    public string? TranscriptionModel { get; init; }
    /// <summary>The longest a call lasts before the plugin hangs up: every minute is billed.</summary>
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// Bridges one softphone call to an OpenAI Realtime session. The pipe gives the caller's audio
/// 20 ms at a time at the call's rate; it's resampled to 24 kHz and appended to the session's
/// input buffer, where OpenAI's turn detection decides when the caller has finished. The
/// model's audio arrives faster than real time, so it's queued and fed to the softphone a
/// little ahead of the clock. When the caller talks over the model, the queue is dropped and
/// the model's reply cut to what the caller heard (a WebSocket client's job: over WebRTC or
/// SIP OpenAI does it itself). The model hangs up by calling an <c>end_call</c> tool.
/// </summary>
public sealed class RealtimeCall
{
    private const int OpenAIRate = 24000;
    /// <summary>How far ahead of the clock the model's audio is fed to the softphone, which keeps at most 200 ms.</summary>
    private const int LeadMs = 80;
    /// <summary>After the goodbye has played, before hanging up: the softphone's own buffer and the network's.</summary>
    private static readonly TimeSpan HangupGrace = TimeSpan.FromMilliseconds(400);
    private const string EndCallTool = "end_call";

    private readonly PluginCall _call;
    private readonly RealtimeOptions _options;
    private readonly Action<string> _log;
    private readonly string _who;
    private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Resampler _up;     // the call's rate to 24 kHz, on the pipe's reader
    private readonly Resampler _down;   // 24 kHz to the call's rate, on the WebSocket's reader
    private readonly Playout _playout;
    private readonly HashSet<string> _interrupted = [];   // replies the caller talked over: their late audio is dropped
    private CancellationTokenSource? _stop;
    private volatile bool _closing;       // the call's over: the WebSocket is closing
    private volatile bool _hangupAsked;   // the model called end_call
    private volatile bool _hangupReady;   // and the reply it called it in is done
    private bool _hungUp;
    private string? _status;
    private int _replies;
    private int _skipped;   // OpenAI events that couldn't be read

    public RealtimeCall(PluginCall call, RealtimeOptions options, Action<string> log)
    {
        _call = call;
        _options = options;
        _log = log;
        _who = call.Name is { Length: > 0 } n ? $"{n} <{call.From}>" : call.From;
        _up = new Resampler(call.SampleRate, OpenAIRate);
        _down = new Resampler(OpenAIRate, call.SampleRate);
        _playout = new Playout(call.SampleRate);
    }

    /// <summary>
    /// Talks to the caller until the call ends, the model hangs up, OpenAI goes, or it's gone on
    /// too long, then hangs up if the caller hasn't and leaves a note saying how it went. Anything
    /// else that goes wrong is a bug: the WebSocket is closed and the loops stopped, and the
    /// returned task faults with it.
    /// </summary>
    public async Task RunAsync()
    {
        var started = Stopwatch.StartNew();
        using var ws = new ClientWebSocket();
        ws.Options.CollectHttpResponseDetails = true;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_call.EndedToken);
        stop.CancelAfter(_options.MaxDuration);
        _stop = stop;
        string? failure = null;
        bool connected = false;
        try
        {
            SetStatus("Connecting to OpenAI");
            ws.Options.SetRequestHeader("Authorization", $"Bearer {_options.ApiKey}");
            var uri = new UriBuilder(_options.Endpoint) { Query = $"model={Uri.EscapeDataString(_options.Model)}" }.Uri;
            await ws.ConnectAsync(uri, stop.Token).ConfigureAwait(false);
            connected = true;
            _log($"Connected to {_options.Endpoint.Host} ({_options.Model}) for {_who}, {_call.Codec} at {_call.SampleRate} Hz.");

            ConfigureSession();
            // The agent answers the phone, so it speaks first.
            Send(new JsonObject { ["type"] = "response.create" });
            _call.AudioReceived += OnCallerAudio;

            // Stopping (the call ended, the agent hung up, or time's up) closes the WebSocket: the
            // sender sends its close, and OpenAI's answer ends the receiver. Cancelling a receive
            // would abort the socket instead.
            using var closing = stop.Token.Register(() =>
            {
                _closing = true;
                _outgoing.Writer.TryComplete();
            });
            var sending = SendLoopAsync(ws);
            var playing = PlayLoopAsync(stop.Token);
            var receiving = ReceiveLoopAsync(ws);
            await Task.WhenAny(receiving, StoppedAsync(stop.Token)).ConfigureAwait(false);
            if (!receiving.IsCompleted) ws.Abort();   // OpenAI didn't answer the close
            if (await receiving.ConfigureAwait(false)) failure = "OpenAI closed the session";
            stop.Cancel();
            await Task.WhenAll(sending, playing).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The call ended, or ran out of time, while connecting to OpenAI: the outcome below says which.
        }
        catch (WebSocketException ex)
        {
            failure = ws.HttpStatusCode == HttpStatusCode.Unauthorized ? "OpenAI turned down the API key" : "couldn't reach OpenAI";
            _log($"OpenAI connection for {_who} failed: {ex.Message}{(ex.InnerException is { } inner ? $" ({inner.Message})" : "")}");
        }
        finally
        {
            _closing = true;
            stop.Cancel();   // ends the play loop whichever way this went
            _call.AudioReceived -= OnCallerAudio;
            _outgoing.Writer.TryComplete();
            if (ws.State == WebSocketState.Open) ws.Abort();
        }

        // Why it's over, unless the caller hung up (or you took over): then the softphone says so.
        string? outcome = _call.EndReason != null ? null
            : _hungUp ? "the agent hung up"
            : failure ?? $"cut off after {_options.MaxDuration.TotalMinutes:0} min";
        var took = started.Elapsed;
        string length = took.TotalMinutes >= 1 ? $"{(int)took.TotalMinutes} min {took.Seconds} s" : $"{took.Seconds} s";
        string notes = !connected ? outcome ?? "hung up before the agent answered"
            : outcome != null ? $"talked with the agent for {length}, {outcome}"
            : $"talked with the agent for {length}";
        _call.SetNotes(notes);
        if (_call.EndReason == null)
        {
            if (outcome != null) SetStatus(char.ToUpper(outcome[0]) + outcome[1..]);
            _call.Hangup();
        }
        _log($"Call from {_who} over after {length}, {_replies} {(_replies == 1 ? "reply" : "replies")}{(outcome != null ? $": {outcome}" : $" ({_call.EndReason})")}.");
    }

    /// <summary>The session: our audio format both ways, the voice, who the agent is and who's calling, the turn detection, and the tool to hang up.</summary>
    private void ConfigureSession()
    {
        string caller = _call.From.Contains("anonymous", StringComparison.OrdinalIgnoreCase) ? "The caller withheld their number."
            : _call.Name is { Length: > 0 } name ? $"The caller is {name} ({_call.From})."
            : $"The caller is {_call.From}.";
        string instructions = $"""
            {_options.Instructions}

            You are on a phone call: the caller hears your voice over the phone, so keep replies short and spoken, with no lists, markdown or emoji.
            {caller} When the call connects, greet them first.
            When the conversation is finished, or the caller asks to hang up, say goodbye and then call the {EndCallTool} tool.
            """;
        var audioFormat = new JsonObject { ["type"] = "audio/pcm", ["rate"] = OpenAIRate };
        Send(new JsonObject
        {
            ["type"] = "session.update",
            ["session"] = new JsonObject
            {
                ["type"] = "realtime",
                ["instructions"] = instructions,
                ["output_modalities"] = new JsonArray("audio"),
                ["audio"] = new JsonObject
                {
                    ["input"] = new JsonObject
                    {
                        ["format"] = audioFormat.DeepClone(),
                        // OpenAI decides when the caller's finished (half a second of quiet), and
                        // cancels the model's reply when the caller talks over it.
                        ["turn_detection"] = new JsonObject
                        {
                            ["type"] = "server_vad",
                            ["create_response"] = true,
                            ["interrupt_response"] = true,
                        },
                    },
                    ["output"] = new JsonObject
                    {
                        ["format"] = audioFormat.DeepClone(),
                        ["voice"] = _options.Voice,
                    },
                },
                ["tools"] = new JsonArray(new JsonObject
                {
                    ["type"] = "function",
                    ["name"] = EndCallTool,
                    ["description"] = "Hangs up the phone call. Say goodbye before calling it.",
                    ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                }),
                ["tool_choice"] = "auto",
            },
        });

        // An update of its own, so a transcription model the API doesn't take costs only the caller's lines on the card.
        if (_options.TranscriptionModel is { Length: > 0 } transcriber)
        {
            Send(new JsonObject
            {
                ["type"] = "session.update",
                ["session"] = new JsonObject
                {
                    ["type"] = "realtime",
                    ["audio"] = new JsonObject
                    {
                        ["input"] = new JsonObject { ["transcription"] = new JsonObject { ["model"] = transcriber } },
                    },
                },
            });
        }
    }

    /// <summary>The caller's 20 ms, on the pipe's reader: resampled and queued for the WebSocket.</summary>
    private void OnCallerAudio(short[] pcm, int rate)
    {
        var at24k = _up.Process(pcm);
        if (at24k.Length == 0) return;
        Send(new JsonObject
        {
            ["type"] = "input_audio_buffer.append",
            ["audio"] = Convert.ToBase64String(MemoryMarshal.AsBytes(at24k.AsSpan())),
        });
    }

    private void Send(JsonObject message) => _outgoing.Writer.TryWrite(message.ToJsonString());

    /// <summary>The call card's status, sent only when it changes.</summary>
    private void SetStatus(string text)
    {
        if (Interlocked.Exchange(ref _status, text) != text) _call.SetStatus(text);
    }

    /// <summary>
    /// The one sender (a WebSocket takes one send at a time), until the call stops: then what's
    /// still queued is dropped and the close sent.
    /// </summary>
    private async Task SendLoopAsync(ClientWebSocket ws)
    {
        try
        {
            await foreach (var json in _outgoing.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (_closing || ws.State != WebSocketState.Open) continue;
                await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
            }
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "call over", CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
        {
            // A send that fails leaves the socket unusable: abort it, so the receiver, which says
            // why the session ended, isn't left waiting on it.
            ws.Abort();
        }
    }

    /// <summary>Handles OpenAI's events until the WebSocket closes: true if OpenAI closed it or it dropped, false if we did.</summary>
    private async Task<bool> ReceiveLoopAsync(ClientWebSocket ws)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (true)
            {
                message.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, CancellationToken.None).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        if (_closing) return false;
                        _log($"OpenAI closed the session for {_who}: {ws.CloseStatus} {ws.CloseStatusDescription}");
                        return true;
                    }
                    message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                JsonNode? node;
                try { node = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length)); }
                catch (JsonException ex)
                {
                    Skipped("a message that isn't JSON", ex);
                    continue;
                }
                if (node is not JsonObject evt || _closing) continue;
                // OpenAI's events are input like any other: one not as documented (a delta that
                // isn't base64, a field of another type) is skipped, not the end of the call.
                try { OnServerEvent(evt); }
                catch (Exception ex) when (ex is FormatException or InvalidOperationException)
                {
                    Skipped($"a malformed {evt["type"]?.ToJsonString() ?? "untyped"} event", ex);
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (_closing) return false;
            _log($"OpenAI connection for {_who} dropped: {ex.Message}");
            return true;
        }
    }

    /// <summary>Logs the first few events from OpenAI that couldn't be read: enough to see what's wrong, not one a delta.</summary>
    private void Skipped(string what, Exception ex)
    {
        if (++_skipped <= 3) _log($"Skipped {what} from OpenAI for {_who}: {ex.Message}");
    }

    /// <summary>Completes a little after the call stops: how long OpenAI has to answer our close.</summary>
    private static async Task StoppedAsync(CancellationToken stop)
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (stop.Register(() => stopped.TrySetResult()))
        {
            await stopped.Task.ConfigureAwait(false);
        }
        await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
    }

    private void OnServerEvent(JsonObject evt)
    {
        switch ((string?)evt["type"])
        {
            case "response.output_audio.delta":
                string item = (string?)evt["item_id"] ?? "";
                if (_interrupted.Contains(item)) break;   // late audio for a reply the caller talked over
                if ((string?)evt["delta"] is not { Length: > 0 } b64) break;
                var bytes = Convert.FromBase64String(b64);
                _playout.Enqueue(item, _down.Process(MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, bytes.Length & ~1))));
                break;

            case "response.output_audio_transcript.done":
                if (((string?)evt["transcript"])?.Trim() is { Length: > 0 } said)
                {
                    _call.AddTranscript(false, said);
                    Console.WriteLine($"  agent:  {said}");
                }
                break;

            case "conversation.item.input_audio_transcription.completed":
                if (((string?)evt["transcript"])?.Trim() is { Length: > 0 } heard)
                {
                    _call.AddTranscript(true, heard);
                    Console.WriteLine($"  caller: {heard}");
                }
                break;

            case "input_audio_buffer.speech_started":
                // The caller's talking: stop the model's audio, and cut its reply to what they heard.
                if (_playout.Interrupt(_interrupted) is { } cut && cut.ItemId.Length > 0)
                {
                    _interrupted.Add(cut.ItemId);
                    Send(new JsonObject
                    {
                        ["type"] = "conversation.item.truncate",
                        ["item_id"] = cut.ItemId,
                        ["content_index"] = 0,
                        ["audio_end_ms"] = cut.HeardMs,
                    });
                }
                if (!_hangupAsked) SetStatus("Listening");
                break;

            case "response.output_item.done":
                if (evt["item"] is JsonObject done && (string?)done["type"] == "function_call" && (string?)done["name"] == EndCallTool)
                {
                    _hangupAsked = true;
                    SetStatus("Saying goodbye");
                }
                break;

            case "response.done":
                _replies++;
                if (_hangupAsked) _hangupReady = true;
                if (evt["response"] is JsonObject r && (string?)r["status"] == "failed")
                {
                    _log($"An OpenAI reply failed: {r["status_details"]?.ToJsonString()}");
                }
                break;

            case "error":
                var error = evt["error"] as JsonObject;
                _log($"OpenAI: {(string?)error?["message"] ?? evt.ToJsonString()}{(error?["code"] is { } code ? $" ({code})" : "")}");
                break;
        }
    }

    /// <summary>
    /// Feeds the model's audio to the softphone, staying <see cref="LeadMs"/> ahead of the clock,
    /// and hangs up once the goodbye before an <c>end_call</c> has played.
    /// </summary>
    private async Task PlayLoopAsync(CancellationToken cancellationToken)
    {
        int chunk = _call.SampleRate / 50;   // 20 ms
        var clock = Stopwatch.StartNew();
        double sentUntilMs = 0;     // on the clock: when what's been sent will have played
        double goodbyeAtMs = -1;    // on the clock: when the goodbye before an end_call had played
        // Stopping disposes the timer, and a disposed timer's wait returns false: the loop ends.
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
        using var stopping = cancellationToken.Register(timer.Dispose);
        while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (sentUntilMs < now) sentUntilMs = now;   // a gap: the softphone played silence meanwhile
            while (sentUntilMs - now < LeadMs && _playout.TryTake(chunk, out var pcm))
            {
                if (!_hangupAsked) SetStatus("Talking");
                _call.SendAudio(pcm);
                sentUntilMs += pcm.Length * 1000.0 / _call.SampleRate;
            }
            _playout.SetAhead(sentUntilMs - now);

            if (_playout.IsDrained)
            {
                if (_hangupReady)
                {
                    if (goodbyeAtMs < 0) goodbyeAtMs = now;
                    if (now - goodbyeAtMs >= HangupGrace.TotalMilliseconds)
                    {
                        _hungUp = true;
                        _stop?.Cancel();
                        return;
                    }
                }
                else if (!_hangupAsked && _status == "Talking")
                {
                    SetStatus("Listening");
                }
            }
            else
            {
                goodbyeAtMs = -1;   // more to play first
            }
        }
    }

    /// <summary>
    /// The model's audio waiting to go to the softphone, and how much of each reply has gone, so
    /// a reply cut short is cut to what the caller heard.
    /// </summary>
    private sealed class Playout(int rate)
    {
        private readonly object _lock = new();
        private readonly Queue<(string Item, short[] Pcm)> _queue = new();
        private readonly Dictionary<string, long> _sent = [];   // samples of each reply sent
        private int _offset;          // into the head of the queue
        private string? _playing;     // the reply last sent from
        private double _aheadMs;      // sent but not yet played: still in the softphone's buffer

        /// <summary>Nothing waiting, and all that was sent has played.</summary>
        public bool IsDrained { get { lock (_lock) return _queue.Count == 0 && _aheadMs <= 0; } }

        public void Enqueue(string item, short[] pcm)
        {
            if (pcm.Length == 0) return;
            lock (_lock) _queue.Enqueue((item, pcm));
        }

        public void SetAhead(double ms)
        {
            lock (_lock) _aheadMs = Math.Max(0, ms);
        }

        /// <summary>Up to <paramref name="max"/> samples, all of one reply.</summary>
        public bool TryTake(int max, out short[] pcm)
        {
            lock (_lock)
            {
                if (!_queue.TryPeek(out var head))
                {
                    pcm = [];
                    return false;
                }
                int n = Math.Min(max, head.Pcm.Length - _offset);
                pcm = head.Pcm.AsSpan(_offset, n).ToArray();
                _offset += n;
                if (_offset == head.Pcm.Length)
                {
                    _queue.Dequeue();
                    _offset = 0;
                }
                _sent[head.Item] = _sent.GetValueOrDefault(head.Item) + n;
                _playing = head.Item;
                return true;
            }
        }

        /// <summary>
        /// Drops what's waiting, and says which reply the caller was hearing (or was about to) and
        /// how much of it they heard; null if nothing was playing. <paramref name="dropped"/> gets
        /// every reply that had audio waiting.
        /// </summary>
        public (string ItemId, int HeardMs)? Interrupt(ICollection<string> dropped)
        {
            lock (_lock)
            {
                foreach (var (item, _) in _queue) dropped.Add(item);
                // Still in the softphone's buffer: the reply last sent from. Otherwise the next one, not yet started.
                string? cut = _aheadMs > 0 ? _playing : _queue.TryPeek(out var head) ? head.Item : null;
                _queue.Clear();
                _offset = 0;
                _playing = null;
                if (cut == null) return null;
                double sentMs = _sent.GetValueOrDefault(cut) * 1000.0 / rate;
                return (cut, (int)Math.Max(0, sentMs - _aheadMs));
            }
        }
    }
}
