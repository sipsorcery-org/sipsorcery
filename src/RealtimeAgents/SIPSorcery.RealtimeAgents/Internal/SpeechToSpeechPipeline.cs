//-----------------------------------------------------------------------------
// Filename: SpeechToSpeechPipeline.cs
//
// Description: One realtime model in place of the cascade. The engine hears
// the caller and speaks back, and owns the conversation and its turn-taking;
// the session still owns the playout clock (the engine's audio arrives as fast
// as it's produced), barge-in, the transcript and the tool policy.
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

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents;

/// <summary>A speech-to-speech engine on the session's clock, with barge-in and gated tools.</summary>
internal sealed class SpeechToSpeechPipeline : AgentPipeline
{
    /// <summary>How long a host line waits for the engine to start speaking it.</summary>
    internal static readonly TimeSpan SayTimeout = TimeSpan.FromSeconds(15);

    private readonly ISpeechToSpeechEngine _engine;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _sayGate = new(1, 1);
    private StreamingResampler? _input;
    private PlayoutUtterance? _current;
    private bool _responding;
    private bool _dropAudio;
    private bool _transcriptCut;
    private int _responseId;
    private TaskCompletionSource<PlayoutUtterance>? _nextResponse;

    public SpeechToSpeechPipeline(AgentSession session)
        : base(session)
    {
        _engine = session.Options.SpeechToSpeech!;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _engine.OnSpeechStarted += HandleSpeechStarted;
        _engine.OnUserTranscript += HandleUserTranscript;
        _engine.OnResponseStarted += HandleResponseStarted;
        _engine.OnAudio += HandleAudio;
        _engine.OnAgentTranscript += HandleAgentTranscript;
        _engine.OnResponseDone += HandleResponseDone;
        _engine.OnToolCall += HandleToolCall;

        return _engine.StartAsync(Session.Options.Instructions, Session.Tools.Declarations, cancellationToken);
    }

    public override void OnCallerAudio(AudioSegment segment)
    {
        // Only the media stream's receive path calls this, so no lock is needed.
        var resampler = _input;
        if (resampler == null || resampler.InputRateHz != segment.SampleRateHz)
        {
            _input = resampler = new StreamingResampler(segment.SampleRateHz, _engine.InputSampleRateHz);
        }

        var pcm = resampler.Process(segment.Pcm16.Span);
        if (pcm.Length > 0)
        {
            _engine.WriteAudio(pcm);
        }
    }

    public override void OnCallerText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        Interrupt();
        Session.AddTranscriptLine(new TranscriptLine(TranscriptSpeaker.Caller, text.Trim()));
        _ = SendAsync(() => _engine.SendTextAsync(text.Trim(), ChatRole.User, respond: true, Session.SessionToken));
    }

    public override async Task SayAsync(string text, CancellationToken cancellationToken)
    {
        await _sayGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        TaskCompletionSource<PlayoutUtterance>? next = null;
        try
        {
            // Queued behind whatever is being said.
            PlayoutUtterance? playing;
            lock (_sync)
            {
                playing = _current;
            }
            if (playing != null)
            {
                await playing.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            next = new TaskCompletionSource<PlayoutUtterance>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
            {
                _nextResponse = next;
            }

            // A realtime model can't be handed audio to say, only asked to say it; it
            // also hears the line, so it knows it was said.
            await _engine.SendTextAsync($"Say exactly the following, word for word, and nothing else: {text}",
                ChatRole.System, respond: true, cancellationToken).ConfigureAwait(false);

            PlayoutUtterance utterance;
            try
            {
                utterance = await next.Task.WaitAsync(SayTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                Session.Logger.LogWarning("The speech-to-speech engine didn't start saying the host's line within {Timeout}.", SayTimeout);
                return;
            }

            await utterance.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (_nextResponse == next)
                {
                    _nextResponse = null;
                }
            }
            _sayGate.Release();
        }
    }

    public override void Interrupt()
    {
        lock (_sync)
        {
            if (_responding || _current != null)
            {
                _transcriptCut = true;
            }
            _current = null;
            _responding = false;
            _dropAudio = true; // Audio the engine had in flight is dropped until its next response.
        }

        try
        {
            _engine.CancelResponse();
        }
        catch (Exception excp)
        {
            Session.Logger.LogWarning(excp, "Speech-to-speech engine failed to cancel its response.");
        }

        Session.Playout.Clear();
        Session.SetThinking(false);
    }

    public override async Task StopAsync()
    {
        _engine.OnSpeechStarted -= HandleSpeechStarted;
        _engine.OnUserTranscript -= HandleUserTranscript;
        _engine.OnResponseStarted -= HandleResponseStarted;
        _engine.OnAudio -= HandleAudio;
        _engine.OnAgentTranscript -= HandleAgentTranscript;
        _engine.OnResponseDone -= HandleResponseDone;
        _engine.OnToolCall -= HandleToolCall;

        PlayoutUtterance? current;
        lock (_sync)
        {
            current = _current;
            _current = null;
            _nextResponse?.TrySetCanceled();
        }
        current?.Abort();

        // The engine is this call's conversation: it's the session's to dispose.
        try
        {
            await _engine.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception excp)
        {
            Session.Logger.LogWarning(excp, "Speech-to-speech engine failed to dispose.");
        }
    }

    private void HandleSpeechStarted()
    {
        if (!Session.IsPaused)
        {
            Interrupt(); // Barge-in.
        }
    }

    private void HandleUserTranscript(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            Session.AddTranscriptLine(new TranscriptLine(TranscriptSpeaker.Caller, text.Trim()));
        }
    }

    private void HandleResponseStarted()
    {
        var utterance = Session.Playout.Enqueue();
        PlayoutUtterance? previous;
        TaskCompletionSource<PlayoutUtterance>? waiter;
        lock (_sync)
        {
            previous = _current;
            _current = utterance;
            _responding = true;
            _dropAudio = false;
            _responseId++;
            waiter = _nextResponse;
            _nextResponse = null;
        }

        previous?.Complete();
        Session.SetThinking(true);
        waiter?.TrySetResult(utterance);
    }

    private void HandleAudio(AudioSegment segment)
    {
        PlayoutUtterance? target;
        lock (_sync)
        {
            if (_current == null && !_dropAudio)
            {
                // An engine that doesn't announce its responses.
                _current = Session.Playout.Enqueue();
                _responding = true;
                _responseId++;
            }
            target = _current;
        }
        target?.TryWrite(segment);
    }

    private void HandleResponseDone()
    {
        PlayoutUtterance? done;
        int id;
        lock (_sync)
        {
            done = _current;
            _current = null;
            _responding = false;
            _dropAudio = false;
            id = _responseId;
        }

        if (done == null)
        {
            Session.SetThinking(false);
            return;
        }

        // The engine finishes faster than real time: stop thinking once the voice
        // is going, unless a newer response has started by then.
        done.Complete();
        _ = done.Started.ContinueWith(_ =>
        {
            bool newer;
            lock (_sync)
            {
                newer = _responseId != id || _responding;
            }
            if (!newer)
            {
                Session.SetThinking(false);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void HandleAgentTranscript(string text)
    {
        bool cut;
        lock (_sync)
        {
            cut = _transcriptCut;
            _transcriptCut = false;
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            Session.AddTranscriptLine(new TranscriptLine(TranscriptSpeaker.Agent, text.Trim(), cut));
        }
    }

    private void HandleToolCall(FunctionCallContent call)
    {
        _ = SendAsync(async () =>
        {
            var result = await Session.Tools.RunAsync(call, Session.SessionToken).ConfigureAwait(false);
            await _engine.SendToolResultAsync(result, Session.SessionToken).ConfigureAwait(false);
        });
    }

    private async Task SendAsync(Func<Task> send)
    {
        try
        {
            await send().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Session.SessionToken.IsCancellationRequested)
        {
        }
        catch (Exception excp)
        {
            Session.Fail(excp);
        }
    }
}
