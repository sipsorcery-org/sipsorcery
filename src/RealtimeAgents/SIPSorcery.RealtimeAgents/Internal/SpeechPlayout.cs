//-----------------------------------------------------------------------------
// Filename: SpeechPlayout.cs
//
// Description: The agent's playout clock. Utterances (a reply, a host line, a
// speech-to-speech response) queue up and play one after another: their audio
// is resampled to the media stream's rate and sent in 20 ms frames in real
// time, and the avatar's mouth is fed alongside, leading the voice by the
// configured amount. Barge-in aborts the utterance playing and everything
// queued behind it at once.
//
// This is the one copy of what each example used to carry its own of
// (LipSyncTtsSpeaker, ElevenLabsStreamingTtsSpeaker in WebRTCMaxHeadroom).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
// 29 Nov 2026  Aaron Clauson   AvatarLead settable, read per utterance.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents;

/// <summary>How an utterance's playout ended.</summary>
/// <param name="Aborted">True when it was cut short (barge-in, interrupt, detach).</param>
/// <param name="Started">True when any of its audio went out.</param>
/// <param name="MarksStarted">How many of its marks (e.g. sentences) had started playing.</param>
internal readonly record struct PlayoutResult(bool Aborted, bool Started, int MarksStarted);

/// <summary>
/// One utterance's audio on its way to the playout clock. The producer writes
/// segments (each tagged with a mark, e.g. its sentence's index) and
/// completes it; <see cref="Completion"/> reports how it played.
/// </summary>
internal sealed class PlayoutUtterance
{
    private readonly Channel<(short[] Pcm, int RateHz, int Mark)> _audio =
        Channel.CreateUnbounded<(short[] Pcm, int RateHz, int Mark)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _abort = new();
    private readonly TaskCompletionSource<PlayoutResult> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _sync = new();
    private bool _playing;
    private bool _aborted;
    private int _marksStarted;

    /// <summary>Completes when the utterance has played out or been aborted.</summary>
    public Task<PlayoutResult> Completion => _done.Task;

    /// <summary>
    /// Completes with true once the utterance's audio starts going out (the
    /// session is then speaking), or with false if it finishes without any.
    /// </summary>
    public Task<bool> Started => _started.Task;

    /// <summary>
    /// Queues a segment. The PCM is copied, so the caller may reuse its buffer.
    /// <paramref name="mark"/> is reported back through
    /// <see cref="PlayoutResult.MarksStarted"/> once the segment starts playing.
    /// </summary>
    public bool TryWrite(AudioSegment segment, int mark = 0)
    {
        if (segment.Pcm16.IsEmpty || segment.SampleRateHz <= 0)
        {
            return true;
        }
        return _audio.Writer.TryWrite((segment.Pcm16.ToArray(), segment.SampleRateHz, mark));
    }

    /// <summary>No more audio is coming: play out what's queued, then finish.</summary>
    public void Complete() => _audio.Writer.TryComplete();

    /// <summary>Stops the utterance at once, whether it's playing or still queued.</summary>
    public void Abort()
    {
        bool finishNow;
        lock (_sync)
        {
            if (_aborted)
            {
                return;
            }
            _aborted = true;
            finishNow = !_playing;
        }

        _audio.Writer.TryComplete();
        _abort.Cancel();
        if (finishNow)
        {
            _started.TrySetResult(false);
            _done.TrySetResult(new PlayoutResult(true, false, 0));
        }
    }

    internal ChannelReader<(short[] Pcm, int RateHz, int Mark)> Reader => _audio.Reader;

    internal CancellationToken AbortToken => _abort.Token;

    /// <summary>Claims the utterance for playing. False if it was aborted while queued.</summary>
    internal bool TryBeginPlayout()
    {
        lock (_sync)
        {
            if (_aborted)
            {
                return false;
            }
            _playing = true;
            return true;
        }
    }

    internal void MarkStarted(int mark)
    {
        lock (_sync)
        {
            _marksStarted = Math.Max(_marksStarted, mark + 1);
        }
    }

    internal void SetStarted() => _started.TrySetResult(true);

    internal void Finish(bool aborted, bool started)
    {
        int marks;
        lock (_sync)
        {
            marks = _marksStarted;
        }
        _started.TrySetResult(false);
        _done.TrySetResult(new PlayoutResult(aborted, started, marks));
    }
}

/// <summary>
/// Plays utterances, one at a time and in order, onto a media stream in real
/// time, driving the avatar's mouth alongside.
/// </summary>
internal sealed class SpeechPlayout
{
    /// <summary>Frame length sent to the media stream.</summary>
    public const int FrameMilliseconds = 20;

    /// <summary>
    /// How far ahead of real time frames may go out: enough to ride out timer
    /// jitter (Windows timers tick at ~15.6 ms) without starving the far end's
    /// jitter buffer, small enough that barge-in still sounds instant.
    /// </summary>
    public static readonly TimeSpan SendAhead = TimeSpan.FromMilliseconds(40);

    private readonly IAgentMediaStream _media;
    private readonly IAvatarMouth? _mouth;
    private long _avatarLeadTicks;
    private readonly ILogger _logger;
    private readonly Channel<PlayoutUtterance> _queue =
        Channel.CreateUnbounded<PlayoutUtterance>(new UnboundedChannelOptions { SingleReader = true });
    private readonly object _sync = new();
    private readonly List<PlayoutUtterance> _pending = new();
    private TaskCompletionSource<bool> _resumed = NewResumed(completed: true);

    public SpeechPlayout(IAgentMediaStream media, IAvatarMouth? mouth, TimeSpan avatarLead, ILogger logger)
    {
        _media = media;
        _mouth = mouth;
        AvatarLead = avatarLead;
        _logger = logger;
    }

    /// <summary>The face's lead over the voice; read at the start of each utterance, so a change applies from the next one.</summary>
    public TimeSpan AvatarLead
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _avatarLeadTicks));
        set => Interlocked.Exchange(ref _avatarLeadTicks, Math.Max(0, value.Ticks));
    }

    /// <summary>Raised with true when an utterance's audio starts going out, false when it has played out or stopped.</summary>
    public event Action<bool>? OnSpeakingChanged;

    /// <summary>Queues a new utterance behind anything already queued.</summary>
    public PlayoutUtterance Enqueue()
    {
        var utterance = new PlayoutUtterance();
        lock (_sync)
        {
            _pending.Add(utterance);
        }
        if (!_queue.Writer.TryWrite(utterance))
        {
            utterance.Abort(); // Stopped.
        }
        return utterance;
    }

    /// <summary>Aborts the utterance playing and everything queued (barge-in).</summary>
    public void Clear()
    {
        PlayoutUtterance[] pending;
        lock (_sync)
        {
            pending = _pending.ToArray();
        }
        foreach (var utterance in pending)
        {
            utterance.Abort();
        }
    }

    /// <summary>While paused, a queued utterance waits rather than starting. Doesn't stop one playing: <see cref="Clear"/> does that.</summary>
    public void SetPaused(bool paused)
    {
        lock (_sync)
        {
            if (paused && _resumed.Task.IsCompleted)
            {
                _resumed = NewResumed(completed: false);
            }
            else if (!paused)
            {
                _resumed.TrySetResult(true);
            }
        }
    }

    /// <summary>Stops taking utterances and aborts what's left.</summary>
    public void Stop()
    {
        _queue.Writer.TryComplete();
        Clear();
    }

    /// <summary>The playout loop. Runs until <see cref="Stop"/> or cancellation.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var utterance in _queue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await PlayAsync(utterance, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    lock (_sync)
                    {
                        _pending.Remove(utterance);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            Stop();
        }
    }

    private async Task PlayAsync(PlayoutUtterance utterance, CancellationToken sessionToken)
    {
        Task resumed;
        lock (_sync)
        {
            resumed = _resumed.Task;
        }
        try
        {
            await resumed.WaitAsync(utterance.AbortToken).WaitAsync(sessionToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            utterance.Finish(aborted: true, started: false);
            return;
        }

        if (!utterance.TryBeginPlayout())
        {
            return; // Aborted while queued; Abort has finished it.
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(sessionToken, utterance.AbortToken);
        var token = linked.Token;

        int outputRate = _media.OutputSampleRateHz;
        int frameSamples = outputRate * FrameMilliseconds / 1000;
        bool reactiveMouth = _mouth != null && !_mouth.PacesAudioInternally;
        var avatarLead = AvatarLead;
        double leadMs = avatarLead.TotalMilliseconds;

        var output = new PcmQueue();
        var marks = new Queue<(long OutputOffset, int Mark)>();
        var mouthAudio = new Queue<(short[] Pcm, int RateHz)>();
        int mouthFrontOffset = 0;
        double mouthMs = 0;
        long outputWritten = 0;
        StreamingResampler? resampler = null;

        bool mouthBegun = false, speaking = false, drained = false;
        long framesSent = 0;
        double gapMs = 0; // Real time the timeline has slipped by when audio arrived late.
        var clock = new Stopwatch();

        void Accept((short[] Pcm, int RateHz, int Mark) item)
        {
            if (!mouthBegun && _mouth != null)
            {
                mouthBegun = true;
                _mouth.BeginSpeech();
            }

            if (resampler == null || resampler.InputRateHz != item.RateHz)
            {
                if (resampler != null)
                {
                    outputWritten += output.Append(resampler.Flush());
                }
                resampler = new StreamingResampler(item.RateHz, outputRate);
            }

            marks.Enqueue((outputWritten, item.Mark));
            outputWritten += output.Append(resampler.Process(item.Pcm));

            if (_mouth != null)
            {
                if (_mouth.PacesAudioInternally)
                {
                    // It buffers and paces itself (an audio-to-video model): give it
                    // everything as soon as it exists so its look-ahead never starves.
                    PushToMouth(item.Pcm, item.RateHz);
                }
                else
                {
                    mouthAudio.Enqueue((item.Pcm, item.RateHz));
                }
            }
        }

        // A reactive mouth (viseme or amplitude heuristics) gets the audio in real
        // time, leadMs ahead of what's sounding, so the face lands in sync once the
        // slower video path reaches the far end.
        void FeedReactiveMouth(double untilMs)
        {
            while (reactiveMouth && mouthMs < untilMs && mouthAudio.Count > 0)
            {
                var (pcm, rate) = mouthAudio.Peek();
                double wanted = Math.Ceiling((untilMs - mouthMs) * rate / 1000.0);
                int count = wanted >= pcm.Length - mouthFrontOffset
                    ? pcm.Length - mouthFrontOffset
                    : Math.Max(1, (int)wanted);
                _mouth!.PushAudio(new ReadOnlySpan<short>(pcm, mouthFrontOffset, count), rate);
                mouthFrontOffset += count;
                mouthMs += count * 1000.0 / rate;
                if (mouthFrontOffset >= pcm.Length)
                {
                    mouthAudio.Dequeue();
                    mouthFrontOffset = 0;
                }
            }
        }

        // Takes in everything that has arrived, so a self-pacing mouth gets audio the
        // moment it exists rather than when playout gets round to it.
        void AcceptAvailable()
        {
            while (utterance.Reader.TryRead(out var item))
            {
                Accept(item);
            }
        }

        try
        {
            while (true)
            {
                AcceptAvailable();
                while (output.Count < frameSamples && !drained)
                {
                    if (!await utterance.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                    {
                        drained = true;
                        if (resampler != null)
                        {
                            outputWritten += output.Append(resampler.Flush());
                        }
                        continue;
                    }

                    if (speaking)
                    {
                        // The producer fell behind and the far end has played everything
                        // sent: carry on from now rather than bursting to catch up.
                        double behind = clock.Elapsed.TotalMilliseconds - (framesSent * FrameMilliseconds + gapMs);
                        if (behind > 0)
                        {
                            gapMs += behind;
                        }
                    }
                    AcceptAvailable();
                }

                if (output.Count == 0)
                {
                    break;
                }

                var frame = output.Take(frameSamples); // Zero-padded at the very end.

                if (!speaking)
                {
                    speaking = true;
                    RaiseSpeakingChanged(true);
                    utterance.SetStarted();
                    if (_mouth != null && _mouth.PacesAudioInternally && avatarLead > TimeSpan.Zero)
                    {
                        // A head start for the slower video path before the voice plays.
                        await Task.Delay(avatarLead, token).ConfigureAwait(false);
                    }
                    clock.Restart();
                }
                else
                {
                    double dueMs = framesSent * FrameMilliseconds + gapMs - SendAhead.TotalMilliseconds;
                    double delayMs = dueMs - clock.Elapsed.TotalMilliseconds;
                    if (delayMs >= 1)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(delayMs), token).ConfigureAwait(false);
                    }
                }

                AcceptAvailable();
                FeedReactiveMouth(clock.Elapsed.TotalMilliseconds - gapMs + leadMs + FrameMilliseconds);

                long frameStart = framesSent * frameSamples;
                while (marks.Count > 0 && marks.Peek().OutputOffset < frameStart + frameSamples)
                {
                    utterance.MarkStarted(marks.Dequeue().Mark);
                }

                _media.SendAudio(new AudioSegment(frame, outputRate));
                framesSent++;
            }

            // Wait out the audio still sounding at the far end, so "speaking" ends
            // when the voice does and the mouth closes with it.
            while (speaking)
            {
                double remainingMs = framesSent * FrameMilliseconds + gapMs - clock.Elapsed.TotalMilliseconds;
                FeedReactiveMouth(clock.Elapsed.TotalMilliseconds - gapMs + leadMs + FrameMilliseconds);
                if (remainingMs < 1)
                {
                    break;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(remainingMs, FrameMilliseconds)), token).ConfigureAwait(false);
            }
            FeedReactiveMouth(double.MaxValue);

            if (mouthBegun)
            {
                _mouth!.EndSpeech();
            }
            utterance.Finish(aborted: false, started: speaking);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (mouthBegun)
            {
                SafeMouth(m => m.AbortSpeech());
            }
            utterance.Finish(aborted: true, started: speaking);
        }
        catch (Exception excp)
        {
            // A media stream or mouth that throws mustn't take the clock down: drop
            // this utterance and carry on with the next.
            _logger.LogError(excp, "Speech playout failed; dropping the utterance.");
            if (mouthBegun)
            {
                SafeMouth(m => m.AbortSpeech());
            }
            utterance.Finish(aborted: true, started: speaking);
        }
        finally
        {
            if (speaking)
            {
                RaiseSpeakingChanged(false);
            }
        }
    }

    private void PushToMouth(short[] pcm, int rateHz)
    {
        int window = Math.Max(1, rateHz * FrameMilliseconds / 1000);
        for (int start = 0; start < pcm.Length; start += window)
        {
            _mouth!.PushAudio(new ReadOnlySpan<short>(pcm, start, Math.Min(window, pcm.Length - start)), rateHz);
        }
    }

    private void SafeMouth(Action<IAvatarMouth> action)
    {
        try
        {
            action(_mouth!);
        }
        catch (Exception excp)
        {
            _logger.LogWarning(excp, "Avatar mouth failed.");
        }
    }

    private void RaiseSpeakingChanged(bool speaking)
    {
        try
        {
            OnSpeakingChanged?.Invoke(speaking);
        }
        catch (Exception excp)
        {
            _logger.LogWarning(excp, "OnSpeakingChanged handler failed.");
        }
    }

    private static TaskCompletionSource<bool> NewResumed(bool completed)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (completed)
        {
            tcs.TrySetResult(true);
        }
        return tcs;
    }

    /// <summary>A first-in first-out run of PCM samples.</summary>
    private sealed class PcmQueue
    {
        private short[] _samples = new short[4096];
        private int _start;
        private int _end;

        public int Count => _end - _start;

        public int Append(short[] pcm)
        {
            if (_end + pcm.Length > _samples.Length)
            {
                int count = Count;
                if (count + pcm.Length > _samples.Length)
                {
                    var grown = new short[Math.Max(_samples.Length * 2, count + pcm.Length)];
                    Array.Copy(_samples, _start, grown, 0, count);
                    _samples = grown;
                }
                else
                {
                    Array.Copy(_samples, _start, _samples, 0, count);
                }
                _start = 0;
                _end = count;
            }
            Array.Copy(pcm, 0, _samples, _end, pcm.Length);
            _end += pcm.Length;
            return pcm.Length;
        }

        /// <summary>Takes <paramref name="count"/> samples, padding with silence if fewer are left.</summary>
        public short[] Take(int count)
        {
            var frame = new short[count];
            int available = Math.Min(count, Count);
            Array.Copy(_samples, _start, frame, 0, available);
            _start += available;
            return frame;
        }
    }
}
