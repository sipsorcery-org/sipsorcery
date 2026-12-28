//-----------------------------------------------------------------------------
// Filename: Av1CodecTests.cs
//
// Description: Real video between SIPSorcery.AV1 and a browser's own AV1 codec:
// both ways at once, with packets lost, and with temporal layers.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Concurrent;
using Av1rt;
using Microsoft.Extensions.Logging;
using SIPSorcery.AV1;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    public class Av1CodecTests : BrowserTestBase
    {
        private const int Width = 640, Height = 360, Fps = 30;

        // The luma and chroma of the picture sent, and the red, green and blue that makes (BT.601).
        private static readonly (byte Y, byte U, byte V, int[] Rgb)[] Quarters =
        {
            (90, 100, 170, new[] { 153, 63, 30 }), (140, 90, 90, new[] { 84, 190, 68 }),
            (80, 180, 110, new[] { 46, 69, 179 }), (180, 128, 128, new[] { 191, 191, 191 }),
        };

        public Av1CodecTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        /// <summary>A connection carrying AV1, or null if the browser doesn't send it, as Safari may not without the hardware.</summary>
        private (SipPeer Sip, Signalling Signalling)? ConnectAv1(string? scalabilityMode = null)
        {
            var (sip, signalling) = Connect();
            sip.SendPlaceholderVideo = false;
            sip.AddVideo(new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 45, "AV1", 90000) });
            try
            {
                _ = scalabilityMode == null ? Browser.AddVideo("video/AV1") : Browser.AddLayeredVideo("video/AV1", scalabilityMode);
            }
            catch (BrowserCallException excp)
            {
                Logger.LogWarning("Not tested: {Error}", excp.Message);
                return null;
            }
            return (sip, signalling);
        }

        [Fact]
        public async Task VideoDecodesBothWays()
        {
            if (ConnectAv1() is not var (sip, signalling))
            {
                return;
            }

            using var codec = new AV1VideoEncoder(new Av1EncoderOptions
            {
                FrameRate = Fps, TargetBitrateKbps = 1000, MatrixCoefficients = Av1MatrixCoefficients.Bt601,
            });
            var receiver = new Receiver(codec);
            sip.Pc.OnVideoFrameReceived += (_, _, frame, _) => receiver.Frame(frame);

            await signalling.NegotiateAsync(Side.Browser);
            await signalling.WaitConnectedAsync();

            using var stop = new CancellationTokenSource();
            int framesOut = 0;
            var sending = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000.0 / Fps));
                try
                {
                    while (await timer.WaitForNextTickAsync(stop.Token))
                    {
                        if (framesOut == 60)
                        {
                            codec.TargetBitrateKbps = 200;
                        }
                        else if (framesOut == 90)
                        {
                            codec.ForceKeyFrame();
                        }
                        byte[]? encoded = codec.EncodeVideo(Width, Height, Picture(framesOut), VideoPixelFormatsEnum.I420, VideoCodecsEnum.AV1);
                        if (encoded != null)
                        {
                            sip.Pc.SendVideo(90000 / Fps, encoded);
                        }
                        framesOut++;
                    }
                }
                catch (OperationCanceledException)
                {
                }
            });

            BrowserVideo? shown = null;
            try
            {
                await signalling.UntilAsync(
                    () => (shown = Browser.ReceivedVideo()).FramesDecoded >= 120 && shown.Quarters != null && receiver.Pictures >= 45,
                    () => $"video both ways: {framesOut} frames sent, the browser has {shown}; {receiver}.",
                    20000);
            }
            finally
            {
                stop.Cancel();
                await sending;
            }
            Logger.LogInformation("{Sent} frames sent, browser {Shown} {Quarters}; {Receiver}.",
                framesOut, shown, string.Join(" ", shown!.Quarters!.Select(q => string.Join(",", q))), receiver);

            receiver.Check();
            Assert.False(codec.KeyFrameRequired);
            Assert.Equal((Width, Height), (shown.Width, shown.Height));
            for (int q = 0; q < 4; q++)
            {
                for (int c = 0; c < 3; c++)
                {
                    Assert.InRange(shown.Quarters![q][c], Quarters[q].Rgb[c] - 12, Quarters[q].Rgb[c] + 12);
                }
            }
        }

        /// <summary>
        /// The browser's packets with some left out before they are put together into frames. The
        /// receiver asks for a key frame after each gap, as an app does, and is right again from it.
        /// </summary>
        [Fact]
        public async Task ReceivedVideoRecoversFromLoss()
        {
            if (ConnectAv1() is not var (sip, signalling))
            {
                return;
            }

            using var codec = new AV1VideoEncoder();
            var receiver = new Receiver(codec);
            var framer = new RtpVideoFramer(VideoCodecsEnum.AV1, 1 << 20);
            var rng = new Random(1);
            int packets = 0, dropped = 0, requests = 0, recoveries = 0;
            bool waiting = false;
            var gate = new object();
            sip.Pc.OnRtpPacketReceived += (_, media, packet) =>
            {
                if (media != SDPMediaTypesEnum.video || packet.Payload.Length == 0)
                {
                    return;
                }
                lock (gate)
                {
                    bool drop = ++packets > 30 && !waiting && rng.Next(15) == 0;
                    if (drop)
                    {
                        dropped++;
                        waiting = true;
                    }
                    byte[]? frame = drop ? null : framer.GotRtpPacket(packet);
                    if (frame != null)
                    {
                        bool key = IsKeyFrame(frame);
                        if (waiting && key)
                        {
                            waiting = false;
                            recoveries++;
                        }
                        // Damaged or not, every frame goes to the decoder; only good ones are checked.
                        receiver.Frame(frame, check: !waiting);
                    }
                    if (waiting && (packets & 7) == 0)
                    {
                        requests++;
                        sip.Pc.RequestKeyFrame();
                    }
                }
            };

            await signalling.NegotiateAsync(Side.Browser);
            await signalling.WaitConnectedAsync();
            await signalling.UntilAsync(() => Volatile.Read(ref recoveries) >= 4 && receiver.Pictures >= 40,
                () => $"recovery from loss: {packets} packets, {dropped} dropped, {requests} key frames asked for, {recoveries} recoveries; {receiver}.", 30000);
            Logger.LogInformation("{Packets} packets, {Dropped} dropped, {Requests} key frames asked for, {Recoveries} recoveries; {Receiver}.",
                packets, dropped, requests, recoveries, receiver);
            receiver.Check();
        }

        /// <summary>
        /// Three temporal layers, with the highest left out before decoding, as a server that forwards
        /// fewer frames to a slower receiver does.
        /// </summary>
        [Fact]
        public async Task TemporalLayersCanBeDropped()
        {
            if (Kind is not (BrowserKind.Chrome or BrowserKind.Edge))
            {
                Logger.LogWarning("Not tested: only Chromium has scalability modes.");
                return;
            }
            if (ConnectAv1("L1T3") is not var (sip, signalling))
            {
                return;
            }

            using var all = new AV1VideoEncoder();
            using var some = new AV1VideoEncoder();
            Receiver whole = new Receiver(all), lower = new Receiver(some);
            var layers = new int[8];
            sip.Pc.OnVideoFrameReceived += (_, _, frame, _) =>
            {
                int layer = TemporalId(frame);
                Interlocked.Increment(ref layers[layer]);
                whole.Frame(frame);
                if (layer < 2)
                {
                    lower.Frame(frame);
                }
            };

            await signalling.NegotiateAsync(Side.Browser);
            await signalling.WaitConnectedAsync();
            await signalling.UntilAsync(() => layers[2] >= 40 && lower.Pictures >= 40,
                () => $"layered video: {string.Join(", ", layers)} frames a layer; all {whole}; without the highest {lower}.", 20000);
            Logger.LogInformation("{Layers} frames a layer; all {Whole}; without the highest {Lower}.", string.Join(", ", layers), whole, lower);

            whole.Check();
            lower.Check();
            Assert.Equal(whole.Frames, whole.Pictures);
            Assert.Equal(lower.Frames, lower.Pictures);
            Assert.False(all.KeyFrameRequired);
            Assert.False(some.KeyFrameRequired);
        }

        /// <summary>Decodes a browser's frames and checks the pictures.</summary>
        private sealed class Receiver
        {
            private readonly AV1VideoEncoder _codec;
            private readonly ConcurrentQueue<string> _errors = new();
            private int _frames, _pictures;
            private string _last = "none";

            public Receiver(AV1VideoEncoder codec) => _codec = codec;

            public int Frames => Volatile.Read(ref _frames);

            public int Pictures => Volatile.Read(ref _pictures);

            public void Frame(byte[] frame, bool check = true)
            {
                try
                {
                    Interlocked.Increment(ref _frames);
                    foreach (var picture in _codec.DecodeVideo(frame, VideoPixelFormatsEnum.I420, VideoCodecsEnum.AV1))
                    {
                        _last = $"{picture.Width}x{picture.Height}";
                        if (check)
                        {
                            CheckPicture(picture);
                        }
                        Interlocked.Increment(ref _pictures);
                    }
                }
                catch (Exception excp)
                {
                    _errors.Enqueue(excp.ToString());
                }
            }

            // The page draws one colour, with the frame number over the left of it, so the right side is
            // that colour all over: hsl(any, 70%, 45%), whose highest of red, green and blue is 195 and
            // lowest 34. Firefox sends it as BT.601 in limited range, and Chrome as BT.709 in full range,
            // as it has a canvas. Neither says which in the AV1 stream.
            private void CheckPicture(VideoSample picture)
            {
                int w = (int)picture.Width, h = (int)picture.Height, cw = (w + 1) / 2, ch = (h + 1) / 2;
                byte[] p = picture.Sample!;
                for (int y = 4; y < h - 4; y += 8)
                {
                    int x = w * 7 / 8, chroma = w * h + y / 2 * cw + x / 2;
                    int l = p[y * w + x], u = p[chroma] - 128, v = p[chroma + cw * ch] - 128;
                    double limited = (l - 16) * 255 / 219.0, scale = 255 / 224.0;
                    if (!Fits(limited + 1.402 * scale * v, limited - (0.3441 * u + 0.7141 * v) * scale, limited + 1.772 * scale * u)
                        && !Fits(l + 1.5748 * v, l - 0.1873 * u - 0.4681 * v, l + 1.8556 * u))
                    {
                        _errors.Enqueue($"Picture {_pictures}, row {y}: Y {l}, U {u + 128}, V {v + 128}.");
                        return;
                    }
                }
            }

            private static bool Fits(double r, double g, double b) =>
                Math.Abs(Math.Max(r, Math.Max(g, b)) - 195) <= 12 && Math.Abs(Math.Min(r, Math.Min(g, b)) - 34) <= 12;

            public void Check() => Assert.Empty(_errors);

            public override string ToString() => $"{Frames} frames received, {Pictures} decoded, the last {_last}, {_errors.Count} errors";
        }

        /// <summary>The OBUs of a temporal unit: type, temporal layer and where the payload starts.</summary>
        private static IEnumerable<(int Type, int TemporalId, int Payload)> Obus(byte[] unit)
        {
            for (int pos = 0; pos < unit.Length;)
            {
                int type = unit[pos] >> 3 & 15, extension = unit[pos] >> 2 & 1, layer = extension != 0 ? unit[pos + 1] >> 5 : 0;
                bool sized = (unit[pos] & 2) != 0;
                pos += 1 + extension;
                int size = sized ? 0 : unit.Length - pos;
                for (int shift = 0; sized; shift += 7)
                {
                    size |= (unit[pos] & 127) << shift;
                    sized = unit[pos++] >= 128;
                }
                yield return (type, layer, pos);
                pos += size;
            }
        }

        private static int TemporalId(byte[] unit) => Obus(unit).Where(o => o.Type is 3 or 6).Select(o => o.TemporalId).First();

        /// <summary>A frame header whose show_existing_frame and frame_type are 0, with a sequence header before it.</summary>
        private static bool IsKeyFrame(byte[] unit)
        {
            var obus = Obus(unit).ToList();
            return obus.Any(o => o.Type == 1) && obus.Any(o => o.Type is 3 or 6 && o.Payload < unit.Length && (unit[o.Payload] & 0xE0) == 0);
        }

        /// <summary>Four coloured quarters, with a lighter bar crossing the edges between them, clear of their middles.</summary>
        private static byte[] Picture(int index)
        {
            var frame = new byte[Width * Height * 3 / 2];
            int bar = index * 4 % (Width - 40);
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    bool inBar = x >= bar && x < bar + 40 && y >= Height / 2 - 20 && y < Height / 2 + 20;
                    frame[y * Width + x] = inBar ? (byte)(200 + (x + y) % 20) : Quarters[(y * 2 / Height * 2) + x * 2 / Width].Y;
                }
            }
            int u = Width * Height, v = u + Width * Height / 4;
            for (int y = 0; y < Height / 2; y++)
            {
                for (int x = 0; x < Width / 2; x++)
                {
                    var quarter = Quarters[(y * 4 / Height * 2) + x * 4 / Width];
                    frame[u + y * Width / 2 + x] = quarter.U;
                    frame[v + y * Width / 2 + x] = quarter.V;
                }
            }
            return frame;
        }
    }
}
