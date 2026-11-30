//-----------------------------------------------------------------------------
// Filename: Bench.cs
//
// Description: The bench's one call at a time: a peer connection, the
// RealtimeAgents peer connection stream and an AgentSession with the chosen
// avatar, the lines it's asked to say, and what it measures while it says them.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents;

namespace AvatarBench;

/// <summary>One line said on a call, and how it went.</summary>
public sealed class SayRecord
{
    public SayRecord(string label, int durationMs)
    {
        Label = label;
        DurationMs = durationMs;
    }

    public string Label { get; }

    /// <summary>The line's length, or 0 for typed text (not known until it's spoken).</summary>
    public int DurationMs { get; }

    public long RequestedAt { get; } = Stopwatch.GetTimestamp();

    public long? VoiceAt { get; set; }

    public long? DoneAt { get; set; }

    public bool Interrupted { get; set; }

    public double? LatencyMs => VoiceAt is { } at ? Stopwatch.GetElapsedTime(RequestedAt, at).TotalMilliseconds : null;

    public double? PlayedMs => VoiceAt is { } at && DoneAt is { } done ? Stopwatch.GetElapsedTime(at, done).TotalMilliseconds : null;
}

/// <summary>A call from the page: the peer connection, the agent on it, and its measurements.</summary>
public sealed class BenchCall
{
    private readonly ILogger _logger;
    private readonly object _sync = new();
    private readonly List<SayRecord> _says = new();
    private bool _started;
    private int _closed;

    public BenchCall(RTCPeerConnection pc, AvatarOption avatar, VideoOption? video, CannedSynthesizer synthesizer,
        TimeSpan lead, ILoggerFactory loggerFactory)
    {
        _logger = loggerFactory.CreateLogger<BenchCall>();
        PeerConnection = pc;
        AvatarOption = avatar;
        VideoOption = video;

        List<SIPSorceryMedia.Abstractions.VideoFormat>? videoFormats = null;
        if (avatar.Create != null && video != null)
        {
            Encoder = new TimingVideoEncoder(video.Create());
            Avatar = avatar.Create(Encoder);
            // Offer just the chosen codec, with the encoder's own format parameters.
            videoFormats = Encoder.SupportedFormats.Where(f => f.Codec == video.Codec).ToList();
        }

        Stream = new PeerConnectionMediaStream(pc, new PeerConnectionMediaStreamOptions
        {
            VideoFormats = videoFormats,
            LoggerFactory = loggerFactory,
        });

        Session = new AgentSession(new AgentSessionOptions
        {
            Instructions = "You are the avatar bench. You only say canned lines.",
            ChatClient = new NoChatClient(),
            Synthesizer = synthesizer,
            Avatar = Avatar,
            AvatarLead = lead,
            LoggerFactory = loggerFactory,
        });
        Session.OnStateChanged += OnStateChanged;
        Session.OnFailed += excp => _logger.LogError(excp, "The agent failed.");

        // A browser that joins late or loses data asks for a key frame.
        pc.OnReceiveReport += (_, _, report) =>
        {
            if (report.FeedbackMessages?.Any(f => f.Header.PacketType == RTCPReportTypesEnum.PSFB &&
                    (f.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI ||
                     f.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR)) == true)
            {
                Interlocked.Increment(ref _keyFrameRequests);
                Avatar?.ForceKeyFrame();
            }
        };

        pc.onconnectionstatechange += async state =>
        {
            _logger.LogDebug("Peer connection {State}.", state);
            if (state == RTCPeerConnectionState.connected)
            {
                if (videoFormats != null && Stream.VideoFormat == null)
                {
                    _logger.LogWarning("The browser didn't take {Codec}; the call has no video.", video!.Codec);
                }
                try
                {
                    await Session.StartAsync(Stream);
                    lock (_sync)
                    {
                        _started = true;
                    }
                }
                catch (Exception excp)
                {
                    _logger.LogError(excp, "The agent couldn't start.");
                    pc.Close("agent failed");
                }
            }
            else if (state == RTCPeerConnectionState.failed)
            {
                pc.Close("ice failure");
            }
            else if (state == RTCPeerConnectionState.closed)
            {
                await CloseAsync();
            }
        };
    }

    private int _keyFrameRequests;

    public RTCPeerConnection PeerConnection { get; }

    public AvatarOption AvatarOption { get; }

    public VideoOption? VideoOption { get; }

    public PeerConnectionMediaStream Stream { get; }

    public AgentSession Session { get; }

    public BenchAvatar? Avatar { get; }

    public TimingVideoEncoder? Encoder { get; }

    public int KeyFrameRequests => Volatile.Read(ref _keyFrameRequests);

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>Connected, with the agent on the call.</summary>
    public bool IsStarted
    {
        get { lock (_sync) { return _started && !IsClosed; } }
    }

    public IReadOnlyList<SayRecord> Says
    {
        get { lock (_sync) { return _says.ToArray(); } }
    }

    /// <summary>Says a line (or typed text) and records how it went; cut off after <paramref name="cutAfterMs"/> if set.</summary>
    public async Task SayAsync(string label, string text, int durationMs, int? cutAfterMs, CancellationToken cancellationToken)
    {
        var record = new SayRecord(label, durationMs);
        lock (_sync)
        {
            _says.Add(record);
            if (_says.Count > 50)
            {
                _says.RemoveAt(0);
            }
        }

        var say = Session.SayAsync(text, cancellationToken);
        if (cutAfterMs is { } cut)
        {
            _ = CutOffAsync(record, cut);
        }

        try
        {
            await say;
        }
        catch (OperationCanceledException)
        {
            record.Interrupted = true;
        }
        finally
        {
            record.DoneAt = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>Barge-in: stops the line being said and drops the queued ones.</summary>
    public void Interrupt()
    {
        lock (_sync)
        {
            foreach (var say in _says.Where(s => s.DoneAt == null))
            {
                say.Interrupted = true;
            }
        }
        Session.Interrupt();
    }

    public async Task CloseAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        bool started;
        lock (_sync)
        {
            started = _started;
        }

        try
        {
            await Session.DisposeAsync(); // Disposes the avatar if it was attached.
            if (!started)
            {
                Avatar?.Dispose();
            }
            Stream.Dispose();
        }
        catch (Exception excp)
        {
            _logger.LogWarning(excp, "Error closing the call.");
        }

        if (PeerConnection.connectionState != RTCPeerConnectionState.closed)
        {
            PeerConnection.Close("hung up");
        }
    }

    private async Task CutOffAsync(SayRecord record, int afterMs)
    {
        // Counted from when the voice starts, so a lead or a slow start doesn't eat the line.
        var wait = Stopwatch.StartNew();
        while (record.VoiceAt == null && record.DoneAt == null && wait.ElapsedMilliseconds < 10_000)
        {
            await Task.Delay(5);
        }
        if (record.VoiceAt is { } voiceAt && record.DoneAt == null)
        {
            var remaining = TimeSpan.FromMilliseconds(afterMs) - Stopwatch.GetElapsedTime(voiceAt);
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining);
            }
            if (record.DoneAt == null)
            {
                Interrupt();
            }
        }
    }

    private void OnStateChanged(AgentState state)
    {
        if (state != AgentState.Speaking)
        {
            return;
        }

        lock (_sync)
        {
            // The oldest line not yet voiced is the one that just started.
            var next = _says.FirstOrDefault(s => s.VoiceAt == null && s.DoneAt == null);
            if (next != null)
            {
                next.VoiceAt = Stopwatch.GetTimestamp();
            }
        }
    }
}

/// <summary>The bench: one call at a time, the lines, and the lead the next call starts with.</summary>
public sealed class Bench
{
    private readonly object _sync = new();
    private readonly CannedSynthesizer _synthesizer;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private BenchCall? _call;
    private CancellationTokenSource _playing = new();
    private TimeSpan _lead;

    public Bench(IReadOnlyList<CannedLine> lines, ISpeechSynthesizer? voice, TimeSpan lead, ILoggerFactory loggerFactory)
    {
        Lines = lines;
        Voice = voice;
        _lead = lead;
        _synthesizer = new CannedSynthesizer(lines, voice);
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<Bench>();
    }

    public IReadOnlyList<CannedLine> Lines { get; }

    public ISpeechSynthesizer? Voice { get; }

    public BenchCall? Call
    {
        get { lock (_sync) { return _call; } }
    }

    /// <summary>The face's lead over the voice; changes the live call's from its next line.</summary>
    public TimeSpan Lead
    {
        get { lock (_sync) { return _lead; } }
        set
        {
            var lead = value < TimeSpan.Zero ? TimeSpan.Zero : value;
            BenchCall? call;
            lock (_sync)
            {
                _lead = lead;
                call = _call;
            }
            if (call != null)
            {
                call.Session.AvatarLead = lead;
            }
        }
    }

    /// <summary>Makes the call's peer connection, hanging up any call before it.</summary>
    public RTCPeerConnection CreateCall(RTCConfiguration config, int bindPort, AvatarOption avatar, VideoOption? video)
    {
        var pc = new RTCPeerConnection(config, bindPort);
        var call = new BenchCall(pc, avatar, video, _synthesizer, Lead, _loggerFactory);

        BenchCall? previous;
        lock (_sync)
        {
            previous = _call;
            _call = call;
        }
        StopPlaying();
        if (previous != null)
        {
            _ = previous.CloseAsync();
        }

        _logger.LogInformation("New call: {Avatar} with {Video}.", avatar.Name, video?.Name ?? "no video");
        return pc;
    }

    public bool Say(CannedLine? line, string? text, int? cutAfterMs)
    {
        var call = Call;
        if (call == null || !call.IsStarted || (line == null && string.IsNullOrWhiteSpace(text)))
        {
            return false;
        }

        var token = PlayingToken();
        _ = line != null
            ? call.SayAsync(line.Label, line.Text, line.DurationMs, cutAfterMs, token)
            : call.SayAsync("Typed", text!.Trim(), 0, cutAfterMs, token);
        return true;
    }

    /// <summary>Says every line in order, <paramref name="gapMs"/> apart, until done or stopped.</summary>
    public bool PlayAll(int gapMs)
    {
        var call = Call;
        if (call == null || !call.IsStarted)
        {
            return false;
        }

        var token = PlayingToken();
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var line in Lines)
                {
                    await call.SayAsync(line.Label, line.Text, line.DurationMs, null, token);
                    await Task.Delay(gapMs, token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        return true;
    }

    /// <summary>Stops everything: the line being said, the queued ones and any play-all.</summary>
    public void Stop()
    {
        StopPlaying();
        Call?.Interrupt();
    }

    public void HangUp()
    {
        StopPlaying();
        BenchCall? call;
        lock (_sync)
        {
            call = _call;
            _call = null;
        }
        if (call != null)
        {
            _ = call.CloseAsync();
        }
    }

    public object Stats()
    {
        var call = Call;
        return new
        {
            leadMs = (int)Lead.TotalMilliseconds,
            call = call == null ? null : CallStats(call),
        };
    }

    private static object CallStats(BenchCall call)
    {
        var frames = call.Avatar?.FrameGaps.Snapshot() ?? default;
        var encode = call.Encoder?.EncodeMs.Snapshot() ?? default;
        var bytes = call.Encoder?.Bytes.Snapshot() ?? default;
        var audio = call.Stream.SendFormat;

        return new
        {
            avatar = call.AvatarOption.Name,
            video = call.VideoOption?.Name,
            connection = call.PeerConnection.connectionState.ToString(),
            agent = call.Session.State.ToString(),
            leadMs = (int)call.Session.AvatarLead.TotalMilliseconds,
            audio = new { format = audio.FormatName, rateHz = audio.ClockRate, queuedMs = call.Stream.QueuedMilliseconds },
            videoFormat = call.Stream.VideoFormat?.FormatName,
            frames = call.Avatar == null ? null : new
            {
                fps = Math.Round(frames.PerSecond, 1),
                gapP95Ms = Math.Round(frames.P95, 1),
                gapMaxMs = Math.Round(frames.Max, 1),
                total = call.Avatar.FrameGaps.Total + 1,
                aborts = call.Avatar.Aborts,
            },
            encode = call.Encoder == null ? null : new
            {
                avgMs = Math.Round(encode.Avg, 2),
                p95Ms = Math.Round(encode.P95, 2),
                maxMs = Math.Round(encode.Max, 2),
                kbps = Math.Round(bytes.SumPerSecond * 8 / 1000, 0),
                avgBytes = Math.Round(bytes.Avg, 0),
                maxBytes = bytes.Max,
            },
            keyFrameRequests = call.KeyFrameRequests,
            says = call.Says.Reverse().Take(12).Select(s => new
            {
                label = s.Label,
                durationMs = s.DurationMs,
                latencyMs = s.LatencyMs is { } l ? Math.Round(l, 0) : (double?)null,
                playedMs = s.PlayedMs is { } p ? Math.Round(p, 0) : (double?)null,
                done = s.DoneAt != null,
                interrupted = s.Interrupted,
            }),
        };
    }

    private CancellationToken PlayingToken()
    {
        lock (_sync)
        {
            return _playing.Token;
        }
    }

    private void StopPlaying()
    {
        CancellationTokenSource old;
        lock (_sync)
        {
            old = _playing;
            _playing = new CancellationTokenSource();
        }
        old.Cancel(); // Not disposed: lines still waiting may hold its token.
    }
}
