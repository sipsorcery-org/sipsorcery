//-----------------------------------------------------------------------------
// Filename: AgentSession.cs
//
// Description: An agent on one call: the implementation of IAgentSession.
// It attaches to the call's IAgentMediaStream and runs whichever pipeline the
// options give (the cascade or a speech-to-speech engine) on one playout
// clock, with barge-in, the transcript, gated tools and the host's controls.
//
// The parts, all internal:
//  * SpeechPlayout - the clock: paced frames out, the mouth alongside.
//  * CascadePipeline / SpeechToSpeechPipeline - caller in, speech out.
//  * ToolRunner - the policy gate every tool call passes.
//  * StreamingResampler, SentenceSplitter - plumbing.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
// 29 Nov 2026  Aaron Clauson   AvatarLead settable on a live session.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SIPSorcery.RealtimeAgents;

/// <summary>
/// An agent on one call. Create one per call with the engines for it, start
/// it on the call's media stream, and detach (or dispose) it when the agent's
/// part is over; the call carries on either way.
/// </summary>
/// <remarks>
/// <para>Ownership: the session disposes the per-call parts it was given, the
/// <see cref="AgentSessionOptions.Recognizer"/>, the
/// <see cref="AgentSessionOptions.SpeechToSpeech"/> engine and the
/// <see cref="AgentSessionOptions.Avatar"/> (if disposable), when it detaches.
/// The shared ones, the chat client and the synthesiser, stay the host's.</para>
/// <para>The session sends speech at most <c>40 ms</c> ahead of real time, in
/// 20 ms frames, and only while speaking: between utterances it sends nothing,
/// and a media stream that needs a continuous clock fills the gaps itself.</para>
/// </remarks>
public sealed class AgentSession : IAgentSession
{
    private readonly object _sync = new();
    private readonly List<TranscriptLine> _transcript = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource<bool> _detached = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private IAgentMediaStream? _media;
    private SpeechPlayout? _playout;
    private AgentPipeline? _pipeline;
    private Task _playoutLoop = Task.CompletedTask;
    private AgentState _state = AgentState.Idle;
    private bool _started;
    private bool _paused;
    private bool _speaking;
    private bool _thinking;
    private bool _isDetached;
    private bool _videoAttached;
    private int _detaching;
    private long _avatarLeadTicks;

    /// <summary>Creates a session. Nothing starts until <see cref="StartAsync"/>.</summary>
    /// <exception cref="ArgumentException">The options name neither pipeline, or both, or tools without a policy.</exception>
    public AgentSession(AgentSessionOptions options)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Validate(options);

        Logger = (options.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger<AgentSession>();
        Tools = new ToolRunner(options.Tools, options.ToolPolicy, RaiseToolActivity, Logger);
        AvatarLead = options.AvatarLead;
    }

    /// <summary>
    /// How far the face runs ahead of the voice; starts as
    /// <see cref="AgentSessionOptions.AvatarLead"/>. It can be changed on a live
    /// session, to tune lip-sync by eye, and applies from the next utterance.
    /// Negative values are taken as zero.
    /// </summary>
    public TimeSpan AvatarLead
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _avatarLeadTicks));
        set
        {
            Interlocked.Exchange(ref _avatarLeadTicks, Math.Max(0, value.Ticks));
            if (_playout is { } playout)
            {
                playout.AvatarLead = value;
            }
        }
    }

    /// <inheritdoc/>
    public AgentState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<TranscriptLine> Transcript
    {
        get
        {
            lock (_sync)
            {
                return _transcript.ToArray();
            }
        }
    }

    /// <inheritdoc/>
    public event Action<AgentState>? OnStateChanged;

    /// <inheritdoc/>
    public event Action<TranscriptLine>? OnTranscript;

    /// <inheritdoc/>
    public event Action<AgentToolActivity>? OnToolActivity;

    /// <inheritdoc/>
    public event Action<Exception>? OnFailed;

    internal AgentSessionOptions Options { get; }

    internal ILogger Logger { get; }

    internal ToolRunner Tools { get; }

    internal SpeechPlayout Playout => _playout ?? throw new InvalidOperationException("The session hasn't started.");

    internal CancellationToken SessionToken => _cts.Token;

    internal bool IsPaused
    {
        get
        {
            lock (_sync)
            {
                return _paused;
            }
        }
    }

    /// <inheritdoc/>
    public async Task StartAsync(IAgentMediaStream media, CancellationToken cancellationToken = default)
    {
        if (media == null)
        {
            throw new ArgumentNullException(nameof(media));
        }
        if (media.OutputSampleRateHz <= 0)
        {
            throw new ArgumentException("The media stream must say what rate it wants speech at.", nameof(media));
        }

        lock (_sync)
        {
            if (_isDetached || _detaching != 0)
            {
                throw new InvalidOperationException("The session has detached; create a new one for another call.");
            }
            if (_media != null)
            {
                throw new InvalidOperationException("The session has already started.");
            }
            _media = media;
        }

        try
        {
            var playout = new SpeechPlayout(media, Options.Avatar, AvatarLead, Logger);
            playout.OnSpeakingChanged += speaking => Update(() => _speaking = speaking);
            _playout = playout;
            playout.AvatarLead = AvatarLead; // In case it was set while the playout was being made.

            await WarmUpAsync(cancellationToken).ConfigureAwait(false);

            if (Options.Avatar is IAvatarRenderer renderer && media.Capabilities.HasFlag(AgentMediaCapabilities.Video))
            {
                _videoAttached = media.SetVideoSource(renderer);
                if (_videoAttached)
                {
                    await renderer.StartVideo().ConfigureAwait(false);
                }
            }

            _pipeline = Options.SpeechToSpeech != null
                ? new SpeechToSpeechPipeline(this)
                : new CascadePipeline(this);
            await _pipeline.StartAsync(cancellationToken).ConfigureAwait(false);

            var sessionToken = _cts.Token;
            _playoutLoop = Task.Run(() => playout.RunAsync(sessionToken), CancellationToken.None);

            media.OnAudioReceived += HandleCallerAudio;
            media.OnTextReceived += HandleCallerText;
            media.OnDtmfReceived += HandleDtmf;
        }
        catch
        {
            await DetachAsync().ConfigureAwait(false);
            throw;
        }

        Update(() => _started = true);

        if (!string.IsNullOrWhiteSpace(Options.Greeting))
        {
            _ = SayInBackgroundAsync(Options.Greeting!);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Completes once the line has been said, or dropped by an interruption or detach.</remarks>
    public async Task SayAsync(string text, CancellationToken cancellationToken = default)
    {
        var pipeline = _pipeline;
        if (pipeline == null || !Volatile.Read(ref _started))
        {
            throw new InvalidOperationException("The session hasn't started.");
        }
        if (string.IsNullOrWhiteSpace(text) || _cts.IsCancellationRequested)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        try
        {
            await pipeline.SayAsync(text.Trim(), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Detached mid-line.
        }
    }

    /// <inheritdoc/>
    public void Interrupt()
    {
        if (Volatile.Read(ref _started) && !_cts.IsCancellationRequested)
        {
            _pipeline?.Interrupt();
        }
    }

    /// <inheritdoc/>
    public void Pause()
    {
        bool changed = false;
        lock (_sync)
        {
            if (_started && !_isDetached && !_paused)
            {
                _paused = true;
                changed = true;
            }
        }

        if (changed)
        {
            _playout!.SetPaused(true);
            _pipeline!.Interrupt();
            Update(null);
        }
    }

    /// <inheritdoc/>
    public void Resume()
    {
        bool changed = false;
        lock (_sync)
        {
            if (_paused && !_isDetached)
            {
                _paused = false;
                changed = true;
            }
        }

        if (changed)
        {
            _playout!.SetPaused(false);
            Update(null);
        }
    }

    /// <inheritdoc/>
    public async Task DetachAsync()
    {
        if (Interlocked.Exchange(ref _detaching, 1) != 0)
        {
            await _detached.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            var media = _media;
            if (media != null)
            {
                media.OnAudioReceived -= HandleCallerAudio;
                media.OnTextReceived -= HandleCallerText;
                media.OnDtmfReceived -= HandleDtmf;
            }

            _cts.Cancel();
            _playout?.Stop();

            if (_pipeline != null)
            {
                await Safely(_pipeline.StopAsync, "stopping the pipeline").ConfigureAwait(false);
            }

            await Safely(() => _playoutLoop, "stopping playout").ConfigureAwait(false);

            if (_videoAttached && Options.Avatar is IAvatarRenderer renderer)
            {
                await Safely(() =>
                {
                    media!.SetVideoSource(null);
                    return renderer.CloseVideo();
                }, "taking the avatar's video off the call").ConfigureAwait(false);
            }

            if (Options.Avatar is IDisposable disposable)
            {
                await Safely(() =>
                {
                    disposable.Dispose();
                    return Task.CompletedTask;
                }, "disposing the avatar").ConfigureAwait(false);
            }
        }
        finally
        {
            Update(() => _isDetached = true);
            _detached.TrySetResult(true);
        }
    }

    /// <summary>Detaches, if still attached.</summary>
    /// <remarks>
    /// The session's cancellation source is deliberately not disposed: a tool
    /// call from a speech-to-speech engine can still be finishing in the
    /// background, and it holds no timer or registration that needs releasing.
    /// </remarks>
    public ValueTask DisposeAsync() => new(DetachAsync());

    internal void AddTranscriptLine(TranscriptLine line)
    {
        lock (_sync)
        {
            if (_isDetached)
            {
                return;
            }
            _transcript.Add(line);
        }

        Raise(OnTranscript, line, nameof(OnTranscript));
    }

    internal void SetThinking(bool thinking) => Update(() => _thinking = thinking);

    /// <summary>An engine died: tell the host and leave the call, so the call itself survives.</summary>
    internal void Fail(Exception excp)
    {
        if (_cts.IsCancellationRequested)
        {
            return;
        }

        Logger.LogError(excp, "Agent session failed; detaching.");
        Raise(OnFailed, excp, nameof(OnFailed));
        _ = Task.Run(DetachAsync);
    }

    private static void Validate(AgentSessionOptions options)
    {
        bool cascade = options.Recognizer != null || options.ChatClient != null || options.Synthesizer != null;
        if (options.SpeechToSpeech != null && cascade)
        {
            throw new ArgumentException("Give either the cascade (Recognizer, ChatClient, Synthesizer) or a SpeechToSpeech engine, not both.", nameof(options));
        }
        if (options.SpeechToSpeech == null && (options.ChatClient == null || options.Synthesizer == null))
        {
            throw new ArgumentException("The cascade needs at least a ChatClient and a Synthesizer (or give a SpeechToSpeech engine instead).", nameof(options));
        }

        var tools = options.Tools ?? throw new ArgumentException("Tools can't be null.", nameof(options));
        if (tools.Count > 0 && options.ToolPolicy == null)
        {
            throw new ArgumentException("Tools need a ToolPolicy: every call is reviewed before it runs.", nameof(options));
        }

        var duplicate = tools.GroupBy(t => t.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate != null)
        {
            throw new ArgumentException($"There is more than one tool called {duplicate.Key}.", nameof(options));
        }
    }

    private Task WarmUpAsync(CancellationToken cancellationToken)
    {
        var engines = new object?[] { Options.Recognizer, Options.ChatClient, Options.Synthesizer, Options.SpeechToSpeech, Options.Avatar };
        return Task.WhenAll(engines.OfType<IWarmable>().Distinct().Select(e => e.WarmUpAsync(cancellationToken)));
    }

    private async Task SayInBackgroundAsync(string text)
    {
        try
        {
            await SayAsync(text).ConfigureAwait(false);
        }
        catch (Exception excp) when (excp is OperationCanceledException || _cts.IsCancellationRequested)
        {
        }
        catch (Exception excp)
        {
            Fail(excp);
        }
    }

    private void HandleCallerAudio(AudioSegment segment)
    {
        if (IsPaused || _cts.IsCancellationRequested || segment.Pcm16.IsEmpty)
        {
            return;
        }

        try
        {
            _pipeline?.OnCallerAudio(segment);
        }
        catch (Exception excp)
        {
            Fail(excp);
        }
    }

    private void HandleCallerText(string text)
    {
        if (IsPaused || _cts.IsCancellationRequested || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            _pipeline?.OnCallerText(text);
        }
        catch (Exception excp)
        {
            Fail(excp);
        }
    }

    private void HandleDtmf(char tone)
    {
        // Whether the model hears key presses is still open (see the README); the
        // host can act on them from the media stream meanwhile.
        Logger.LogDebug("Caller pressed {Tone}.", tone);
    }

    /// <summary>Applies a change under the lock and raises OnStateChanged if the state moved.</summary>
    private void Update(Action? change)
    {
        AgentState state;
        bool changed;
        lock (_sync)
        {
            change?.Invoke();
            state = _isDetached ? AgentState.Detached
                : !_started ? AgentState.Idle
                : _paused ? AgentState.Paused
                : _speaking ? AgentState.Speaking
                : _thinking ? AgentState.Thinking
                : AgentState.Listening;
            changed = state != _state;
            _state = state;
        }

        if (changed)
        {
            Raise(OnStateChanged, state, nameof(OnStateChanged));
        }
    }

    private void RaiseToolActivity(AgentToolActivity activity) => Raise(OnToolActivity, activity, nameof(OnToolActivity));

    private void Raise<T>(Action<T>? handler, T value, string name)
    {
        try
        {
            handler?.Invoke(value);
        }
        catch (Exception excp)
        {
            Logger.LogWarning(excp, "{Event} handler threw.", name);
        }
    }

    private async Task Safely(Func<Task> step, string what)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception excp)
        {
            Logger.LogWarning(excp, "Failed {What} while detaching.", what);
        }
    }
}
