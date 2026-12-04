//-----------------------------------------------------------------------------
// Filename: MaxWav2LipAvatarRenderer.cs
//
// Description: Max Headroom's Wav2Lip head: Wav2LipAvatarRenderer
// with Max's photo and geometry from the conventional folder (or the environment),
// and his look over it - the animated room-corner louvres behind him, the zoom and
// the head jerks, and the VHS grade.
//
// The model and the photo aren't bundled with the CLI (Wav2Lip is licensed for
// non-commercial use), so both come from the Wav2Lip folder or the environment.
//
// Configuration (env):
//   WAV2LIP_DIR      the folder the files below are in (default C:\tools\wav2lip)
//   WAV2LIP_ONNX     path to the model                (default <WAV2LIP_DIR>\wav2lip-onnx\checkpoints\wav2lip_gan.onnx, else wav2lip.onnx)
//   NEURAL_PERSONA   front-facing face image          (default <WAV2LIP_DIR>\persona.jpg, .png or .webp)
//   NEURAL_MATTE     grayscale figure matte PNG       (default <WAV2LIP_DIR>\persona_alpha.png)
//   NEURAL_FACE_BOX  y1,y2,x1,x2 face box at 640x480  (default = the bundled Max persona's)
//   NEURAL_EYES      x,y,w,h[;x,y,w,h] blink eyes     (default = the Max persona's lit eye)
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 01 Dec 2026  Aaron Clauson   Created, from the Wav2Lip renderer's Max look and
//                              defaults when it moved to the Wav2LipAvatar library.
// 02 Dec 2026  Aaron Clauson   The renderer is back in this project.
// 02 Dec 2026  Aaron Clauson   The only avatar here: the cartoon left.
// 03 Dec 2026  Aaron Clauson   WAV2LIP_DIR, so a container looks for the persona as
//                              the app does; the model path's separators are portable.
// 04 Dec 2026  Aaron Clauson   Copied into the CLI from examples/RealtimeAgents/
//                              WebRTCMaxWav2Lip for the agent --avatar; the persona
//                              comes from the Wav2Lip folder, as the model does.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable disable
#pragma warning disable CS0618 // SkiaSharp 4's obsoletions, as the example builds with.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using SkiaSharp;

namespace SIPSorcery.Cli.Commands.Bridge;

/// <summary>The Wav2Lip head with Max's photo and look.</summary>
internal sealed class MaxWav2LipAvatarRenderer : Wav2LipAvatarRenderer
{
    /// <summary>Where the model, persona and matte are, unless WAV2LIP_DIR says.</summary>
    private const string DEFAULT_WAV2LIP_DIR = @"C:\tools\wav2lip";

    private const float ZOOM = 1.25f;              // figure fills the frame (per reference).
    private const int ZOOM_TOP = 70;               // top crop offset in zoomed px.
    private const int BG_EVERY = 3;                // re-render the slow background every Nth tick.

    private static readonly SKSamplingOptions LowSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    // The bundled Max persona's face box and lit eye, in the 640x480 frame.
    private static readonly SKRectI DefaultFaceBox = new(223, 140, 479, 406);
    private static readonly SKRectI DefaultEye = SKRectI.Create(275, 213, 62, 62);

    // The VHS grade, fixed.
    private readonly byte[] _postByte;                  // scanline*vignette per pixel, 0..255.
    private readonly byte[] _biasPost;                  // grade bias * post, per pixel BGR.
    private readonly int[] _gradeM;                     // 3x3 colour matrix, Q8 fixed point.

    // The background, redrawn every BG_EVERY frames (render thread only).
    private SKBitmap _bgCache;
    private int _bgCacheIdx = int.MinValue;

    /// <param name="encoder">The encoder for the video, which the renderer owns; null for raw BGR frames only.</param>
    /// <param name="loggerFactory">Logging; none if null.</param>
    public MaxWav2LipAvatarRenderer(IVideoEncoder encoder, ILoggerFactory loggerFactory = null)
        : base(encoder, Options(loggerFactory))
    {
        BuildGradeTables(out _postByte, out _biasPost, out _gradeM);
    }

    /// <summary>Max's model, photo, matte and geometry: the environment's, else the conventional ones.</summary>
    public static Wav2LipAvatarOptions Options(ILoggerFactory loggerFactory)
    {
        var eyes = Wav2LipAvatarOptions.ParseEyes(Environment.GetEnvironmentVariable("NEURAL_EYES"));
        return new Wav2LipAvatarOptions
        {
            ModelPath = ModelPath(),
            PersonaPath = PersonaPath(),
            MattePath = MattePath(),
            FaceBox = Wav2LipAvatarOptions.ParseFaceBox(Environment.GetEnvironmentVariable("NEURAL_FACE_BOX")) ?? DefaultFaceBox,
            Eyes = eyes.Count > 0 ? eyes : new[] { DefaultEye },
            LoggerFactory = loggerFactory,
        };
    }

    /// <summary>True when the model and persona files are on disk.</summary>
    public static bool FilesPresent() => File.Exists(ModelPath()) && File.Exists(PersonaPath());

    /// <summary>Loads and warms the model at app start; see <see cref="Wav2LipAvatarRenderer.PreloadAsync(string)"/>.</summary>
    public static Task PreloadAsync() => PreloadAsync(ModelPath());

    /// <summary>
    /// The model: WAV2LIP_ONNX, else its place in the Wav2Lip folder. The GAN variant is
    /// preferred; the plainer wav2lip.onnx export is taken if it's the one there.
    /// </summary>
    internal static string ModelPath()
    {
        if (Env("WAV2LIP_ONNX") is { } model)
        {
            return model;
        }

        string checkpoints = Path.Combine(Wav2LipDir(), "wav2lip-onnx", "checkpoints");
        string gan = Path.Combine(checkpoints, "wav2lip_gan.onnx");
        string plain = Path.Combine(checkpoints, "wav2lip.onnx");
        return !File.Exists(gan) && File.Exists(plain) ? plain : gan;
    }

    /// <summary>
    /// The photo: NEURAL_PERSONA, else the first of persona.jpg, .png and .webp in the Wav2Lip
    /// folder (the decoder sniffs the content, so the extension is cosmetic).
    /// </summary>
    internal static string PersonaPath()
    {
        if (Env("NEURAL_PERSONA") is { } persona)
        {
            return persona;
        }

        foreach (var name in new[] { "persona.jpg", "persona.png", "persona.webp" })
        {
            string candidate = Path.Combine(Wav2LipDir(), name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return Path.Combine(Wav2LipDir(), "persona.jpg");
    }

    /// <summary>The figure's matte: NEURAL_MATTE, else persona_alpha.png in the Wav2Lip folder. Optional.</summary>
    private static string MattePath() => Env("NEURAL_MATTE") ?? Path.Combine(Wav2LipDir(), "persona_alpha.png");

    /// <summary>The folder the model, persona and matte are in: WAV2LIP_DIR, else C:\tools\wav2lip.</summary>
    private static string Wav2LipDir() => Env("WAV2LIP_DIR") ?? DEFAULT_WAV2LIP_DIR;

    /// <summary>An environment variable, or null if it's unset or blank.</summary>
    private static string Env(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;

    // --- The look ---------------------------------------------------------------------------

    /// <summary>The louvred room corner, drawn at half size every few frames and scaled up.</summary>
    protected override void DrawBackground(SKCanvas canvas, int frameIndex)
    {
        if (_bgCache == null || frameIndex - _bgCacheIdx >= BG_EVERY || frameIndex < _bgCacheIdx)
        {
            _bgCache?.Dispose();
            _bgCache = RenderBackground(frameIndex / (double)FrameRate);
            _bgCacheIdx = frameIndex;
        }
        using var paint = new SKPaint();
        canvas.DrawBitmap(_bgCache, SKRect.Create(WIDTH, HEIGHT), LowSampling, paint);
    }

    /// <summary>Zoomed in to fill the frame, with the sway and Max's jerks.</summary>
    protected override SKMatrix FigureTransform(int frameIndex) =>
        PoseMatrix(frameIndex / (double)FrameRate).PreConcat(ZoomMatrix());

    /// <summary>Applies the colour grade (desat/dim matrix, wash+warm bias, scanline/vignette
    /// post map) while converting the composited BGRA frame to the encoder's BGR24.</summary>
    protected override void ToBgr(ReadOnlySpan<byte> src, byte[] bgr)
    {
        int m00 = _gradeM[0], m01 = _gradeM[1];
        for (int p = 0, s = 0, d = 0; p < WIDTH * HEIGHT; p++, s += 4, d += 3)
        {
            int b = src[s], g = src[s + 1], r = src[s + 2];
            // Desat+dim matrix: diag m00, off-diag m01 (symmetric across channels).
            int b2 = (m00 * b + m01 * (g + r)) >> 8;
            int g2 = (m00 * g + m01 * (b + r)) >> 8;
            int r2 = (m00 * r + m01 * (b + g)) >> 8;
            int post = _postByte[p];
            int bp = p * 3;
            bgr[d + 0] = (byte)Math.Min(255, ((b2 * post) >> 8) + _biasPost[bp + 0]);
            bgr[d + 1] = (byte)Math.Min(255, ((g2 * post) >> 8) + _biasPost[bp + 1]);
            bgr[d + 2] = (byte)Math.Min(255, ((r2 * post) >> 8) + _biasPost[bp + 2]);
        }
    }

    /// <summary>Frees the background as well as the persona.</summary>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _bgCache?.Dispose();
        _bgCache = null;
    }

    private static SKMatrix ZoomMatrix()
    {
        int x0 = (int)(WIDTH * ZOOM - WIDTH) / 2;
        var m = SKMatrix.CreateScale(ZOOM, ZOOM);
        return SKMatrix.CreateTranslation(-x0, -ZOOM_TOP).PreConcat(m);
    }

    /// <summary>Head micro-sway plus the occasional held "snap" (Max's signature jerks).</summary>
    private static SKMatrix PoseMatrix(double t)
    {
        double dx = 2.5 * Math.Sin(t * 0.7) + 1.5 * Math.Sin(t * 1.31);
        double dy = 1.2 * Math.Sin(t * 0.9 + 1.0);
        double rot = 0.7 * Math.Sin(t * 0.53);

        const double period = 3.7;
        int k = (int)(t / period);
        if (t - k * period < 0.24)
        {
            uint rng = (uint)(k * 2654435761) & 0xFFFF;
            // NOTE: cast before subtracting - with uint operands C# picks UNSIGNED arithmetic
            // (the int constants convert to uint), so e.g. 1u - 2 wraps to 4 billion and the
            // "small tilt" becomes a ~90 degree spin.
            dx += ((int)(rng % 9) - 4) * 1.6;
            dy += ((int)((rng >> 4) % 5) - 2) * 1.0;
            rot += ((int)((rng >> 8) % 5) - 2) * 0.6;
        }

        var m = SKMatrix.CreateRotationDegrees((float)rot, WIDTH / 2f, HEIGHT * 0.55f);
        return SKMatrix.CreateTranslation((float)dx, (float)dy).PreConcat(m);
    }

    // --- Background (port of the sidecar's isometric room-corner louvres) -----------------

    private static SKBitmap RenderBackground(double t)
    {
        // Half resolution (the upscale softens like the reference's VHS bloom).
        int bw = WIDTH / 2, bh = HEIGHT / 2;
        var bmp = new SKBitmap(new SKImageInfo(bw, bh, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Black);

        float vx = (float)(bw * 0.46 + 20 * Math.Cos(t * 0.13));
        float vy = (float)(bh * 0.76 + 12 * Math.Sin(t * 0.11));
        // Shallow, near-symmetric louvres per the reference (~15-18 deg from horizontal), meeting at
        // the central vertical seam - not the old steep 45 deg left wall.
        double aL = (17.0 + 3.0 * Math.Sin(t * 0.08)) * Math.PI / 180.0;
        double aR = (15.0 + 3.0 * Math.Sin(t * 0.06 + 1.0)) * Math.PI / 180.0;
        float diag = (float)Math.Sqrt(bw * bw + bh * bh);
        float R = 2f * diag;
        const float spacing = 13f;
        float phWall = (float)(t * 5.0 % spacing);
        float phFloor = (float)(t * 4.0 % spacing);

        var dL = ((float)-Math.Cos(aL), (float)Math.Sin(aL));
        var dR = ((float)Math.Cos(aR), (float)Math.Sin(aR));
        float degL = (float)(Math.Atan2(dL.Item2, dL.Item1) * 180.0 / Math.PI);
        float degR = (float)(Math.Atan2(dR.Item2, dR.Item1) * 180.0 / Math.PI);

        // (wedge start, wedge end, rule dir or null for floor, hue)
        // hue0 is HALF the final Skia hue (it is *2 below). Per the reference: left wall magenta
        // (~300), right wall green (~120), floor a purple blend behind the shoulders.
        var regions = new (float a1, float a2, (float, float)? dir, float hue)[]
        {
            (degL, 270f, dL, 150f),     // left wall  -> ~300 magenta.
            (-90f, degR, dR, 60f),      // right wall -> ~120 green.
            (degR, degL, null, 30f),    // floor: rules parallel to the LEFT wall's (~60 yellow).
        };

        for (int f = 0; f < regions.Length; f++)
        {
            var (a1, a2, dir, hue0) = regions[f];
            float hue = (float)(hue0 + 8 * Math.Sin(t * 0.07 + f * 2.1)) * 2f;   // Skia hue is 0..360.

            using var wedge = new SKPath();
            wedge.MoveTo(vx, vy);
            for (int i = 0; i <= 13; i++)
            {
                double deg = (a1 + (a2 - a1) * i / 13.0) * Math.PI / 180.0;
                wedge.LineTo(vx + R * (float)Math.Cos(deg), vy + R * (float)Math.Sin(deg));
            }
            wedge.Close();

            canvas.Save();
            canvas.ClipPath(wedge, antialias: true);
            canvas.DrawColor(SKColor.FromHsv(hue, 82f, 10f));   // near-black tinted panel.

            using var halo = new SKPaint { IsAntialias = true, StrokeWidth = 4, Color = SKColor.FromHsv(hue, 84f, 45f) };
            using var core = new SKPaint { IsAntialias = true, StrokeWidth = 1, Color = SKColor.FromHsv(hue - 12f, 51f, 100f) };

            if (dir.HasValue)
            {
                var (dx, dy) = dir.Value;
                for (int k = 0; k < 80; k++)
                {
                    float fy = vy - (k * spacing + phWall);
                    if (fy < -diag) { break; }
                    canvas.DrawLine(vx, fy, vx + dx * R, fy + dy * R, halo);
                    canvas.DrawLine(vx, fy, vx + dx * R, fy + dy * R, core);
                }
            }
            else
            {
                var (dx, dy) = dL;
                float px2 = (float)Math.Sin(aL), py2 = (float)Math.Cos(aL);   // step dir.
                for (int m = -40; m <= 40; m++)
                {
                    float off = m * spacing + phFloor;
                    float px = vx + px2 * off, py = vy + py2 * off;
                    canvas.DrawLine(px - dx * R, py - dy * R, px + dx * R, py + dy * R, halo);
                    canvas.DrawLine(px - dx * R, py - dy * R, px + dx * R, py + dy * R, core);
                }
            }
            canvas.Restore();
        }

        // Faint fold + seams.
        using var seam = new SKPaint { IsAntialias = true, StrokeWidth = 1, Color = new SKColor(16, 16, 24) };
        canvas.DrawLine(vx, vy, vx, vy - R, seam);
        canvas.DrawLine(vx, vy, vx + dL.Item1 * R, vy + dL.Item2 * R, seam);
        canvas.DrawLine(vx, vy, vx + dR.Item1 * R, vy + dR.Item2 * R, seam);

        return bmp;
    }

    /// <summary>Precomputes the grade: Q8 colour matrix, scanline*vignette post map, bias*post.</summary>
    private static void BuildGradeTables(out byte[] postByte, out byte[] biasPost, out int[] gradeM)
    {
        // out = ((0.88*I + 0.04*ones) * 0.92) * rgb * post + bias * post   (bias BGR = 10,14,20).
        gradeM = new[] { (int)Math.Round((0.88 * 0.92 + 0.12 / 3.0 * 0.92) * 256),   // diag incl. own share.
                         (int)Math.Round(0.12 / 3.0 * 0.92 * 256) };

        postByte = new byte[WIDTH * HEIGHT];
        biasPost = new byte[WIDTH * HEIGHT * 3];
        Span<float> bias = stackalloc float[] { 10f, 14f, 20f };
        for (int y = 0; y < HEIGHT; y++)
        {
            float ry = (y - HEIGHT / 2f) / (HEIGHT / 2f);
            float scan = y % 3 == 0 ? 0.84f : 1.0f;
            for (int x = 0; x < WIDTH; x++)
            {
                float rx = (x - WIDTH / 2f) / (WIDTH / 2f);
                float vig = Math.Clamp(1.06f - 0.30f * (rx * rx + ry * ry), 0.60f, 1.0f);
                float post = vig * scan;
                int p = y * WIDTH + x;
                postByte[p] = (byte)(post * 255f);
                for (int c = 0; c < 3; c++)
                {
                    biasPost[p * 3 + c] = (byte)Math.Clamp(bias[c] * post, 0f, 255f);
                }
            }
        }
    }
}
