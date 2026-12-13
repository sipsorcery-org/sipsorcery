using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Times each piece of a call's audio work on its own (G.722, and Opus as <see cref="OpusAudio"/>
/// sets it up), in milliseconds per second of audio (1 ms/s is 0.1% of a core), on the phone and,
/// built into a console app, on a PC, so the two can be compared piece by piece. On iOS it runs three times: at the user-interactive quality of
/// service (iOS's performance cores), at default (the call's own threads) and at background (its
/// efficiency cores).
/// </summary>
/// <remarks>
/// <para>Most lines time a second of audio's work done at once, hot. The "paced" lines do it a
/// piece at a time with a sleep between, as a call does, timing the pieces alone: on a PC a paced
/// send costs nearly ten times a hot one.</para>
/// <para>"Same loop" is the resampler's inner loop in a generic method, run as
/// <c>FirRun&lt;int&gt;</c>, which the build precompiles, and as <c>FirRun&lt;Hidden&gt;</c>,
/// made through reflection so the build can't see it: on CoreCLR for iOS that one can only be
/// interpreted. Their ratio is what the interpreter costs on this phone for this kind of code.</para>
/// <para>The LCG line is a calibration: a chain of multiply-adds the same in any compiled code,
/// so it compares the cores' speed, not the code.</para>
/// <para>The LAN lines send to another machine on the Wi-Fi (given by the caller: the subnet's
/// first address, the discard port), one packet every 2 ms as a call would rather than as fast as
/// the queue takes them, timing only the sends: what the network stack costs beyond the
/// loopback's. Once unconnected, once as SIPSorcery's RTPChannel does it (a dual-mode socket,
/// <c>BeginSendTo</c> to an IPv4-mapped address made for each packet) and once connected.</para>
/// </remarks>
public static class Bench
{
    private const int Rate = 16000, MicRate = 48000, FrameSamples = 320, PacketsPerSecond = 50;

    [DllImport("/usr/lib/libSystem.dylib")]
    private static extern int pthread_set_qos_class_self_np(uint qos, int relativePriority);

    [DllImport("/usr/lib/libSystem.dylib")]
    private static extern uint qos_class_self();

    /// <summary>
    /// Runs the lot (a few seconds), returning a line for each pass; with <paramref name="lan"/>,
    /// another machine on the local network to send to as well as the loopback.
    /// </summary>
    public static List<string> Run(IPAddress? lan = null)
    {
        var lines = new List<string>();
        if (OperatingSystem.IsIOS())
        {
            lines.Add(OnThread("user-interactive", 0x21, lan));
            lines.Add(OnThread("default", 0x15, lan));
            lines.Add(OnThread("background", 0x09, lan));
        }
        else lines.Add(OnThread("normal", 0, lan));
        return lines;
    }

    private static string OnThread(string label, uint qos, IPAddress? lan)
    {
        string result = "";
        var t = new Thread(() =>
        {
            if (qos != 0)
            {
                pthread_set_qos_class_self_np(qos, 0);
                label = $"{label} (got {Qos(qos_class_self())})";
            }
            try
            {
                result = $"bench, {label}: {Pass(lan)}";
            }
            catch (Exception ex)
            {
                result = $"bench, {label}: failed: {ex.GetType().Name}: {ex.Message}";
            }
        }) { Name = "bench", IsBackground = true };
        t.Start();
        t.Join();
        return result;
    }

    private static string Qos(uint qos) => qos switch
    {
        0x21 => "user-interactive",
        0x19 => "user-initiated",
        0x15 => "default",
        0x11 => "utility",
        0x09 => "background",
        _ => $"0x{qos:x}",
    };

    private static string Pass(IPAddress? lan)
    {
        var parts = new List<string>();
        var rnd = new Random(1);

        // A second of microphone at 48 kHz (a tone and some noise), and the same at 16 kHz in 16 bits.
        var mic = new float[MicRate];
        for (int i = 0; i < mic.Length; i++) mic[i] = 0.3f * MathF.Sin(i * 2 * MathF.PI * 440 / MicRate) + 0.05f * (float)(rnd.NextDouble() - 0.5);
        var pcm16 = new short[Rate];
        for (int i = 0; i < pcm16.Length; i++) pcm16[i] = (short)(mic[i * 3] * 32767);

        // Resampling, as the send thread does it: 20 ms at a time.
        var down = new Resampler(MicRate, Rate);
        var codecBuf = new float[down.MaxOutput(960)];
        double resample = PerSecond(() =>
        {
            for (int off = 0; off < mic.Length; off += 960) down.Process(mic.AsSpan(off, 960), codecBuf);
        });
        parts.Add($"resample 48→16 kHz {resample:0.00}");

        // The same inner loop, precompiled and (on CoreCLR for iOS) interpreted.
        var bank = FirBank(out int taps);
        var input = new float[MicRate + taps];
        Array.Copy(mic, 0, input, taps, mic.Length);
        var output = new float[Rate + 2];
        Func<float[], int, int, int, float[], float[], int> compiled = FirRun<int>;
        double loop = PerSecond(() => compiled(bank, taps, 1, 3, input, output));
        parts.Add($"same loop precompiled {loop:0.00}");
        if (RuntimeFeature.IsDynamicCodeSupported && MadeAtRunTime() is { } hidden)
        {
            double interpreted = PerSecond(() => hidden(bank, taps, 1, 3, input, output));
            parts.Add($"same loop made at run time {interpreted:0.00} ({interpreted / loop:0}×)");
        }

        // Float to 16 bits, as PushMicrophone does it.
        var floats = new float[Rate];
        for (int i = 0; i < floats.Length; i++) floats[i] = mic[i * 3];
        var shorts = new short[FrameSamples];
        double convert = PerSecond(() =>
        {
            for (int off = 0; off < floats.Length; off += FrameSamples)
                for (int i = 0; i < FrameSamples; i++)
                    shorts[i] = (short)Math.Clamp((int)MathF.Round(floats[off + i] * 32767f), short.MinValue, short.MaxValue);
        });
        parts.Add($"float→int16 {convert:0.00}");

        // G.722 both ways, 20 ms frames.
        var g722 = new AudioFormat(SDPWellKnownMediaFormatsEnum.G722);
        var encoder = new AudioEncoder();
        var frames = new short[PacketsPerSecond][];
        for (int f = 0; f < frames.Length; f++) frames[f] = pcm16.AsSpan(f * FrameSamples, FrameSamples).ToArray();
        var encoded = new byte[PacketsPerSecond][];
        double encode = PerSecond(() =>
        {
            for (int f = 0; f < frames.Length; f++) encoded[f] = encoder.EncodeAudio(frames[f], g722);
        });
        parts.Add($"G.722 encode {encode:0.00}");
        var decoder = new AudioEncoder();
        double decode = PerSecond(() =>
        {
            for (int f = 0; f < encoded.Length; f++) decoder.DecodeAudio(encoded[f], g722);
        });
        parts.Add($"G.722 decode {decode:0.00}");
        // As the send thread does it: a frame every 20 ms, with the caches cold and the core idle between.
        int next = 0;
        parts.Add($"G.722 encode paced {Paced(() => encoder.EncodeAudio(frames[next++ % frames.Length], g722), PacketsPerSecond, 20)}");

        // Opus as a call has it (24 kbit/s, FEC for 5% loss, 20 ms), at the call's complexity and
        // others; then decoding, FEC and Opus's concealment at 16 kHz, and the encode paced.
        var opusPackets = new byte[PacketsPerSecond][];
        var opusBuf = new byte[1500];
        foreach (int complexity in new[] { 0, 2, OpusAudio.Complexity, 8 }.Distinct())
        {
            using var opus = new OpusAudio(OpusAudio.Format, complexity);
            double opusEncode = PerSecond(() =>
            {
                for (int f = 0; f < frames.Length; f++)
                {
                    int len = opus.Encode(frames[f], opusBuf);
                    if (complexity == OpusAudio.Complexity) opusPackets[f] = opusBuf.AsSpan(0, len).ToArray();
                }
            });
            parts.Add($"Opus encode complexity {complexity} {opusEncode:0.00}");
        }
        parts.Add($"Opus {opusPackets.Sum(p => p.Length) * 8 / 1000.0:0.0} kbit/s");
        var opusDecoder = Concentus.OpusCodecFactory.CreateDecoder(OpusAudio.Rate, 1);
        var opusPcm = new float[FrameSamples * 6];
        double opusDecode = PerSecond(() =>
        {
            foreach (var p in opusPackets) opusDecoder.Decode(p, opusPcm, opusPcm.Length, false);
        });
        double opusFec = PerSecond(() =>
        {
            foreach (var p in opusPackets) opusDecoder.Decode(p, opusPcm.AsSpan(0, FrameSamples), FrameSamples, true);
        });
        double opusPlc = PerSecond(() =>
        {
            for (int f = 0; f < opusPackets.Length; f++) opusDecoder.Decode(ReadOnlySpan<byte>.Empty, opusPcm.AsSpan(0, FrameSamples), FrameSamples, false);
        });
        parts.Add($"Opus decode {opusDecode:0.00}, from FEC {opusFec:0.00}, concealing {opusPlc:0.00}");
        using (var opus = new OpusAudio(OpusAudio.Format))
        {
            next = 0;
            parts.Add($"Opus encode paced {Paced(() => opus.Encode(frames[next++ % frames.Length], opusBuf), PacketsPerSecond, 20)}");
        }

        // SRTP (AES-CM and HMAC-SHA1-80, SDES keys) on 172-byte RTP packets, one side to the other.
        // Fresh packets each time, as SRTP's sequence numbers must move on.
        var (sender, receiver) = SrtpPair();
        ushort seq = 0;
        double protect = PerSecond(() =>
        {
            for (int p = 0; p < PacketsPerSecond; p++)
            {
                var packet = RtpPacket(seq++, encoded[p]);
                sender.ProtectRTP(packet, packet.Length - 10, out _);
            }
        });
        parts.Add($"SRTP protect {protect:0.00}");
        double unprotect = UnprotectPerSecond(sender, receiver, encoded, ref seq);
        parts.Add($"SRTP unprotect {unprotect:0.00}");

        // The jitter buffer: 50 packets written, read 10 ms at a time.
        var jitter = new JitterBuffer(Rate, Rate);
        var frame = new float[FrameSamples];
        var chunk = new float[Rate / 100];
        uint ts = 0;
        double jb = PerSecond(() =>
        {
            for (int p = 0; p < PacketsPerSecond; p++)
            {
                jitter.Write(1, ts, frame);
                ts += FrameSamples;
                jitter.Read(chunk);
                jitter.Read(chunk);
            }
        });
        parts.Add($"jitter buffer {jb:0.00}");

        // UDP sends of a G.722 SRTP packet's size over the loopback, as SendTo and as RTPChannel does it.
        try
        {
            using var rx = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            rx.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            rx.ReceiveBufferSize = 1 << 20;
            using var tx = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            var to = rx.LocalEndPoint!;
            var datagram = new byte[182];
            var drain = new byte[2048];
            void Drain()
            {
                while (rx.Available > 0) rx.Receive(drain);
            }
            double sendTo = PerSecond(() =>
            {
                for (int p = 0; p < PacketsPerSecond; p++) tx.SendTo(datagram, to);
            }, after: Drain);
            parts.Add($"UDP SendTo {sendTo:0.00}");
            using var done = new CountdownEvent(PacketsPerSecond);
            double begin = PerSecond(() =>
            {
                done.Reset();
                for (int p = 0; p < PacketsPerSecond; p++)
                    tx.BeginSendTo(datagram, 0, datagram.Length, SocketFlags.None, to, ar =>
                    {
                        tx.EndSendTo(ar);
                        done.Signal();
                    }, null);
                done.Wait();
            }, after: Drain);
            parts.Add($"UDP BeginSendTo {begin:0.00}");
            parts.Add($"UDP SendTo paced {Paced(() => tx.SendTo(datagram, to))}");
            Drain();
        }
        catch (Exception ex)
        {
            parts.Add($"UDP failed ({ex.GetType().Name}: {ex.Message})");
        }

        if (lan != null)
        {
            try
            {
                var target = new IPEndPoint(lan, 9);
                var datagram = new byte[182];
                using var v4 = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                parts.Add($"LAN SendTo paced {Paced(() => v4.SendTo(datagram, target))}");
                using var dual = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
                dual.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
                parts.Add($"LAN as RTPChannel paced {Paced(() => dual.BeginSendTo(datagram, 0, datagram.Length, SocketFlags.None,
                    new IPEndPoint(lan.MapToIPv6(), 9), ar => { try { dual.EndSendTo(ar); } catch (SocketException) { } }, null))}");
                using var connected = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                connected.Connect(target);
                parts.Add($"LAN connected Send paced {Paced(() => connected.Send(datagram))}");
            }
            catch (Exception ex)
            {
                parts.Add($"LAN failed ({ex.GetType().Name}: {ex.Message})");
            }
        }

        // A wake and a reply between two threads by AutoResetEvent (the send thread waits on one 50 times a second).
        parts.Add($"event round trip {WakeRoundTripMicroseconds():0.0} µs");

        // Calibration: 10 million dependent multiply-adds.
        uint x = 1;
        double lcgMs = Best(() =>
        {
            uint v = x;
            for (int i = 0; i < 10_000_000; i++) v = v * 1664525u + 1013904223u;
            x = v;
        }, 5);
        parts.Add($"LCG {lcgMs * 1e6 / 10_000_000:0.00} ns a step");
        GC.KeepAlive(x);

        return string.Join(" · ", parts) + " (ms per second of audio unless shown)";
    }

    // One piece every few ms (a send every 2 ms, 100 of them, by default), timing the pieces
    // alone: ms per second of audio (50 pieces), and how many failed (a connected socket reports
    // the far end's ICMP port unreachable).
    private static string Paced(Action piece, int packets = 100, int gapMs = 2)
    {
        long inside = 0;
        int failed = 0;
        for (int p = 0; p < packets; p++)
        {
            long t = Stopwatch.GetTimestamp();
            try { piece(); } catch (SocketException) { failed++; }
            inside += Stopwatch.GetTimestamp() - t;
            Thread.Sleep(gapMs);
        }
        double ms = (double)inside * 1000 / Stopwatch.Frequency / packets * PacketsPerSecond;
        return $"{ms:0.00}{(failed > 0 ? $" ({failed} failed)" : "")}";
    }

    // ms of work per second of audio: best of several runs, each repeated enough to take at least 20 ms.
    private static double PerSecond(Action secondOfAudio, int runs = 5, int reps = 0, Action? after = null)
    {
        secondOfAudio();
        after?.Invoke();
        if (reps == 0)
        {
            long t = Stopwatch.GetTimestamp();
            secondOfAudio();
            double once = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            after?.Invoke();
            reps = Math.Clamp((int)(20 / Math.Max(once, 0.001)), 1, 1000);
        }
        double best = double.MaxValue;
        for (int r = 0; r < runs; r++)
        {
            long t = Stopwatch.GetTimestamp();
            for (int i = 0; i < reps; i++) secondOfAudio();
            best = Math.Min(best, Stopwatch.GetElapsedTime(t).TotalMilliseconds / reps);
            after?.Invoke();
        }
        return best;
    }

    private static double Best(Action work, int runs)
    {
        work();
        double best = double.MaxValue;
        for (int r = 0; r < runs; r++)
        {
            long t = Stopwatch.GetTimestamp();
            work();
            best = Math.Min(best, Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        }
        return best;
    }

    // The resampler's 48 to 16 kHz filter (one phase of 66 taps).
    private static float[] FirBank(out int taps)
    {
        taps = (int)Math.Ceiling(2.0 * 10 * 3 / 0.92);
        var bank = new float[taps];
        for (int k = 0; k < taps; k++) bank[k] = MathF.Sin(k + 1) / (k + 1);
        return bank;
    }

    /// <summary>A type only <see cref="MadeAtRunTime"/> uses, so no build precompiles <c>FirRun&lt;Hidden&gt;</c>.</summary>
    private struct Hidden { }

    private static readonly Type s_hidden = typeof(Hidden);

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only called when dynamic code is supported.")]
    private static Func<float[], int, int, int, float[], float[], int>? MadeAtRunTime()
    {
        try
        {
            var method = typeof(Bench).GetMethod(nameof(FirRun), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(s_hidden);
            return (Func<float[], int, int, int, float[], float[], int>)method.CreateDelegate(typeof(Func<float[], int, int, int, float[], float[], int>));
        }
        catch
        {
            return null;
        }
    }

    // Resampler.Process's loop: each output is a dot product of one filter phase with the input
    // before it, then the phase steps on by m (l phases).
    private static int FirRun<T>(float[] bank, int taps, int l, int m, float[] input, float[] output)
    {
        int count = 0, p = 0;
        long n = taps - 1;
        while (n < input.Length && count < output.Length)
        {
            int baseIndex = (int)n;
            var coeffs = bank.AsSpan(p * taps, taps);
            float acc = 0;
            for (int k = 0; k < coeffs.Length; k++) acc += coeffs[k] * input[baseIndex - k];
            output[count++] = acc;
            p += m;
            n += p / l;
            p %= l;
        }
        return count;
    }

    private static (SrtpHandler Sender, SrtpHandler Receiver) SrtpPair()
    {
        var offer = SDPSecurityDescription.CreateNew(1);
        var answer = SDPSecurityDescription.CreateNew(1);
        var a = new SrtpHandler();
        a.SetupLocal([offer], SdpType.offer);
        a.SetupRemote([answer], SdpType.answer);
        var b = new SrtpHandler();
        b.SetupRemote([offer], SdpType.offer);
        b.SetupLocal([answer], SdpType.answer);
        return (a, b);
    }

    // RTP header (12 bytes), the payload, and room for the 10-byte SRTP tag.
    private static byte[] RtpPacket(ushort seq, byte[] payload)
    {
        var p = new byte[12 + payload.Length + 10];
        p[0] = 0x80;
        p[1] = 9;
        p[2] = (byte)(seq >> 8);
        p[3] = (byte)seq;
        uint ts = seq * 320u;
        p[4] = (byte)(ts >> 24); p[5] = (byte)(ts >> 16); p[6] = (byte)(ts >> 8); p[7] = (byte)ts;
        p[8] = 0x12; p[9] = 0x34; p[10] = 0x56; p[11] = 0x78;
        payload.CopyTo(p, 12);
        return p;
    }

    // Unprotect needs packets not seen before: protect a batch, copy it, and time unprotecting the copies.
    private static double UnprotectPerSecond(SrtpHandler sender, SrtpHandler receiver, byte[][] payloads, ref ushort seq)
    {
        const int Seconds = 20;
        var batch = new byte[Seconds * PacketsPerSecond][];
        var lengths = new int[batch.Length];
        for (int i = 0; i < batch.Length; i++)
        {
            batch[i] = RtpPacket(seq++, payloads[i % payloads.Length]);
            sender.ProtectRTP(batch[i], batch[i].Length - 10, out lengths[i]);
        }
        double best = double.MaxValue;
        int next = 0;
        for (int run = 0; run < Seconds; run++)
        {
            long t = Stopwatch.GetTimestamp();
            for (int p = 0; p < PacketsPerSecond; p++, next++) receiver.UnprotectRTP(batch[next], lengths[next], out _);
            best = Math.Min(best, Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        }
        return best;
    }

    private static double WakeRoundTripMicroseconds()
    {
        const int Trips = 200;
        using var ping = new AutoResetEvent(false);
        using var pong = new AutoResetEvent(false);
        var other = new Thread(() =>
        {
            for (int i = 0; i < Trips; i++)
            {
                ping.WaitOne();
                pong.Set();
            }
        }) { IsBackground = true, Name = "bench wake" };
        other.Start();
        long t = Stopwatch.GetTimestamp();
        for (int i = 0; i < Trips; i++)
        {
            ping.Set();
            pong.WaitOne();
        }
        double us = Stopwatch.GetElapsedTime(t).TotalMilliseconds * 1000 / Trips;
        other.Join();
        return us;
    }
}
