using Concentus;
using Concentus.Enums;
using Concentus.Structs;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Opus for a call's audio, with Concentus (the managed libopus the library already carries), so
/// a call fits a weak mobile uplink: 24 kbit/s of wideband speech where G.722 takes 64, with
/// in-band FEC, and packets of 40 or 60 ms when the far end's reports show trouble (README.md,
/// <em>Opus</em>; PLAN.md section 2 says why Concentus rather than AudioToolbox).
/// </summary>
/// <remarks>
/// <para>Both ways at 16 kHz mono, the rate the rest of the phone's audio runs at (the microphone
/// is resampled to it, and the speaker side plays it): the encoder makes SILK wideband, which is
/// what Opus does at these rates anyway, and the decoder gives 16 kHz whatever was sent. The RTP
/// clock is 48 kHz, as RFC 7587 has it.</para>
/// <para>What arrives is decoded in sequence order. A gap in the sequence numbers is filled when
/// the next packet comes: its in-band FEC gives the frame before it, Opus's own concealment the
/// frames before that (up to 60 ms), each written into the jitter buffer where it belongs. A
/// packet older than one already decoded (reordered, or a gap already filled) is dropped: the
/// decoder can't go back.</para>
/// <para>Not thread-safe: <see cref="CallAudio"/> encodes under its send lock and decodes under its
/// receive lock.</para>
/// </remarks>
public sealed class OpusAudio : IDisposable
{
    /// <summary>The rate the phone encodes and decodes Opus at.</summary>
    public const int Rate = 16000;
    /// <summary>Opus's RTP clock (RFC 7587).</summary>
    public const int RtpClockRate = 48000;
    /// <summary>The RTP payload type the phone offers it on, as browsers and the desktop do.</summary>
    public const int PayloadType = 111;

    /// <summary>
    /// The encoder's complexity, 0–10: what libwebrtc uses on phones. On a PC, Concentus encodes a
    /// second of speech in about 4.5 ms at 0–2, 9 at 5 and 15 at 8–10 (G.722: 1.7); Bench.cs
    /// times it on the phone.
    /// </summary>
    public const int Complexity = 5;
    /// <summary>The bitrate normally, in bits a second: 60-byte packets at 20 ms.</summary>
    public const int NormalBitrate = 24000;
    /// <summary>
    /// The bitrate while the far end's reports show trouble: the least that keeps FEC at wideband.
    /// At 16 kbit/s Concentus leaves FEC out whatever it's told.
    /// </summary>
    public const int TroubleBitrate = 20000;
    /// <summary>
    /// The loss the encoder's told to expect at least, with FEC on: at 0 it puts no FEC in, and a
    /// burst of loss on a mobile network comes before the reports that would show it.
    /// </summary>
    public const int MinLossPercent = 5;
    private const int MaxLossPercent = 25;   // Beyond this, more FEC doesn't change what libopus does.
    private const int MaxConcealMs = 60;     // Opus's concealment for a gap: further back, the jitter buffer's.
    private const int SamplesPerRtpUnit = RtpClockRate / Rate;   // 3.

    /// <summary>
    /// What the phone offers: what it wants sent to it. Mono at up to 16 kHz (the speaker side plays
    /// 16 kHz, so anything above 8 kHz would be thrown away; libwebrtc sends 20 kbit/s wideband for
    /// it, where it sends 32 kbit/s fullband otherwise), and FEC, which it decodes.
    /// </summary>
    public static AudioFormat Format => new(PayloadType, "OPUS", RtpClockRate, 2,
        "minptime=10;useinbandfec=1;maxplaybackrate=16000;sprop-maxcapturerate=16000");

    static OpusAudio()
    {
        // There's no native libopus on iOS: don't probe for one.
        OpusCodecFactory.AttemptToUseNativeLibrary = false;
    }

    private readonly IOpusEncoder _encoder;
    private readonly IOpusDecoder _decoder;
    private readonly int _maxBitrate;
    private readonly float[] _pcm = new float[Rate * 120 / 1000];   // The longest packet Opus has.

    /// <summary>True when the far end asked for FEC (useinbandfec=1): it's in what we send.</summary>
    public bool Fec { get; }

    /// <summary>How the send side adapts to the far end's reports: packet time, bitrate, expected loss.</summary>
    public OpusSendAdapter Adapter { get; } = new();

    /// <summary>The far end's fmtp, as they gave it (what they want sent to them).</summary>
    public string TheirParameters { get; }

    // Receiving.
    private bool _rxStarted;
    private uint _rxSsrc;
    private ushort _nextSeq;
    private uint _nextTs;

    public long Decoded { get; private set; }
    public long FecFrames { get; private set; }
    public long FecMs { get; private set; }
    public long ConcealedMs { get; private set; }
    public long GapsNotFilledMs { get; private set; }
    public long DroppedOld { get; private set; }
    public long Restarts { get; private set; }

    /// <summary>A piece of decoded audio for the jitter buffer: at an RTP timestamp, and whether it was made up for a lost packet.</summary>
    public delegate void PcmWriter(uint ssrc, uint timestamp, ReadOnlySpan<float> pcm, bool recovered);

    /// <param name="theirs">The far end's Opus format, as agreed (its fmtp says what they want).</param>
    /// <param name="complexity">The encoder's complexity; <see cref="Complexity"/> but for the bench.</param>
    public OpusAudio(AudioFormat theirs, int complexity = Complexity)
    {
        TheirParameters = theirs.Parameters ?? "";
        var fmtp = Parse(TheirParameters);
        Fec = fmtp.TryGetValue("useinbandfec", out var fec) && fec == "1";
        _maxBitrate = fmtp.TryGetValue("maxaveragebitrate", out var max) && int.TryParse(max, out int m) && m > 0
            ? Math.Clamp(m, 6000, 510000) : int.MaxValue;
        int playback = fmtp.TryGetValue("maxplaybackrate", out var pr) && int.TryParse(pr, out int p) && p > 0 ? p : 48000;

        _encoder = OpusCodecFactory.CreateEncoder(Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
        _encoder.Complexity = complexity;
        _encoder.SignalType = OpusSignal.OPUS_SIGNAL_VOICE;
        _encoder.MaxBandwidth = playback <= 8000 ? OpusBandwidth.OPUS_BANDWIDTH_NARROWBAND
            : playback <= 12000 ? OpusBandwidth.OPUS_BANDWIDTH_MEDIUMBAND : OpusBandwidth.OPUS_BANDWIDTH_WIDEBAND;
        _encoder.UseInbandFEC = Fec;
        _encoder.UseVBR = !(fmtp.TryGetValue("cbr", out var cbr) && cbr == "1");
        _encoder.UseDTX = false;
        Apply();

        _decoder = OpusCodecFactory.CreateDecoder(Rate, 1);
    }

    /// <summary>The bitrate now, in bits a second.</summary>
    public int Bitrate => _encoder.Bitrate;

    /// <summary>The loss the encoder's told to expect now, in percent.</summary>
    public int ExpectedLossPercent => _encoder.PacketLossPercent;

    /// <summary>The packet time now: 20, 40 or 60 ms.</summary>
    public int PacketMs => Adapter.PacketMs;

    /// <summary>"24 kbit/s, 20 ms packets, FEC for 5% loss".</summary>
    public string Describe() =>
        $"{Bitrate / 1000.0:0.#} kbit/s, {PacketMs} ms packets, " +
        (Fec ? $"FEC for {ExpectedLossPercent}% loss" : "no FEC (they didn't ask for it)") +
        $", complexity {_encoder.Complexity}";

    /// <summary>
    /// The far end's report about our audio: loss since their last report, in percent, and the
    /// round trip if their report gave one. True, with what changed, when the packet time or the
    /// bitrate did.
    /// </summary>
    public bool OnReport(double lossPercent, double? roundTripMs, long nowMs, out string change)
    {
        int bitrate = Bitrate, packetMs = PacketMs;
        string why = Adapter.Report(lossPercent, roundTripMs, nowMs);
        Apply();
        change = bitrate != Bitrate || packetMs != PacketMs ? $"{why}: now {Describe()}" : "";
        return change.Length > 0;
    }

    private void Apply()
    {
        int target = Adapter.Level == 0 ? NormalBitrate : TroubleBitrate;
        int bitrate = Math.Min(target, _maxBitrate);
        if (_encoder.Bitrate != bitrate) _encoder.Bitrate = bitrate;
        int loss = Fec ? Math.Clamp((int)Math.Round(Adapter.SmoothedLossPercent), MinLossPercent, MaxLossPercent) : 0;
        if (_encoder.PacketLossPercent != loss) _encoder.PacketLossPercent = loss;
    }

    /// <summary>Encodes a frame (<see cref="PacketMs"/> at 16 kHz) into <paramref name="packet"/>; its length.</summary>
    public int Encode(ReadOnlySpan<short> frame, Span<byte> packet) => _encoder.Encode(frame, frame.Length, packet, packet.Length);

    /// <summary>
    /// A packet that's arrived: decoded, with any gap before it filled, each piece handed to
    /// <paramref name="write"/> at its timestamp.
    /// </summary>
    public void Receive(uint ssrc, ushort seq, uint timestamp, ReadOnlySpan<byte> payload, PcmWriter write)
    {
        if (payload.IsEmpty) return;
        if (!_rxStarted || ssrc != _rxSsrc)
        {
            if (_rxStarted) Restarts++;
            _decoder.ResetState();
            _rxStarted = true;
            _rxSsrc = ssrc;
        }
        else
        {
            int gap = (short)(ushort)(seq - _nextSeq);
            if (gap < 0)
            {
                if (gap > -100)
                {
                    // Reordered or repeated: its place was filled already, or it's been played.
                    DroppedOld++;
                    return;
                }
                // Far behind: they've started again on the same SSRC.
                Restarts++;
                _decoder.ResetState();
            }
            else if (gap > 0)
            {
                Fill(ssrc, gap, timestamp, payload, write);
            }
        }

        int n = _decoder.Decode(payload, _pcm, _pcm.Length, false);
        Decoded++;
        if (n > 0) write(ssrc, timestamp, _pcm.AsSpan(0, n), false);
        _nextSeq = (ushort)(seq + 1);
        _nextTs = timestamp + (uint)(Math.Max(n, 0) * SamplesPerRtpUnit);
    }

    // Packets were lost between the last one decoded and this one. Their audio, at 16 kHz, from
    // the end of the last packet to the start of this: the last frame of it from this packet's
    // FEC (concealment if it has none), and up to 60 ms from the start of the gap by concealment.
    private void Fill(uint ssrc, int lostPackets, uint timestamp, ReadOnlySpan<byte> payload, PcmWriter write)
    {
        uint missingTs = timestamp - _nextTs;
        // A gap of more than a second (or a jump in their timestamps) isn't loss to fill.
        if (missingTs == 0 || missingTs > RtpClockRate || lostPackets > 50) return;
        int missing = (int)missingTs / SamplesPerRtpUnit;
        int step = Rate / 400;   // 2.5 ms: what PLC and FEC take.
        int packetSamples;
        try { packetSamples = OpusPacketInfo.GetNumSamples(payload, Rate); }
        catch { packetSamples = Rate / 50; }
        int fec = Math.Min(missing, Math.Min(packetSamples, _pcm.Length)) / step * step;
        int conceal = Math.Min(missing - fec, Rate * MaxConcealMs / 1000) / step * step;
        GapsNotFilledMs += (missing - fec - conceal) * 1000 / Rate;

        uint at = _nextTs;
        while (conceal > 0)
        {
            int chunk = Math.Min(conceal, Rate / 50);
            int n = _decoder.Decode(ReadOnlySpan<byte>.Empty, _pcm.AsSpan(0, chunk), chunk, false);
            if (n <= 0) break;
            write(ssrc, at, _pcm.AsSpan(0, n), true);
            ConcealedMs += n * 1000 / Rate;
            at += (uint)(n * SamplesPerRtpUnit);
            conceal -= n;
        }
        if (fec > 0)
        {
            // With no FEC in the packet the decoder conceals instead, which is still the right
            // length of audio to keep it in step for the packet itself.
            int n = _decoder.Decode(payload, _pcm.AsSpan(0, fec), fec, true);
            if (n > 0)
            {
                write(ssrc, timestamp - (uint)(n * SamplesPerRtpUnit), _pcm.AsSpan(0, n), true);
                FecFrames++;
                FecMs += n * 1000 / Rate;
            }
        }
    }

    /// <summary>"decoded 1500, FEC for 3 lost (60 ms), concealed 20 ms, …" for the log; empty before anything arrived.</summary>
    public string DescribeReceived() => !_rxStarted ? "" :
        $"opus received: {Decoded} decoded, FEC for {FecFrames} lost ({FecMs} ms), concealed {ConcealedMs} ms" +
        (GapsNotFilledMs > 0 ? $", {GapsNotFilledMs} ms of longer gaps left to the jitter buffer" : "") +
        (DroppedOld > 0 ? $", {DroppedOld} too old to decode" : "") +
        (Restarts > 0 ? $", {Restarts} restarts" : "");

    private static Dictionary<string, string> Parse(string fmtp)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in fmtp.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq > 0) d[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }
        return d;
    }

    public void Dispose()
    {
        (_encoder as IDisposable)?.Dispose();
        (_decoder as IDisposable)?.Dispose();
    }
}

/// <summary>
/// The send side's answer to the far end's RTCP reports about our audio: longer packets when
/// they show loss or a growing round trip, and back again once they've been clear for a minute.
/// </summary>
/// <remarks>
/// <para>Each packet carries its own headers: RTP's 12 bytes and SRTP's 10, and through a TURN
/// relay over TCP a Send indication's 36 and TCP/IP's 40–72 more, about 120 bytes beside Opus's 60.
/// At 40 ms there are half as many packets, at 60 ms a third: with the bitrate down to 20 kbit/s,
/// about 76 kbit/s on the wire through such a relay becomes about 44, then 36.</para>
/// <para>Trouble is a report with 3% loss or more, or a round trip more than twice the call's
/// shortest and 150 ms over it, or over 500 ms. Each report with trouble goes up a step
/// (20 → 40 → 60 ms), two seconds apart at least; a minute with none comes down a step.</para>
/// </remarks>
public sealed class OpusSendAdapter
{
    public static readonly int[] PacketTimes = [20, 40, 60];
    private const double LossTrouble = 3, RttTroubleMs = 500, RttOverMs = 150;
    private const long StepUpGapMs = 2000, StepDownAfterMs = 60_000;

    private double _minRtt = double.MaxValue;
    private long _lastTroubleMs = long.MinValue / 2, _lastChangeMs = long.MinValue / 2;

    /// <summary>0 normally, 1 or 2 in trouble.</summary>
    public int Level { get; private set; }

    public int PacketMs => PacketTimes[Level];

    /// <summary>Their reports' loss, smoothed, in percent.</summary>
    public double SmoothedLossPercent { get; private set; }

    /// <summary>The last round trip they gave, in ms, and the call's shortest.</summary>
    public double? RoundTripMs { get; private set; }
    public double? ShortestRoundTripMs => _minRtt == double.MaxValue ? null : _minRtt;

    /// <summary>Takes a report in; says what it made of it ("their report: 4% lost", "round trip 620 ms").</summary>
    public string Report(double lossPercent, double? roundTripMs, long nowMs)
    {
        SmoothedLossPercent = 0.7 * SmoothedLossPercent + 0.3 * Math.Max(0, lossPercent);
        bool lossy = lossPercent >= LossTrouble;
        bool slow = false;
        if (roundTripMs is > 0 and < 60_000)
        {
            double rtt = roundTripMs.Value;
            RoundTripMs = rtt;
            _minRtt = Math.Min(_minRtt, rtt);
            slow = rtt > RttTroubleMs || (rtt > 2 * _minRtt && rtt > _minRtt + RttOverMs);
        }
        string what = $"their report: {lossPercent:0.#}% lost" + (RoundTripMs is { } r ? $", round trip {r:0} ms (shortest {_minRtt:0})" : "");
        if (lossy || slow)
        {
            _lastTroubleMs = nowMs;
            if (Level < PacketTimes.Length - 1 && nowMs - _lastChangeMs >= StepUpGapMs)
            {
                Level++;
                _lastChangeMs = nowMs;
                return $"{what}: {(lossy ? "loss" : "the round trip's grown")}, so longer packets";
            }
        }
        else if (Level > 0 && nowMs - _lastTroubleMs >= StepDownAfterMs && nowMs - _lastChangeMs >= StepDownAfterMs)
        {
            Level--;
            _lastChangeMs = nowMs;
            return $"{what}: clear for a minute, so shorter packets";
        }
        return what;
    }
}
