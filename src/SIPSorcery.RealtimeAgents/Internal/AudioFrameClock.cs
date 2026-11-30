//-----------------------------------------------------------------------------
// Filename: AudioFrameClock.cs
//
// Description: A continuous outbound audio clock for a media stream: sends a
// 20 ms frame every 20 ms, speech when the session has written some and
// silence otherwise. RTP wants a steady stream: with bursty audio the
// browser's jitter buffer and the RTCP A/V sync wander, and lip-sync drifts
// over successive utterances (seen in WebRTCMaxHeadroom).
//
// The session already paces speech in real time, at most 40 ms ahead; that
// lead becomes this clock's queue, so the queue normally holds 20-60 ms and
// speech goes out on one timeline with the silence around it.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created, for the peer connection adapter.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents.Internal;

/// <summary>
/// Sends one frame of audio per frame period on its own thread: queued speech,
/// padded with silence. <see cref="Pump"/> is the clock's step, and tests drive
/// it directly with a made-up elapsed time.
/// </summary>
internal sealed class AudioFrameClock : IDisposable
{
    public const int FrameMilliseconds = 20;

    /// <summary>After a stall (GC, a debugger) send at most this many frames at once, then carry on from now.</summary>
    internal const int MaxCatchUpFrames = 5;

    /// <summary>The queue's cap; beyond it the oldest speech is dropped, so latency stays bounded.</summary>
    internal const int MaxQueuedMilliseconds = 200;

    private readonly Action<short[], int> _sendFrame;
    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly ManualResetEventSlim _stop = new(false);

    private short[] _ring = Array.Empty<short>();
    private int _head;
    private int _count;
    private int _rateHz;
    private int _frameSamples;
    private long _framesSent;
    private bool _overflowing;
    private Thread? _thread;

    /// <param name="sampleRateHz">The rate of the PCM written and sent.</param>
    /// <param name="sendFrame">Sends one frame (PCM, its rate); called on the clock's thread, in order.</param>
    /// <param name="logger">Where overflows and stalls are logged.</param>
    public AudioFrameClock(int sampleRateHz, Action<short[], int> sendFrame, ILogger logger)
    {
        _sendFrame = sendFrame;
        _logger = logger;
        SetSampleRate(sampleRateHz);
    }

    public int SampleRateHz
    {
        get { lock (_lock) { return _rateHz; } }
    }

    public bool IsRunning => _thread != null;

    /// <summary>Samples of speech waiting to be sent.</summary>
    public int QueuedSamples
    {
        get { lock (_lock) { return _count; } }
    }

    /// <summary>Changes the rate (the negotiated format changed). Drops anything queued.</summary>
    public void SetSampleRate(int sampleRateHz)
    {
        if (sampleRateHz <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRateHz));
        }

        lock (_lock)
        {
            if (sampleRateHz == _rateHz)
            {
                return;
            }

            _rateHz = sampleRateHz;
            _frameSamples = sampleRateHz * FrameMilliseconds / 1000;
            _ring = new short[sampleRateHz * MaxQueuedMilliseconds / 1000];
            _head = 0;
            _count = 0;
        }
    }

    /// <summary>Queues speech at <see cref="SampleRateHz"/> to go out on the next frames.</summary>
    public void Write(ReadOnlySpan<short> pcm)
    {
        lock (_lock)
        {
            int capacity = _ring.Length;
            if (pcm.Length > capacity)
            {
                pcm = pcm.Slice(pcm.Length - capacity);
            }

            int overflow = _count + pcm.Length - capacity;
            if (overflow > 0)
            {
                _head = (_head + overflow) % capacity;
                _count -= overflow;
                if (!_overflowing)
                {
                    _overflowing = true;
                    _logger.LogWarning("Agent speech is arriving faster than real time; dropping the oldest {Ms} ms.",
                        overflow * 1000 / _rateHz);
                }
            }
            else
            {
                _overflowing = false;
            }

            int tail = (_head + _count) % capacity;
            int first = Math.Min(pcm.Length, capacity - tail);
            pcm.Slice(0, first).CopyTo(_ring.AsSpan(tail));
            pcm.Slice(first).CopyTo(_ring);
            _count += pcm.Length;
        }
    }

    /// <summary>Drops queued speech; silence goes out from the next frame.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _head = 0;
            _count = 0;
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_thread != null)
            {
                return;
            }

            _stop.Reset();
            _framesSent = 0;
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "agent-audio-clock",
                Priority = ThreadPriority.AboveNormal,
            };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_lock)
        {
            thread = _thread;
            _thread = null;
        }

        if (thread == null)
        {
            return;
        }

        _stop.Set();
        if (thread != Thread.CurrentThread)
        {
            thread.Join();
        }

        Clear();
    }

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    /// <summary>
    /// Sends every frame due by <paramref name="elapsed"/> (frame n is due at
    /// n × 20 ms) and returns how many went out.
    /// </summary>
    internal int Pump(TimeSpan elapsed)
    {
        List<short[]>? frames = null;
        int rate;

        lock (_lock)
        {
            rate = _rateHz;
            long due = (long)(elapsed.TotalMilliseconds / FrameMilliseconds) + 1;
            long behind = due - _framesSent;
            if (behind <= 0)
            {
                return 0;
            }

            if (behind > MaxCatchUpFrames)
            {
                _logger.LogDebug("Audio clock stalled for {Ms} ms; skipping ahead.", (behind - 1) * FrameMilliseconds);
                _framesSent = due - MaxCatchUpFrames;
                behind = MaxCatchUpFrames;
            }

            frames = new List<short[]>((int)behind);
            for (int i = 0; i < behind; i++)
            {
                var frame = new short[_frameSamples];
                int take = Math.Min(_count, _frameSamples);
                int first = Math.Min(take, _ring.Length - _head);
                _ring.AsSpan(_head, first).CopyTo(frame);
                _ring.AsSpan(0, take - first).CopyTo(frame.AsSpan(first));
                _head = _ring.Length > 0 ? (_head + take) % _ring.Length : 0;
                _count -= take;
                frames.Add(frame);
            }

            _framesSent += behind;
        }

        foreach (var frame in frames)
        {
            try
            {
                _sendFrame(frame, rate);
            }
            catch (Exception excp)
            {
                _logger.LogWarning(excp, "Failed to send an audio frame.");
            }
        }

        return frames.Count;
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        while (!_stop.IsSet)
        {
            Pump(clock.Elapsed);

            long nextDueMs;
            lock (_lock)
            {
                nextDueMs = _framesSent * FrameMilliseconds;
            }

            int waitMs = (int)Math.Max(1, nextDueMs - clock.ElapsedMilliseconds);
            _stop.Wait(waitMs);
        }
    }
}
