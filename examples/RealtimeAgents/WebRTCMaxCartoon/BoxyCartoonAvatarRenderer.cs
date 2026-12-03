//-----------------------------------------------------------------------------
// Filename: BoxyCartoonAvatarRenderer.cs
//
// Description: The boxy Max Headroom cartoon: a blocky head and sunglasses in
// front of a scrolling grid, drawn with SkiaSharp, on the RealtimeAgents
// library's AvatarRendererBase. Its mouth works as CartoonAvatarRenderer's does:
// an Azure Speech viseme id (0-21), picked from the loudness of the audio the
// session pushes as it's spoken. The base runs the frame timer and the
// encoding; this draws each frame and converts it to BGR.
//
// With no encoder the renderer only raises raw BGR frames, which is all the
// --snapshot preview needs.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Dec 2026  Aaron Clauson   Moved from the maxheadroom repository's Max demo
//                              (was MaxHeadroomVideoSourceBoxy) onto
//                              AvatarRendererBase, as CartoonAvatarRenderer was.
//                              The drawing is unchanged.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using Microsoft.Extensions.Logging;
using SIPSorcery.RealtimeAgents;
using SIPSorceryMedia.Abstractions;
using SkiaSharp;

namespace MaxHeadroomAvatars
{
    public class BoxyCartoonAvatarRenderer : AvatarRendererBase
    {
        public const int WIDTH = 640;
        public const int HEIGHT = 480;
        private const int DEFAULT_FRAMES_PER_SECOND = 25;

        // Lip-sync heuristic (the "how do I turn audio into a face" logic that a neural renderer
        // would do with a model). A window's RMS is normalised by a fixed reference to a 0..1
        // loudness, then mapped onto a handful of the 0-21 viseme mouth shapes below. This lives
        // here - not in the speaker - because it is specific to how THIS renderer animates.
        private const int EnvelopeRmsRef = 4000;
        private static readonly int[] LowVisemes = { 19, 6, 14 };   // ~0.2 open
        private static readonly int[] MidVisemes = { 4, 1 };        // ~0.4 open
        private static readonly int[] HighVisemes = { 2, 11, 9 };   // ~0.6-0.8 open
        private int _visemeRotation;

        // Azure viseme id (0-21) -> mouth shape parameters: openness, horizontal
        // spread and lip rounding (each 0..1). Same mapping used in the design
        // preview; good enough to read as lip-sync.
        private static readonly (float open, float spread, float round)[] _visemeShapes =
        {
            (0.02f, 0.85f, 0.20f), // 0  silence
            (0.45f, 0.90f, 0.10f), // 1  ae ah uh
            (0.82f, 0.95f, 0.05f), // 2  aa
            (0.60f, 0.55f, 0.60f), // 3  ao
            (0.40f, 0.85f, 0.20f), // 4  eh uh
            (0.35f, 0.60f, 0.45f), // 5  er
            (0.20f, 1.00f, 0.00f), // 6  i ih y
            (0.26f, 0.38f, 0.90f), // 7  w u
            (0.50f, 0.50f, 0.80f), // 8  o
            (0.60f, 0.60f, 0.50f), // 9  aw
            (0.50f, 0.60f, 0.50f), // 10 oy
            (0.62f, 0.80f, 0.20f), // 11 ay
            (0.32f, 0.80f, 0.20f), // 12 h
            (0.26f, 0.60f, 0.50f), // 13 r
            (0.30f, 0.80f, 0.12f), // 14 l
            (0.12f, 0.92f, 0.05f), // 15 s z
            (0.22f, 0.55f, 0.60f), // 16 sh ch jh
            (0.15f, 0.80f, 0.10f), // 17 th
            (0.10f, 0.85f, 0.10f), // 18 f v
            (0.20f, 0.80f, 0.10f), // 19 d t n
            (0.26f, 0.80f, 0.15f), // 20 k g ng
            (0.00f, 0.86f, 0.15f), // 21 p b m
        };

        private readonly SKBitmap _bitmap = new(WIDTH, HEIGHT, SKColorType.Bgra8888, SKAlphaType.Premul);
        private readonly byte[] _bgrBuffer = new byte[WIDTH * HEIGHT * 3];
        private readonly Random _rng = new();
        private int _frameCount;

        /// <param name="encoder">
        /// The encoder for the video, which the renderer owns; its formats are the ones
        /// offered. Null for raw BGR frames only (the snapshot preview).
        /// </param>
        /// <param name="loggerFactory">Logging; none if null.</param>
        public BoxyCartoonAvatarRenderer(IVideoEncoder encoder = null, ILoggerFactory loggerFactory = null)
            : base(encoder, VideoPixelFormatsEnum.Bgr,
                new AvatarRendererOptions { Width = WIDTH, Height = HEIGHT, FrameRate = DEFAULT_FRAMES_PER_SECOND, LoggerFactory = loggerFactory })
        {
        }

        // Animation state, written by the speaker thread, read by the render thread.
        private volatile int _currentViseme;
        private volatile bool _isSpeaking;

        /// <summary>The current Azure viseme id (0-21) to render the mouth for.</summary>
        public int CurrentViseme { get => _currentViseme; set => _currentViseme = value; }

        /// <summary>When true a little extra "live" jitter/glitch is added.</summary>
        public bool IsSpeaking { get => _isSpeaking; set => _isSpeaking = value; }

        // --- The mouth: driven by the session's audio ----------------------------------------
        // PacesAudioInternally stays false: the amplitude heuristic reacts at once, so the
        // session pushes the audio in time with playback.

        /// <summary>Enter the talking state (adds glitch liveliness while an utterance plays).</summary>
        public override void BeginSpeech() => _isSpeaking = true;

        /// <summary>
        /// Drive the mouth from a window of the audio that is currently sounding: take its RMS,
        /// normalise to a 0..1 loudness and pick a viseme. A neural renderer would instead enqueue
        /// this PCM to its model; here the "model" is the amplitude->viseme mapping.
        /// </summary>
        public override void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
        {
            if (pcm16.Length == 0)
            {
                return;
            }

            double sumSq = 0;
            for (int i = 0; i < pcm16.Length; i++)
            {
                double s = pcm16[i];
                sumSq += s * s;
            }
            float level = (float)Math.Min(1.0, Math.Sqrt(sumSq / pcm16.Length) / EnvelopeRmsRef);
            _currentViseme = VisemeForLevel(level);
        }

        /// <summary>Leave the talking state and close the mouth.</summary>
        public override void EndSpeech()
        {
            _currentViseme = 0;
            _isSpeaking = false;
        }

        /// <summary>Maps a normalised loudness level (0..1) to a viseme id, rotating within each band for liveliness.</summary>
        private int VisemeForLevel(float level)
        {
            if (level < 0.15f)
            {
                return 0; // closed / silence
            }

            int[] band = level < 0.40f ? LowVisemes : level < 0.70f ? MidVisemes : HighVisemes;
            return band[_visemeRotation++ % band.Length];
        }

        /// <summary>Draws the next frame on the base's timer thread, as BGR.</summary>
        protected override byte[] DrawFrame(TimeSpan sinceLastFrame)
        {
            _frameCount++;

            using (var canvas = new SKCanvas(_bitmap))
            {
                DrawScene(canvas, _frameCount);
                //ApplyGlitch(canvas, _frameCount);
            }

            BgraToBgr(_bitmap.GetPixelSpan(), _bgrBuffer);
            return _bgrBuffer;
        }

        /// <summary>
        /// Renders a single frame for the given viseme and writes it to a PNG. Handy for
        /// eyeballing the avatar without standing up a full WebRTC call.
        /// </summary>
        public void SaveSnapshot(string path, int visemeId)
        {
            _currentViseme = visemeId;
            using (var canvas = new SKCanvas(_bitmap))
            {
                DrawScene(canvas, 12);
                //ApplyGlitch(canvas, 12);
            }
            using var image = SKImage.FromBitmap(_bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Png, 90);
            using var fs = System.IO.File.OpenWrite(path);
            data.SaveTo(fs);
        }

        private static void BgraToBgr(ReadOnlySpan<byte> bgra, byte[] bgr)
        {
            int j = 0;
            for (int i = 0; i < bgra.Length; i += 4)
            {
                bgr[j++] = bgra[i];     // B
                bgr[j++] = bgra[i + 1]; // G
                bgr[j++] = bgra[i + 2]; // R
            }
        }

        private void DrawScene(SKCanvas canvas, int frame)
        {
            canvas.Clear(new SKColor(0x05, 0x03, 0x10));

            DrawRetroGrid(canvas, frame);
            DrawHead(canvas, frame);
        }

        private static void DrawRetroGrid(SKCanvas canvas, int frame)
        {
            using var grid = new SKPaint { Color = new SKColor(0x20, 0xC0, 0xE0, 0x55), StrokeWidth = 2, IsAntialias = true };

            // Receding horizontal lines that scroll downward for a sense of motion.
            int offset = frame % 40;
            for (int i = 0; i < 14; i++)
            {
                float y = (i * 40 + offset) % HEIGHT;
                canvas.DrawLine(0, y, WIDTH, y, grid);
            }

            // Static vertical lines.
            for (int x = 0; x <= WIDTH; x += 40)
            {
                canvas.DrawLine(x, 0, x, HEIGHT, grid);
            }
        }

        private void DrawHead(SKCanvas canvas, int frame)
        {
            float cx = WIDTH / 2f;
            // Subtle bob so the head never looks frozen.
            float bob = (float)Math.Sin(frame / 6.0) * 3f;
            float cy = HEIGHT / 2f + bob;

            // Hair / head block (slicked back, blocky).
            using (var hair = new SKPaint { Color = new SKColor(0x8A, 0x52, 0x16), IsAntialias = true })
            {
                canvas.DrawRoundRect(cx - 150, cy - 220, 300, 200, 40, 40, hair);
            }

            // Face.
            using (var face = new SKPaint { Color = new SKColor(0xE0, 0x96, 0x4A), IsAntialias = true })
            {
                canvas.DrawRoundRect(cx - 130, cy - 170, 260, 320, 60, 60, face);
            }

            // Cheek shading for a bit of plastic CGI relief.
            using (var shade = new SKPaint { Color = new SKColor(0x00, 0x00, 0x00, 0x22), IsAntialias = true })
            {
                canvas.DrawRoundRect(cx + 60, cy - 150, 70, 280, 40, 40, shade);
            }

            // Sunglasses.
            using (var glass = new SKPaint { Color = new SKColor(0x10, 0x10, 0x18), IsAntialias = true })
            using (var rim = new SKPaint { Color = new SKColor(0x20, 0xC0, 0xE0), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 4 })
            {
                var lensL = new SKRect(cx - 110, cy - 90, cx - 10, cy - 30);
                var lensR = new SKRect(cx + 10, cy - 90, cx + 110, cy - 30);
                canvas.DrawRoundRect(lensL, 14, 14, glass);
                canvas.DrawRoundRect(lensR, 14, 14, glass);
                canvas.DrawRoundRect(lensL, 14, 14, rim);
                canvas.DrawRoundRect(lensR, 14, 14, rim);
                canvas.DrawLine(cx - 10, cy - 75, cx + 10, cy - 75, rim);

                // Moving reflection streak across the lenses.
                using var refl = new SKPaint { Color = new SKColor(0xFF, 0xFF, 0xFF, 0x40), StrokeWidth = 6 };
                float rx = cx - 110 + (frame * 6 % 220);
                canvas.DrawLine(rx, cy - 90, rx - 20, cy - 30, refl);
            }

            DrawMouth(canvas, cx, cy + 70, _currentViseme);
        }

        private void DrawMouth(SKCanvas canvas, float cx, float cy, int visemeId)
        {
            if (visemeId < 0 || visemeId >= _visemeShapes.Length)
            {
                visemeId = 0;
            }

            var (open, spread, round) = _visemeShapes[visemeId];

            float hw = 70f * spread * (1f - 0.45f * round);
            float hh = Math.Max(2f, 46f * open);

            // Inner mouth (dark).
            using (var inner = new SKPaint { Color = new SKColor(0x2A, 0x10, 0x10), IsAntialias = true })
            {
                canvas.DrawOval(cx, cy, hw, hh, inner);
            }

            // Upper teeth when the mouth is open enough.
            if (open > 0.18f)
            {
                canvas.Save();
                using (var builder = new SKPathBuilder())
                {
                    builder.AddOval(new SKRect(cx - hw, cy - hh, cx + hw, cy + hh));
                    using var clip = builder.Snapshot();
                    canvas.ClipPath(clip, SKClipOperation.Intersect, true);
                }
                using (var teeth = new SKPaint { Color = new SKColor(0xF1, 0xEF, 0xE8), IsAntialias = true })
                {
                    canvas.DrawRect(cx - hw, cy - hh, hw * 2, hh * 0.55f, teeth);
                }
                canvas.Restore();
            }

            // Lips.
            using (var lips = new SKPaint { Color = new SKColor(0xC0, 0x4A, 0x30), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 8 })
            {
                canvas.DrawOval(cx, cy, hw + 4, hh + 4, lips);
            }
        }

        private void ApplyGlitch(SKCanvas canvas, int frame)
        {
            // Always-on scanlines.
            using (var scan = new SKPaint { Color = new SKColor(0, 0, 0, 0x30), StrokeWidth = 1 })
            {
                for (int y = 0; y < HEIGHT; y += 3)
                {
                    canvas.DrawLine(0, y, WIDTH, y, scan);
                }
            }

            // Occasional horizontal datamosh slices (more often while speaking).
            int glitchChance = _isSpeaking ? 3 : 8;
            if (_rng.Next(glitchChance) != 0)
            {
                return;
            }

            using var snapshot = SKImage.FromBitmap(_bitmap);
            int slices = _rng.Next(1, 4);
            for (int i = 0; i < slices; i++)
            {
                int y = _rng.Next(HEIGHT);
                int h = _rng.Next(6, 26);
                int dx = _rng.Next(-30, 30);

                var src = new SKRect(0, y, WIDTH, y + h);
                var dst = new SKRect(dx, y, WIDTH + dx, y + h);

                using var tint = new SKPaint
                {
                    ColorFilter = SKColorFilter.CreateBlendMode(
                        _rng.Next(2) == 0 ? new SKColor(0xFF, 0x00, 0x60, 0x60) : new SKColor(0x00, 0xE0, 0xFF, 0x60),
                        SKBlendMode.Screen)
                };
                canvas.DrawImage(snapshot, src, dst, new SKSamplingOptions(SKFilterMode.Linear), tint);
            }
        }

        /// <summary>Frees the bitmap; the base calls this once the last frame has finished.</summary>
        protected override void Dispose(bool disposing)
        {
            _bitmap.Dispose();
        }
    }
}
