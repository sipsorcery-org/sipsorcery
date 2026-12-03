//-----------------------------------------------------------------------------
// Filename: CascadePipeline.cs
//
// Description: The cascade: a speech recogniser hears the caller, a chat
// client (Microsoft.Extensions.AI) works out the reply, a synthesiser speaks
// it. Generation, synthesis and playout overlap: the reply is cut into
// sentences as it streams, and the first sentence is being spoken while the
// model is still writing the rest.
//
// One conversation loop owns the chat history and handles turns in order -
// the caller's utterances and the host's lines - so the history always reads
// in the order things were actually said, interruptions included.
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
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents;

/// <summary>Recogniser, chat client and synthesiser, with barge-in and gated tools.</summary>
internal sealed class CascadePipeline : AgentPipeline
{
    /// <summary>Model round trips allowed for tool calls in one reply before the session stops asking.</summary>
    internal const int MaxToolRounds = 8;

    private readonly ISpeechRecognizer? _recognizer;
    private readonly IChatClient _chat;
    private readonly ISpeechSynthesizer _synthesizer;
    private readonly List<ChatMessage> _history = new();
    private readonly Channel<Turn> _turns = Channel.CreateUnbounded<Turn>(new UnboundedChannelOptions { SingleReader = true });
    private readonly object _sync = new();
    private CancellationTokenSource? _turnCts;
    private int _generation;
    private Task _loop = Task.CompletedTask;

    private abstract record Turn;

    private sealed record CallerTurn(string Text) : Turn;

    private sealed record SayTurn(string Text, int Generation, TaskCompletionSource<bool> Done, CancellationToken Cancellation) : Turn;

    public CascadePipeline(AgentSession session)
        : base(session)
    {
        var options = session.Options;
        _recognizer = options.Recognizer;
        _chat = options.ChatClient!;
        _synthesizer = options.Synthesizer!;
        _history.Add(new ChatMessage(ChatRole.System, options.Instructions));
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_recognizer != null)
        {
            _recognizer.OnSpeechStarted += HandleSpeechStarted;
            _recognizer.OnUtterance += HandleUtterance;
            await _recognizer.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        var sessionToken = Session.SessionToken;
        _loop = Task.Run(() => RunAsync(sessionToken), CancellationToken.None);
    }

    public override void OnCallerAudio(AudioSegment segment) =>
        _recognizer?.WriteAudio(segment.Pcm16.Span, segment.SampleRateHz);

    public override void OnCallerText(string text) => HandleUtterance(text);

    public override Task SayAsync(string text, CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int generation;
        lock (_sync)
        {
            generation = _generation;
        }

        if (!_turns.Writer.TryWrite(new SayTurn(text, generation, done, cancellationToken)))
        {
            return Task.CompletedTask; // Stopped.
        }

        // A cancelled line still queued is dropped when its turn comes up.
        return done.Task.WaitAsync(cancellationToken);
    }

    public override void Interrupt()
    {
        CancellationTokenSource? turn;
        lock (_sync)
        {
            _generation++; // Drops the host lines queued so far.
            turn = _turnCts;
        }

        Cancel(turn);
        Session.Playout.Clear();
        Session.SetThinking(false); // Straight back to listening; the cut turn unwinds behind.
    }

    public override async Task StopAsync()
    {
        _turns.Writer.TryComplete();
        if (_recognizer != null)
        {
            _recognizer.OnSpeechStarted -= HandleSpeechStarted;
            _recognizer.OnUtterance -= HandleUtterance;
        }

        Interrupt();
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (Exception excp)
        {
            Session.Logger.LogDebug(excp, "Conversation loop ended with an error.");
        }

        while (_turns.Reader.TryRead(out var turn))
        {
            (turn as SayTurn)?.Done.TrySetResult(false);
        }

        // The recogniser holds this call's state: it's the session's to dispose.
        try
        {
            _recognizer?.Dispose();
        }
        catch (Exception excp)
        {
            Session.Logger.LogWarning(excp, "Speech recogniser failed to dispose.");
        }
    }

    private void HandleSpeechStarted()
    {
        if (!Session.IsPaused)
        {
            Interrupt(); // Barge-in.
        }
    }

    private void HandleUtterance(string text)
    {
        if (Session.IsPaused || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // Talking over the agent cuts it off even when the recogniser can't
        // detect speech onset; the reply then answers everything said.
        Interrupt();
        _turns.Writer.TryWrite(new CallerTurn(text.Trim()));
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var turn in _turns.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                switch (turn)
                {
                    case CallerTurn caller:
                        AddCallerLine(caller.Text);

                        // Lines that piled up while the last reply was being cut off are
                        // answered together.
                        while (_turns.Reader.TryPeek(out var next) && next is CallerTurn more)
                        {
                            _turns.Reader.TryRead(out _);
                            AddCallerLine(more.Text);
                        }

                        await ReplyAsync(cancellationToken).ConfigureAwait(false);
                        break;

                    case SayTurn say:
                        bool current;
                        lock (_sync)
                        {
                            current = say.Generation == _generation;
                        }

                        if (!current || say.Cancellation.IsCancellationRequested)
                        {
                            say.Done.TrySetResult(false);
                            break;
                        }

                        await SayLineAsync(say, cancellationToken).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception excp)
        {
            Session.Fail(excp);
        }
    }

    private void AddCallerLine(string text)
    {
        _history.Add(new ChatMessage(ChatRole.User, text));
        Session.AddTranscriptLine(new TranscriptLine(TranscriptSpeaker.Caller, text));
    }

    /// <summary>Answers the caller: model, tools, synthesis and playout, until done or cut off.</summary>
    private async Task ReplyAsync(CancellationToken sessionToken)
    {
        var turn = BeginTurn(sessionToken, default);
        var token = turn.Token;
        Session.SetThinking(true);

        var utterance = Session.Playout.Enqueue();
        var sentences = Channel.CreateUnbounded<(int Index, string Text)>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var generated = new List<string>();
        int finalRoundStart = 0;
        bool cut = false;

        void Queue(string sentence)
        {
            sentences.Writer.TryWrite((generated.Count, sentence));
            generated.Add(sentence);
        }

        var synthesis = SynthesizeAsync(sentences.Reader, utterance, token);
        _ = synthesis.ContinueWith(_ => Cancel(turn), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        PlayoutResult result;
        try
        {
            try
            {
                var tools = Session.Tools.Declarations;
                for (int round = 0; ; round++)
                {
                    finalRoundStart = generated.Count;
                    var splitter = new SentenceSplitter();
                    var updates = new List<ChatResponseUpdate>();
                    var options = new ChatOptions { Tools = tools.Count > 0 ? tools.ToList() : null };

                    await foreach (var update in _chat.GetStreamingResponseAsync(_history, options, token)
                        .WithCancellation(token).ConfigureAwait(false))
                    {
                        updates.Add(update);
                        foreach (var sentence in splitter.Append(update.Text))
                        {
                            Queue(sentence);
                        }
                    }

                    var tail = splitter.Flush();
                    if (tail != null)
                    {
                        Queue(tail);
                    }

                    var response = updates.ToChatResponse();
                    var calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
                    if (calls.Count == 0)
                    {
                        break;
                    }

                    // Cut off before any tool ran: drop the calls. The caller may have just
                    // said "no, don't transfer me".
                    token.ThrowIfCancellationRequested();

                    if (round >= MaxToolRounds)
                    {
                        Session.Logger.LogWarning("Reply still calling tools after {Rounds} rounds; stopping.", MaxToolRounds);
                        break;
                    }

                    _history.AddRange(response.Messages);

                    // Once started, tools finish even if the caller barges in (only detaching
                    // stops them), so the history never holds a call without its result.
                    var results = new List<AIContent>(calls.Count);
                    foreach (var call in calls)
                    {
                        results.Add(await Session.Tools.RunAsync(call, sessionToken).ConfigureAwait(false));
                    }
                    _history.Add(new ChatMessage(ChatRole.Tool, results));

                    if (token.IsCancellationRequested)
                    {
                        cut = true;
                        finalRoundStart = generated.Count;
                        break;
                    }
                }

                sentences.Writer.TryComplete();
                await synthesis.ConfigureAwait(false);
                utterance.Complete();

                // Done thinking once the voice is going (not when synthesis ends, which can
                // be before the first frame and would flick the state back to Listening).
                await utterance.Started.WaitAsync(token).ConfigureAwait(false);
                Session.SetThinking(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested && !sessionToken.IsCancellationRequested)
            {
                cut = true;
            }
            finally
            {
                sentences.Writer.TryComplete();
            }

            if (cut)
            {
                utterance.Abort();
            }

            if (synthesis.IsFaulted)
            {
                await synthesis.ConfigureAwait(false); // The synthesiser died: fail the session.
            }

            result = await utterance.Completion.WaitAsync(sessionToken).ConfigureAwait(false);
        }
        finally
        {
            EndTurn(turn);
            Session.SetThinking(false);
        }

        bool interrupted = cut || result.Aborted;
        int spokenCount = interrupted ? Math.Min(result.MarksStarted, generated.Count) : generated.Count;

        var spoken = string.Join(" ", generated.Take(spokenCount));
        if (spoken.Length > 0)
        {
            Session.AddTranscriptLine(new TranscriptLine(TranscriptSpeaker.Agent, spoken, interrupted));
        }

        // Earlier rounds' text went into the history with their tool calls; this
        // adds what was actually said of the last round.
        var finalSpoken = string.Join(" ", generated.Skip(finalRoundStart).Take(Math.Max(0, spokenCount - finalRoundStart)));
        if (finalSpoken.Length > 0)
        {
            _history.Add(new ChatMessage(ChatRole.Assistant, finalSpoken));
        }
    }

    /// <summary>
    /// Speaks sentences as they arrive. A streaming synthesiser takes them all
    /// over one session; any other is fed one sentence at a time. Each segment
    /// is marked with its sentence, so an interruption knows what was said.
    /// </summary>
    private async Task SynthesizeAsync(ChannelReader<(int Index, string Text)> sentences, PlayoutUtterance utterance, CancellationToken token)
    {
        try
        {
            if (_synthesizer is IStreamingSpeechSynthesizer streaming)
            {
                // The engine's look-ahead is unknown, so a segment is credited to the
                // latest sentence handed over: an interruption may over-report by a sentence.
                var fed = new StrongBox<int>(0);
                await foreach (var segment in streaming.SynthesizeAsync(ReadText(sentences, fed, token), token)
                    .WithCancellation(token).ConfigureAwait(false))
                {
                    utterance.TryWrite(segment, fed.Value);
                }
            }
            else
            {
                await foreach (var (index, text) in sentences.ReadAllAsync(token).ConfigureAwait(false))
                {
                    await foreach (var segment in _synthesizer.SynthesizeAsync(text, token)
                        .WithCancellation(token).ConfigureAwait(false))
                    {
                        utterance.TryWrite(segment, index);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private static async IAsyncEnumerable<string> ReadText(ChannelReader<(int Index, string Text)> sentences, StrongBox<int> fed,
        [EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var (index, text) in sentences.ReadAllAsync(token).ConfigureAwait(false))
        {
            fed.Value = index;
            yield return text;
        }
    }

    /// <summary>Says the host's line as it is.</summary>
    private async Task SayLineAsync(SayTurn say, CancellationToken sessionToken)
    {
        var turn = BeginTurn(sessionToken, say.Cancellation);
        var token = turn.Token;
        Session.SetThinking(true);

        var utterance = Session.Playout.Enqueue();
        PlayoutResult result;
        try
        {
            try
            {
                await foreach (var segment in _synthesizer.SynthesizeAsync(say.Text, token)
                    .WithCancellation(token).ConfigureAwait(false))
                {
                    utterance.TryWrite(segment);
                }
                utterance.Complete();
                await utterance.Started.WaitAsync(token).ConfigureAwait(false);
                Session.SetThinking(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested && !sessionToken.IsCancellationRequested)
            {
                utterance.Abort();
            }

            result = await utterance.Completion.WaitAsync(sessionToken).ConfigureAwait(false);
        }
        finally
        {
            EndTurn(turn);
            Session.SetThinking(false);
        }

        if (result.Started)
        {
            Session.AddTranscriptLine(new TranscriptLine(TranscriptSpeaker.Agent, say.Text, result.Aborted));
            _history.Add(new ChatMessage(ChatRole.Assistant, say.Text));
        }

        if (say.Cancellation.IsCancellationRequested)
        {
            say.Done.TrySetCanceled(say.Cancellation);
        }
        else
        {
            say.Done.TrySetResult(result.Started && !result.Aborted);
        }
    }

    private CancellationTokenSource BeginTurn(CancellationToken sessionToken, CancellationToken extra)
    {
        var cts = extra.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(sessionToken, extra)
            : CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        lock (_sync)
        {
            _turnCts = cts;
        }
        return cts;
    }

    private void EndTurn(CancellationTokenSource cts)
    {
        lock (_sync)
        {
            if (_turnCts == cts)
            {
                _turnCts = null;
            }
        }
        cts.Dispose();
    }

    private static void Cancel(CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
