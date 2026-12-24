//-----------------------------------------------------------------------------
// Filename: AudioJitterBuffer.cs
//
// Description: Puts the RTP packets of a received audio stream back in order,
// decodes them, and makes up the audio of the ones lost, for a consumer that
// wants the audio as soon as it can have it, such as a speech recogniser.
//
// History:
// 21 Dec 2026  Tiz             Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Media
{
    /// <summary>What a piece of audio read from an <see cref="AudioJitterBuffer"/> is.</summary>
    public enum AudioFrameKind
    {
        /// <summary>The decoded audio of a received packet.</summary>
        Received,

        /// <summary>Audio made up for lost packets, from the audio before them.</summary>
        Concealed,

        /// <summary>Silence: where the sender sent nothing (a pause) or comfort noise, or a loss longer than 60 ms.</summary>
        Silence,

        /// <summary>The audio of a lost packet, recovered from the redundancy in the packet after it
        /// (OPUS's in-band FEC).</summary>
        Recovered,
    }

    /// <summary>
    /// Takes the RTP packets of one received audio stream as they arrive, and gives out its
    /// decoded audio in order, with nothing missing: each packet as soon as the ones before it
    /// are out, the audio of lost packets made up, and silence where the sender paused. The
    /// audio is never held back to smooth out jitter, so it suits a consumer without a clock
    /// of its own, such as a speech recogniser; a lost packet holds up the ones after it only for
    /// as long as an out of order packet can be late on this stream.
    /// </summary>
    /// <remarks>
    /// <para>Give it every packet of the stream with <see cref="Add(RTPPacket)"/>, from the thread
    /// that receives them, and read the audio with <see cref="Read(Span{short}, out AudioFrameKind)"/>
    /// until it gives none: after each packet, and on a timer of 10 or 20 ms, so that a stall is
    /// filled while it lasts and a speech recogniser sees the time pass.</para>
    /// <para>A missing packet is waited for while out of order packets are seen to arrive late on
    /// this stream (the 95th percentile of how late they came, 20 to 100 ms), then its audio is made up:
    /// by G.729's and OPUS's own concealment, and for the other codecs by a
    /// <see cref="PcmLossConcealer"/>; for a speech recogniser, give it one that fades at once over
    /// 30 ms (<c>new PcmLossConcealer(rate, 0, 30)</c>), which measured fewer word errors. When no
    /// packet comes at all, the time is filled once the next is later than the 95th percentile of
    /// this stream's delays (40 to 200 ms) and none has come for as long: made up audio while the
    /// concealment lasts (60 ms with the codecs' own), then silence, so that a recogniser hears the
    /// pause; after comfort noise the sender is quiet, so it's silence from the start. If the
    /// packets then come after all, their audio follows the fill rather than being dropped: the
    /// reader keeps no clock, so a word late beats a word lost (on a simulated bad mobile network,
    /// a fifth fewer word errors). A packet whose place went to the packets after it is dropped,
    /// and counted in <see cref="LatePackets"/>.</para>
    /// <para>For OPUS, the packet just before one that carries in-band FEC is recovered from it rather
    /// than made up, and comes out as <see cref="AudioFrameKind.Recovered"/>.</para>
    /// <para>A gap in the timestamps comes out as silence for no longer than the time that passed
    /// between the arrivals: beyond that, the sender's timestamps jumped ahead. An out of
    /// order packet whose timestamp isn't between those of its neighbours is placed by its sequence number.</para>
    /// <para>Sequence numbers are unwrapped as RFC 3550 appendix A.1 does: a jump of more than 3000
    /// ahead or 100 behind is taken as the sender starting again only when the next packet
    /// follows on from it. A new SSRC starts the stream again at once; for a second after, packets of
    /// the SSRC before it are late ones, and dropped. Thread-safe.</para>
    /// </remarks>
    public sealed class AudioJitterBuffer
    {
        private const int Capacity = 128;          // Packets held: 2.56 s of 20 ms packets.
        private const int MaxDropout = 3000;       // RFC 3550 A.1.
        private const int MaxMisorder = 100;
        private const int CodecConcealMilliseconds = 60; // Then it's silence.
        private const int PreviousSsrcMilliseconds = 1000;  // After a new SSRC, the old one's packets are late ones.
        private const int G729FrameBytes = 10;     // Less is an Annex B SID frame: comfort noise.

        private static readonly double TicksPerMillisecond = Stopwatch.Frequency / 1000.0;

        private readonly object _lock = new object();
        private readonly AudioEncoder _decoder;
        private readonly PcmLossConcealer _concealer;  // For the codecs that don't conceal themselves.
        private readonly int _samplesPerTick;          // Decoded samples per RTP timestamp unit (2 for G.722).
        private readonly double _rtpTicksPerMillisecond;
        private readonly int _tenMilliseconds;         // In decoded samples.
        private readonly int _audible;                 // Samples into a loss after which it's silence.
        private readonly Slot[] _slots = new Slot[Capacity];
        private readonly ArrivalWindow _arrivals;
        private readonly DelayQuantile _delays = new DelayQuantile();
        private readonly DelayQuantile _reorders = new DelayQuantile();

        private bool _started;
        private uint _ssrc;
        private uint? _previousSsrc;        // The SSRC before the last switch,
        private double _switchMs;           // and when it was.
        private long _highestSeq;           // Extended sequence number of the newest packet.
        private ushort _highestSeq16;       // Its sequence number as sent.
        private long _highestTs;            // Its extended timestamp,
        private uint _highestTs32;          // and as sent.
        private long _jumpSeq = long.MinValue;  // The packet whose timestamp last jumped ahead,
        private long _jumpShift;            // and how much it was moved back: the packets before it weren't.
        private int _probation = -1;        // The sequence number that would confirm a restart.
        private long _nextSeq;              // The packet to give out next.
        private long _playTs;               // The timestamp of the next sample to give out.
        private long _lastTs;               // The timestamp of the last packet given out.
        private long _stallEndTs;           // Where the packet a stall is filling ends; it comes out without waiting again.
        private double _lastArrivalMs;      // When the newest packet came.
        private int _packetTicks;           // The last packet's duration, in timestamp units.
        private int _concealed;             // Samples made up in a row, up to _audible.
        private bool _comfortNoise;         // The last packet given out was comfort noise.
        private double _windowStart = double.NaN;  // Of the 500 ms in which the largest delay is taken.
        private double _windowMax;

        /// <summary>
        /// Makes a jitter buffer for one stream of the given format.
        /// </summary>
        /// <param name="format">The format of the stream's audio packets. Packets of other payload
        /// types (comfort noise) are taken as silence.</param>
        /// <param name="decoder">The decoder to use, which must decode only this stream; one is made if null.</param>
        /// <param name="concealer">What makes up lost audio for the codecs that don't do it themselves
        /// (all but G.729 and OPUS), at the format's clock rate; one with Appendix I's settings is made if null.</param>
        public AudioJitterBuffer(AudioFormat format, AudioEncoder decoder = null, PcmLossConcealer concealer = null)
        {
            if (format.RtpClockRate <= 0 || format.ClockRate % format.RtpClockRate != 0)
            {
                throw new ArgumentException($"The format's clock rate {format.ClockRate} is not a multiple of its RTP clock rate {format.RtpClockRate}.", nameof(format));
            }

            Format = format;
            _decoder = decoder ?? new AudioEncoder(includeLinearFormats: true, includeOpus: true);
            _samplesPerTick = format.ClockRate / format.RtpClockRate;
            _rtpTicksPerMillisecond = format.RtpClockRate / 1000.0;
            _tenMilliseconds = format.ClockRate / 100;
            _packetTicks = format.RtpClockRate / 50;
            _arrivals = new ArrivalWindow(format.RtpClockRate);
            if (format.Codec != AudioCodecsEnum.G729 && format.Codec != AudioCodecsEnum.OPUS)
            {
                if (concealer != null && concealer.SampleRate != format.ClockRate)
                {
                    throw new ArgumentException($"The concealer's rate {concealer.SampleRate} is not the format's {format.ClockRate}.", nameof(concealer));
                }
                _concealer = concealer ?? new PcmLossConcealer(format.ClockRate);
                _audible = _concealer.AudibleSamples;
            }
            else
            {
                _audible = CodecConcealMilliseconds * format.ClockRate / 1000;
            }
        }

        /// <summary>The format of the stream.</summary>
        public AudioFormat Format { get; }

        /// <summary>The rate of the decoded audio, in samples a second.</summary>
        public int SampleRate => Format.ClockRate;

        /// <summary>Packets given out as audio.</summary>
        public long ReceivedPackets { get; private set; }

        /// <summary>Packets that came after the packets following them had been given out, and were dropped.</summary>
        public long LatePackets { get; private set; }

        /// <summary>Packets that came twice.</summary>
        public long DuplicatePackets { get; private set; }

        /// <summary>Packets that never came, whose audio was made up or recovered.</summary>
        public long LostPackets { get; private set; }

        /// <summary>Of the lost packets, those whose audio was recovered from the packet after them.</summary>
        public long RecoveredPackets { get; private set; }

        /// <summary>Packets dropped as out of sequence, as the first of a restart not confirmed, or as late
        /// ones of the SSRC before a switch.</summary>
        public long DiscardedPackets { get; private set; }

        /// <summary>Times the stream started again: a new SSRC, a confirmed jump of its sequence numbers, or an overflow.</summary>
        public long Restarts { get; private set; }

        /// <summary>Samples of made up audio given out.</summary>
        public long ConcealedSamples { get; private set; }

        /// <summary>Samples of silence given out.</summary>
        public long SilenceSamples { get; private set; }

        /// <summary>How long a missing packet is waited for now, in ms.</summary>
        public double ReorderWaitMilliseconds { get { lock (_lock) { return ReorderWait(); } } }

        /// <summary>How late the next packet may be before its time is filled, in ms.</summary>
        public double StallWaitMilliseconds { get { lock (_lock) { return StallWait(); } } }

        /// <summary>Takes a received packet of the stream, arrived now.</summary>
        public void Add(RTPPacket packet)
        {
            var header = packet.Header;
            Add(header.SyncSource, header.SequenceNumber, header.Timestamp, header.PayloadType,
                packet.GetPayloadSegment(0, (int)packet.GetPayloadLength()), Stopwatch.GetTimestamp());
        }

        /// <summary>Takes a received packet of the stream.</summary>
        /// <param name="ssrc">The packet's synchronisation source.</param>
        /// <param name="sequenceNumber">Its sequence number.</param>
        /// <param name="timestamp">Its RTP timestamp.</param>
        /// <param name="payloadType">Its payload type.</param>
        /// <param name="payload">Its payload, which is copied.</param>
        /// <param name="arrival">When it arrived, as a <see cref="Stopwatch.GetTimestamp"/> value.</param>
        public void Add(uint ssrc, ushort sequenceNumber, uint timestamp, int payloadType, ReadOnlySpan<byte> payload, long arrival)
        {
            lock (_lock)
            {
                double arrivalMs = arrival / TicksPerMillisecond;
                long seq;
                if (_started && ssrc != _ssrc && ssrc == _previousSsrc && arrivalMs - _switchMs < PreviousSsrcMilliseconds)
                {
                    // A late packet of the stream before the switch: starting again for it would put old audio after new.
                    DiscardedPackets++;
                    return;
                }
                if (!_started || ssrc != _ssrc)
                {
                    if (_started)
                    {
                        _previousSsrc = _ssrc;
                        _switchMs = arrivalMs;
                    }
                    Restart(ssrc, sequenceNumber, timestamp, keepHeld: true);
                    seq = _highestSeq;
                }
                else
                {
                    int delta = (short)(sequenceNumber - _highestSeq16);
                    if (delta > MaxDropout || delta < -MaxMisorder)
                    {
                        if (sequenceNumber != _probation)
                        {
                            // Perhaps the sender started again: the next packet will tell.
                            _probation = (ushort)(sequenceNumber + 1);
                            DiscardedPackets++;
                            return;
                        }
                        Restart(ssrc, sequenceNumber, timestamp, keepHeld: true);
                        seq = _highestSeq;
                    }
                    else
                    {
                        seq = _highestSeq + delta;
                    }
                }
                _probation = -1;

                if (seq < _nextSeq)
                {
                    LatePackets++;
                    return;
                }
                if (seq - _nextSeq >= Capacity)
                {
                    // Far more held than a reader could have let pile up: start again from here.
                    Restart(ssrc, sequenceNumber, timestamp, keepHeld: false);
                    seq = _highestSeq;
                }

                long ts;
                if (seq > _highestSeq)
                {
                    long step = (int)(timestamp - _highestTs32);
                    // The timestamps move on by no more than the packets in between and the time that passed: a
                    // real pause has been filled as it happened, and further ahead the sender's timestamps jumped.
                    long most = (seq - _highestSeq) * _packetTicks + (long)(Math.Max(0, arrivalMs - _lastArrivalMs) * _rtpTicksPerMillisecond);
                    if (step > most)
                    {
                        _jumpSeq = seq;
                        _jumpShift = most - step;
                        step = most;
                    }
                    ts = _highestTs + step;
                    _highestSeq = seq;
                    _highestSeq16 = sequenceNumber;
                    _highestTs = ts;
                    _highestTs32 = timestamp;
                }
                else
                {
                    ts = _highestTs + (int)(timestamp - _highestTs32);
                    if (seq < _jumpSeq)
                    {
                        ts -= _jumpShift;   // From before the jump: on the timestamps as they were.
                    }
                }

                ref var slot = ref _slots[seq & (Capacity - 1)];
                if (slot.Used && slot.Seq == seq)
                {
                    DuplicatePackets++;
                    return;
                }

                _lastArrivalMs = arrivalMs;
                if (seq < _highestSeq)
                {
                    // Out of order: how long after the packets behind it did it come?
                    for (long after = seq + 1; after <= _highestSeq; after++)
                    {
                        ref var next = ref _slots[after & (Capacity - 1)];
                        if (next.Used && next.Seq == after)
                        {
                            _reorders.Add(arrivalMs - next.ArrivalMs);
                            // A timestamp not between those of its neighbours would be read as a pause, before this
                            // packet or after it, however far off it is: the sequence number gives its place.
                            long previousTs = TsBefore(seq);
                            if (ts < previousTs || ts > next.Ts)
                            {
                                ts = Math.Max(previousTs, next.Ts - (after - seq) * _packetTicks);
                            }
                            break;
                        }
                    }
                }
                AddDelay(ts, arrivalMs);

                slot.Used = true;
                slot.Seq = seq;
                slot.Ts = ts;
                slot.ArrivalMs = arrivalMs;
                slot.IsAudio = payloadType == Format.FormatID &&
                    !(Format.Codec == AudioCodecsEnum.G729 && payload.Length < G729FrameBytes);
                if (slot.Payload == null || slot.Payload.Length < payload.Length)
                {
                    slot.Payload = new byte[payload.Length];
                }
                payload.CopyTo(slot.Payload);
                slot.Length = payload.Length;
            }
        }

        /// <summary>Gives out the next piece of audio, if it's due now.</summary>
        /// <param name="output">Where to put it; room for the longest packet the stream has (up to 120 ms). A
        /// packet without room is kept, and the read throws.</param>
        /// <param name="kind">What the audio is.</param>
        /// <returns>How many samples were put in <paramref name="output"/>: 0 if none are due yet.</returns>
        public int Read(Span<short> output, out AudioFrameKind kind) => Read(Stopwatch.GetTimestamp(), output, out kind);

        /// <summary>Gives out the next piece of audio, if it's due at the given time.</summary>
        /// <param name="now">The time, as a <see cref="Stopwatch.GetTimestamp"/> value.</param>
        /// <param name="output">Where to put it; room for the longest packet the stream has (up to 120 ms). A
        /// packet without room is kept, and the read throws.</param>
        /// <param name="kind">What the audio is.</param>
        /// <returns>How many samples were put in <paramref name="output"/>: 0 if none are due yet.</returns>
        public int Read(long now, Span<short> output, out AudioFrameKind kind)
        {
            kind = AudioFrameKind.Silence;
            lock (_lock)
            {
                if (!_started)
                {
                    return 0;
                }

                double nowMs = now / TicksPerMillisecond;
                while (true)
                {
                    ref var head = ref _slots[_nextSeq & (Capacity - 1)];
                    if (head.Used && head.Seq == _nextSeq)
                    {
                        if (head.Ts > _playTs)
                        {
                            // Nothing lost, yet a gap in time: the sender paused.
                            return Silence(Math.Min(head.Ts - _playTs, MaxTicks(output)), output, out kind);
                        }
                        if (head.Ts < _playTs)
                        {
                            // It came after its time was filled. The reader keeps no clock, so it gets the
                            // audio after the fill rather than losing it: a word late, not a word missing.
                            _playTs = _stallEndTs = head.Ts;
                        }

                        if (!head.IsAudio)
                        {
                            head.Used = false;
                            _nextSeq++;
                            _lastTs = head.Ts;
                            _comfortNoise = true;   // Silence until the next packet.
                            continue;
                        }

                        int written = Decoded(ref head, output);
                        if (written == 0)
                        {
                            _comfortNoise = true;   // Nothing in it.
                            continue;
                        }
                        ReceivedPackets++;
                        kind = AudioFrameKind.Received;
                        return written;
                    }

                    if (FirstHeldAfterHead() is long held)
                    {
                        ref var next = ref _slots[held & (Capacity - 1)];
                        if (nowMs < next.ArrivalMs + ReorderWait())
                        {
                            return 0;
                        }
                        long missing = next.Ts - _playTs;
                        if (missing <= 0)
                        {
                            LostPackets += held - _nextSeq;
                            _nextSeq = held;
                            continue;
                        }

                        // OPUS's in-band FEC: the packet after a loss can carry the lost audio again, at a lower
                        // bitrate. That last stretch is recovered, and any time before it concealed.
                        var nextPayload = next.Payload.AsSpan(0, next.Length);
                        long recoverable = AudioEncoder.RecoverableSampleCount(nextPayload, Format) / _samplesPerTick;
                        if (recoverable > 0 && missing == recoverable && missing <= MaxTicks(output))
                        {
                            var recovered = output.Slice(0, (int)(missing * _samplesPerTick));
                            if (_decoder.TryRecoverAudio(Format, nextPayload, recovered))
                            {
                                LostPackets += held - _nextSeq;
                                RecoveredPackets++;
                                _nextSeq = held;
                                _playTs = next.Ts;
                                _concealed = 0;
                                _comfortNoise = false;
                                kind = AudioFrameKind.Recovered;
                                return recovered.Length;
                            }
                        }
                        long fill = recoverable > 0 && missing > recoverable ? missing - recoverable : missing;
                        int made = Conceal(Math.Min(fill, MaxTicks(output)), output, out kind);
                        if (_playTs >= next.Ts)
                        {
                            LostPackets += held - _nextSeq;
                            _nextSeq = held;
                        }
                        return made;
                    }

                    // Nothing held: fill the time once the next packet is later than this stream's packets get,
                    // and none has come for as long.
                    if (_playTs >= _stallEndTs &&
                        (!_arrivals.HasReference ||
                         nowMs < Math.Max(_arrivals.Expected(_playTs), _lastArrivalMs) + StallWait()))
                    {
                        return 0;
                    }
                    if (_playTs >= _stallEndTs)
                    {
                        _stallEndTs = _playTs + _packetTicks;
                    }
                    return Conceal(Math.Min(_stallEndTs - _playTs, MaxTicks(output)), output, out kind);
                }
            }
        }

        // Starts the stream again at this packet. Kept, the packets held still come out first, and
        // the new ones follow on after the newest of them; otherwise they are dropped.
        private void Restart(uint ssrc, ushort sequenceNumber, uint timestamp, bool keepHeld)
        {
            long seq = sequenceNumber, ts = timestamp;
            if (_started)
            {
                Restarts++;
                seq = _highestSeq + 1;
                ts = Math.Max(_playTs, _highestTs + _packetTicks);
            }
            if (!keepHeld || !_started)
            {
                for (int i = 0; i < Capacity; i++)
                {
                    _slots[i].Used = false;
                }
                _nextSeq = seq;
                _playTs = ts;
            }
            _started = true;
            _ssrc = ssrc;
            _highestSeq = seq;
            _highestSeq16 = sequenceNumber;
            _highestTs = ts;
            _highestTs32 = timestamp;
            _probation = -1;
        }

        // Takes the head packet off and decodes it straight into output. One without room stays where it is.
        private int Decoded(ref Slot slot, Span<short> output)
        {
            var payload = slot.Payload.AsSpan(0, slot.Length);
            int count = AudioEncoder.DecodedSampleCount(payload, Format);
            if (count > output.Length)
            {
                throw new ArgumentException($"The output has room for {output.Length} samples, a packet decodes to {count}.", nameof(output));
            }
            slot.Used = false;
            _nextSeq++;
            _lastTs = slot.Ts;
            int decoded = _decoder.DecodeAudio(payload, Format, output);
            if (decoded == 0)
            {
                return 0;
            }

            var due = output.Slice(0, decoded);
            _concealer?.Process(due, due);  // In place: it reads each piece before it writes it.
            _packetTicks = decoded / _samplesPerTick;
            _playTs = slot.Ts + _packetTicks;
            _concealed = 0;
            _comfortNoise = false;
            return decoded;
        }

        private int Conceal(long ticks, Span<short> output, out AudioFrameKind kind)
        {
            if (_comfortNoise)
            {
                return Silence(ticks, output, out kind);    // The sender is quiet: nothing to carry on.
            }
            int count = (int)(ticks * _samplesPerTick);
            bool silent = _concealed >= _audible;
            if (!silent)
            {
                count = (int)Math.Min(count, _audible - _concealed);  // A frame is all made up audio or all silence.
            }
            if (_concealer == null && count >= _tenMilliseconds)
            {
                count -= count % _tenMilliseconds;  // The codecs conceal whole 10 ms frames.
            }
            var made = output.Slice(0, count);
            if (_concealer != null)
            {
                _concealer.Conceal(made);
            }
            else if (silent || count % _tenMilliseconds != 0 || !_decoder.TryConcealAudio(Format, made))
            {
                made.Clear();
            }

            _concealed = Math.Min(_audible, _concealed + count);
            _playTs += count / _samplesPerTick;
            if (silent)
            {
                SilenceSamples += count;
                kind = AudioFrameKind.Silence;
            }
            else
            {
                ConcealedSamples += count;
                kind = AudioFrameKind.Concealed;
            }
            return count;
        }

        private int Silence(long ticks, Span<short> output, out AudioFrameKind kind)
        {
            int count = (int)(ticks * _samplesPerTick);
            // Through the concealer, so that made up audio before it crossfades into the silence.
            if (_concealer != null)
            {
                Span<short> quiet = stackalloc short[Math.Min(count, 960)];
                quiet.Clear();
                for (int done = 0; done < count; done += quiet.Length)
                {
                    int piece = Math.Min(quiet.Length, count - done);
                    _concealer.Process(quiet.Slice(0, piece), output.Slice(done, piece));
                }
            }
            else
            {
                output.Slice(0, count).Clear();
            }
            _playTs += ticks;
            SilenceSamples += count;
            kind = AudioFrameKind.Silence;
            return count;
        }

        private long? FirstHeldAfterHead()
        {
            for (long seq = _nextSeq + 1; seq <= _highestSeq; seq++)
            {
                ref var slot = ref _slots[seq & (Capacity - 1)];
                if (slot.Used && slot.Seq == seq)
                {
                    return seq;
                }
            }
            return null;
        }

        // The timestamp of the packet before this one: the nearest held, or else the last given out.
        private long TsBefore(long seq)
        {
            for (long before = seq - 1; before >= _nextSeq; before--)
            {
                ref var slot = ref _slots[before & (Capacity - 1)];
                if (slot.Used && slot.Seq == before)
                {
                    return slot.Ts;
                }
            }
            return _lastTs;
        }

        private long MaxTicks(Span<short> output) => output.Length / _samplesPerTick;

        // The largest delay in each 500 ms goes into the histogram, as WebRTC's NetEq does.
        private void AddDelay(long ts, double arrivalMs)
        {
            double delay = _arrivals.Add(ts, arrivalMs);
            if (double.IsNaN(_windowStart))
            {
                _windowStart = arrivalMs;
            }
            _windowMax = Math.Max(_windowMax, delay);
            if (arrivalMs - _windowStart >= 500)
            {
                _delays.Add(_windowMax);
                _windowStart = arrivalMs;
                _windowMax = 0;
            }
        }

        private double ReorderWait() => _reorders.Count == 0 ? 20 : Math.Min(100, Math.Max(20, _reorders.Quantile(0.95)));

        private double StallWait() => _delays.Count == 0 ? 60 : Math.Min(200, Math.Max(40, _delays.Quantile(0.95)));

        private struct Slot
        {
            public bool Used;
            public bool IsAudio;
            public long Seq;
            public long Ts;
            public double ArrivalMs;
            public byte[] Payload;
            public int Length;              // Of the payload: the array is as long as the longest packet the slot has held.
        }

        /// <summary>
        /// The smallest offset between arrival and timestamp over the last 2 s of the stream's time:
        /// the packet that came quickest, which the delay of the others is measured from.
        /// </summary>
        private sealed class ArrivalWindow
        {
            private const int Size = 512;
            private readonly double _ticksPerMillisecond;
            private readonly long[] _ts = new long[Size];
            private readonly double[] _offset = new double[Size];
            private int _first, _count;

            public ArrivalWindow(int rtpClockRate) => _ticksPerMillisecond = rtpClockRate / 1000.0;

            public bool HasReference => _count > 0;

            // When a sample with this timestamp is expected, by the quickest packet's offset.
            public double Expected(long ts) => ts / _ticksPerMillisecond + _offset[_first];

            // Adds a packet and gives its delay, in ms, against the quickest of the last 2 s.
            public double Add(long ts, double arrivalMs)
            {
                double offset = arrivalMs - ts / _ticksPerMillisecond;
                // A deque of rising offsets: drop those that this packet beats.
                while (_count > 0 && _offset[(_first + _count - 1) % Size] >= offset)
                {
                    _count--;
                }
                if (_count == Size)
                {
                    _first = (_first + 1) % Size;
                    _count--;
                }
                int at = (_first + _count) % Size;
                _ts[at] = ts;
                _offset[at] = offset;
                _count++;
                while (_count > 1 && ts - _ts[_first] > 2000 * _ticksPerMillisecond)
                {
                    _first = (_first + 1) % Size;
                    _count--;
                }
                return offset - _offset[_first];
            }
        }

        /// <summary>
        /// A quantile of delays that forgets slowly, as WebRTC NetEq's histogram does: 5 ms buckets up to
        /// a second, each value weighing 1.7% of the whole once settled, more while there are few.
        /// </summary>
        private sealed class DelayQuantile
        {
            private const double BucketMilliseconds = 5;
            private const double Forget = 0.983;
            private readonly double[] _buckets = new double[200];

            public long Count { get; private set; }

            public void Add(double milliseconds)
            {
                double forget = Math.Max(0, Math.Min(Forget, 1 - 2.0 / (Count + 1)));
                for (int i = 0; i < _buckets.Length; i++)
                {
                    _buckets[i] *= forget;
                }
                int bucket = (int)Math.Min(_buckets.Length - 1, Math.Max(0, milliseconds / BucketMilliseconds));
                _buckets[bucket] += 1 - forget;
                Count++;
            }

            // The upper edge of the bucket in which the quantile falls.
            public double Quantile(double quantile)
            {
                double total = 0;
                foreach (var b in _buckets)
                {
                    total += b;
                }
                double sum = 0;
                for (int i = 0; i < _buckets.Length; i++)
                {
                    sum += _buckets[i];
                    if (sum >= quantile * total)
                    {
                        return (i + 1) * BucketMilliseconds;
                    }
                }
                return _buckets.Length * BucketMilliseconds;
            }
        }
    }
}
