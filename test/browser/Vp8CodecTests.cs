//-----------------------------------------------------------------------------
// Filename: Vp8CodecTests.cs
//
// Description: Real video between SIPSorcery.VP8 and a browser's own VP8 codec,
// both ways at once.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using Vpx.Net;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    public class Vp8CodecTests : BrowserTestBase
    {
        // 640x360 is 22.5 macroblocks high.
        private const int Width = 640, Height = 360, Fps = 30;

        // The luma and chroma of each quarter of the picture sent, and the red, green and blue that makes (BT.601).
        private static readonly (byte Y, byte U, byte V, int[] Rgb)[] Quarters =
        {
            (90, 100, 170, new[] { 153, 63, 30 }), (140, 90, 90, new[] { 84, 190, 68 }),
            (80, 180, 110, new[] { 46, 69, 179 }), (180, 128, 128, new[] { 191, 191, 191 }),
        };

        public Vp8CodecTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        [Fact]
        public async Task VideoDecodesBothWays()
        {
            var (sip, signalling) = Connect();
            sip.SendPlaceholderVideo = false;
            sip.AddVideo(new List<SIPSorcery.Net.SDPAudioVideoMediaFormat>
            {
                new SIPSorcery.Net.SDPAudioVideoMediaFormat(SIPSorcery.Net.SDPMediaTypesEnum.video, 96, "VP8", 90000)
            });
            Browser.AddVideo("video/VP8");

            using var encoder = new VP8Codec { FrameRate = Fps };
            using var decoder = new VP8Codec();
            var errors = new ConcurrentQueue<string>();
            int framesIn = 0, picturesIn = 0;
            object? last = null;     // A boxed VideoSample, so it is replaced whole.
            sip.Pc.OnVideoFrameReceived += (_, _, frame, _) =>
            {
                try
                {
                    Interlocked.Increment(ref framesIn);
                    foreach (var picture in decoder.DecodeVideo(frame, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8))
                    {
                        last = picture;
                        Interlocked.Increment(ref picturesIn);
                    }
                }
                catch (Exception excp)
                {
                    errors.Enqueue(excp.ToString());
                }
            };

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
                        int n = framesOut;
                        if (n == 60)
                        {
                            encoder.TargetBitrateKbps = 200;
                        }
                        else if (n == 90)
                        {
                            encoder.ForceKeyFrame();
                        }
                        byte[] encoded = encoder.EncodeVideo(Width, Height, Picture(n), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8);
                        sip.Pc.SendVideo(90000 / Fps, encoded);
                        framesOut = n + 1;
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
                    () => (shown = Browser.ReceivedVideo()).FramesDecoded >= 120 && shown.Quarters != null && Volatile.Read(ref picturesIn) >= 45,
                    () => $"video both ways: {framesOut} frames sent, the browser has {shown}; {framesIn} frames received, {picturesIn} decoded.",
                    20000);
            }
            finally
            {
                stop.Cancel();
                await sending;
            }
            var lastPicture = (VideoSample)last!;
            Logger.LogInformation("{Sent} frames sent, browser {Shown} {Quarters}; {In} frames received, {Pictures} decoded, the last {Width}x{Height}.",
                framesOut, shown, string.Join(" ", shown!.Quarters!.Select(q => string.Join(",", q))), framesIn, picturesIn, lastPicture.Width, lastPicture.Height);

            Assert.Empty(errors);
            Assert.False(decoder.KeyFrameRequired);
            Assert.Equal((Width, Height), (shown.Width, shown.Height));
            for (int q = 0; q < 4; q++)
            {
                for (int c = 0; c < 3; c++)
                {
                    Assert.InRange(shown.Quarters![q][c], Quarters[q].Rgb[c] - 12, Quarters[q].Rgb[c] + 12);
                }
            }

            // The page draws one colour, with the frame number over the left of it: the right side is that colour all over.
            byte[] i420 = lastPicture.Sample!;
            int w = (int)lastPicture.Width, h = (int)lastPicture.Height;
            Assert.Equal(w * h * 3 / 2, i420.Length);
            var luma = new List<byte>();
            for (int y = 4; y < h - 4; y += 8)
            {
                luma.Add(i420[y * w + w * 7 / 8]);
            }
            Assert.InRange(luma.Max() - luma.Min(), 0, 12);
            int chroma = w * h + (h / 4) * (w / 2) + w * 7 / 16;
            Assert.True(Math.Abs(i420[chroma] - 128) + Math.Abs(i420[chroma + w * h / 4] - 128) > 20,
                "The browser's picture has no colour.");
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
