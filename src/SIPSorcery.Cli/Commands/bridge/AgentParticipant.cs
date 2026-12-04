//-----------------------------------------------------------------------------
// Filename: AgentParticipant.cs
//
// Description: The bridge endpoint for a voice agent ("agent" and "openai"): a
// SIPSorcery.RealtimeAgents AgentSession on one side of a two-way route. The
// session runs the engines BridgeFactory gives it (the Azure cascade, or OpenAI
// Realtime), paces the agent's speech, handles barge-in and the transcript, and
// drives the optional avatar's mouth. BridgeAgentMediaStream turns the bridge's
// media frames into the session's media stream and back.
//
// Half-duplex, for the cascade: while the agent speaks (and a short echo tail
// after) the other side's audio isn't passed on, so the agent's own voice leaking
// back through an imperfect (or absent) echo canceller isn't recognised as the
// caller. OpenAI Realtime listens full duplex: its own voice detection decides when
// the caller is talking, and talking over it interrupts it.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Dec 2026  Aaron Clauson   Created, replacing AzureAgentParticipant and
//                              OpenAiAgentParticipant with one AgentSession host.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Route;
using SIPSorcery.RealtimeAgents;

namespace SIPSorcery.Cli.Commands.Bridge;

public sealed class AgentParticipant : IBridgeParticipant, IGreetable, ITranscriptSource
{
    /// <summary>How long after the agent stops speaking a half-duplex agent stays deaf, for the echo to die away.</summary>
    private const int ECHO_TAIL_MS = 300;

    private readonly AgentSession _session;
    private readonly BridgeAgentMediaStream _media;
    private readonly string _description;
    private readonly string _greeting;
    private readonly bool _halfDuplex;
    private readonly IReadOnlyList<IDisposable> _owned;
    private readonly ILogger _logger;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile bool _speaking;
    private long _deafUntilTicks;
    private int _voiceFrames;
    private long _voiceBytes;
    private int _disposed;

    /// <summary>The agent's speech and, with an avatar, its face.</summary>
    public event Action<MediaFrame>? OnFrame;

    /// <inheritdoc/>
    public event Action<string, string>? OnTranscript;

    /// <summary>How long the agent took to start: its engines connecting and warming up.</summary>
    public long? ConnectTimeMs { get; private set; }

    /// <summary>Completes when the agent ends on its own: its engine's connection closed, or the session failed.</summary>
    public Task Completion => _completion.Task;

    /// <param name="description">The endpoint for the result, e.g. "openai (marin + max avatar)".</param>
    /// <param name="options">The session: persona, engines and avatar. The session owns its recogniser,
    /// speech-to-speech engine and avatar.</param>
    /// <param name="greeting">Said, as it is, each time the far side connects.</param>
    /// <param name="halfDuplex">Stop listening while the agent speaks (see the file header).</param>
    /// <param name="engineClosed">Completes when the engine's own connection ends, which ends the participant; null for none.</param>
    /// <param name="owned">The engines shared with the session that the participant disposes: the chat client and synthesiser.</param>
    public AgentParticipant(string description, AgentSessionOptions options, string greeting, bool halfDuplex, ILogger logger,
        Task? engineClosed = null, params IDisposable[] owned)
    {
        _description = description;
        _greeting = greeting;
        _halfDuplex = halfDuplex;
        _logger = logger;
        _owned = owned;

        _media = new BridgeAgentMediaStream(Send, options.Avatar is IAvatarRenderer, logger);
        _session = new AgentSession(options);
        _session.OnStateChanged += OnStateChanged;
        _session.OnTranscript += OnSessionTranscript;
        _session.OnFailed += excp =>
        {
            _logger.LogError("The agent failed: {Error}", excp.Message);
            _completion.TrySetResult();
        };

        engineClosed?.ContinueWith(_ =>
        {
            // A connection that never opened is reported by StartAsync's failure.
            if (Volatile.Read(ref _disposed) == 0 && _started.Task.IsCompletedSuccessfully)
            {
                _logger.LogWarning("The agent's connection closed.");
            }
            _completion.TrySetResult();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public string Describe() => _description;

    /// <summary>Starts the session: the engines connect and warm up, and the agent starts listening.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _session.StartAsync(_media, ct).ConfigureAwait(false);
        }
        catch
        {
            _started.TrySetCanceled();
            throw;
        }

        ConnectTimeMs = stopwatch.ElapsedMilliseconds;
        _started.TrySetResult();
        _logger.LogDebug("{Agent} started in {Ms}ms.", _description, ConnectTimeMs);
    }

    /// <summary>Audio from the other participant: the agent's ears. Video is ignored.</summary>
    public void Write(MediaFrame frame)
    {
        if (frame.Kind != MediaKind.Audio || frame.Payload.Length == 0)
        {
            return;
        }

        if (_halfDuplex && (_speaking || DateTime.UtcNow.Ticks < Interlocked.Read(ref _deafUntilTicks)))
        {
            return;
        }

        _media.Receive(frame);
    }

    /// <summary>Says the greeting (cued by the command when the far side connects). Safe before the
    /// session has started: it waits for it.</summary>
    public void Greet() => _ = GreetAsync();

    public SinkStats GetStats() => new(Volatile.Read(ref _voiceFrames), Interlocked.Read(ref _voiceBytes), 0);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _completion.TrySetResult();
        _started.TrySetCanceled();

        try
        {
            await _session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception excp)
        {
            _logger.LogDebug("The agent session failed to close: {Error}", excp.Message);
        }

        _media.Dispose();
        foreach (var owned in _owned)
        {
            try { owned.Dispose(); } catch { /* best effort */ }
        }
    }

    private async Task GreetAsync()
    {
        try
        {
            await _started.Task.ConfigureAwait(false);
            await _session.SayAsync(_greeting).ConfigureAwait(false);
        }
        catch (Exception excp) when (excp is OperationCanceledException or InvalidOperationException)
        {
            // The agent didn't start, or has gone.
        }
        catch (Exception excp)
        {
            _logger.LogWarning("The agent's greeting failed: {Error}", excp.Message);
        }
    }

    private void Send(MediaFrame frame)
    {
        if (frame.Kind == MediaKind.Audio)
        {
            Interlocked.Increment(ref _voiceFrames);
            Interlocked.Add(ref _voiceBytes, frame.Payload.Length);
        }
        OnFrame?.Invoke(frame);
    }

    private void OnStateChanged(AgentState state)
    {
        if (state == AgentState.Speaking)
        {
            _speaking = true;
        }
        else if (_speaking)
        {
            _speaking = false;
            Interlocked.Exchange(ref _deafUntilTicks, DateTime.UtcNow.AddMilliseconds(ECHO_TAIL_MS).Ticks);
        }

        if (state == AgentState.Detached)
        {
            _completion.TrySetResult();
        }
    }

    private void OnSessionTranscript(TranscriptLine line)
    {
        string speaker = line.Speaker == TranscriptSpeaker.Caller ? "you" : "ai";
        string text = line.Interrupted ? line.Text + " ..." : line.Text;
        _logger.LogDebug("Transcript {Speaker}: {Text}", speaker, text);
        OnTranscript?.Invoke(speaker, text);
    }
}
