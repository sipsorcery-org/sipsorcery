//-----------------------------------------------------------------------------
// Filename: CartoonFaceRenderer.cs
//
// Description: A flat cartoon face that talks: its mouth takes the shape of
// the vowel the package's lip sync hears in the voice, it blinks, its eyes
// wander a little and its eyebrows lift as it speaks. Drawn straight into BGRA
// with no native libraries, it's cheap at any size: a face for an agent that
// hasn't got one, or a starting point for drawing your own.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 01 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Diagnostics;
using SIPSorcery.RealtimeAgents.Avatars.LipSync;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.RealtimeAgents.Avatars;

/// <summary>
/// A flat cartoon face whose mouth moves with the voice it's given. The lip sync is
/// reactive (<see cref="AvatarRendererBase.PacesAudioInternally"/> is false) and the one
/// <see cref="GlbAvatarRenderer"/> uses: the voice's loudness opens the mouth and its
/// brightness chooses between an open "aa" and a spread "ee", so it needs no phoneme
/// timings.
/// </summary>
/// <remarks>
/// The face is drawn once; each frame copies it and redraws only the eyes, eyebrows and
/// mouth, anti-aliased, so a frame costs little more than the copy. It blinks every few
/// seconds, its eyes drift, and its eyebrows lift while it speaks. Frames are BGRA, at
/// any size; the face fills most of the frame's shorter side.
/// </remarks>
public sealed class CartoonFaceRenderer : AvatarRendererBase
{
    // The mouth opens fast and closes a little slower, as a real one does; a gap in the
    // voice longer than the hold shuts it rather than leaving it on the last window.
    private const double MOUTH_ATTACK_SECONDS = 0.025;
    private const double MOUTH_RELEASE_SECONDS = 0.08;
    private const double MOUTH_HOLD_SECONDS = 0.12;
    private const double BROW_SECONDS = 0.15;

    private const double BLINK_SECONDS = 0.16;
    private const double BLINK_MIN_GAP_SECONDS = 2.5;
    private const double BLINK_MAX_GAP_SECONDS = 5.5;

    // The head's radius as a share of the frame's shorter side, and its centre's height.
    private const double HEAD_RADIUS = 0.40;
    private const double HEAD_CENTRE_Y = 0.52;

    // The rest of the layout is in head radii, from the head's centre, y down.
    private const double OUTLINE = 0.025;
    private const double EYE_X = 0.33, EYE_Y = -0.12;
    private const double EYE_RX = 0.13, EYE_RY = 0.17;
    private const double IRIS = 0.085, PUPIL = 0.045, GLINT = 0.022;
    private const double GAZE = 0.03;
    private const double LASH = 0.025;
    private const double BROW_X = 0.34, BROW_Y = -0.47;
    private const double BROW_RX = 0.15, BROW_RY = 0.035, BROW_TILT = 0.15;
    private const double BROW_LIFT = 0.06;
    private const double CHEEK_X = 0.55, CHEEK_Y = 0.22;
    private const double CHEEK_RX = 0.15, CHEEK_RY = 0.09;
    private const double MOUTH_Y = 0.40;
    private const double MOUTH_LINE = 0.012;     // Half the shut mouth's thickness.
    private const double LIP = 0.02;
    private const double TEETH = 0.06;

    private readonly record struct Colour(byte R, byte G, byte B)
    {
        public static Colour Hex(int rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static readonly Colour SkyTop = Colour.Hex(0x1c2142);
    private static readonly Colour SkyBottom = Colour.Hex(0x0b0d1c);
    private static readonly Colour Glow = Colour.Hex(0xffb547);
    private static readonly Colour HeadOutline = Colour.Hex(0xc8791a);
    private static readonly Colour HeadLight = Colour.Hex(0xffe58a);
    private static readonly Colour HeadDark = Colour.Hex(0xf6a828);
    private static readonly Colour Shine = Colour.Hex(0xffffff);
    private static readonly Colour Cheek = Colour.Hex(0xff7a6b);
    private static readonly Colour Brow = Colour.Hex(0x6b4423);
    private static readonly Colour EyeOutline = Colour.Hex(0x3d2b1f);
    private static readonly Colour EyeWhite = Colour.Hex(0xfdfcf7);
    private static readonly Colour Iris = Colour.Hex(0x5b3a1e);
    private static readonly Colour Pupil = Colour.Hex(0x1a1110);
    private static readonly Colour Lips = Colour.Hex(0xb5541c);
    private static readonly Colour MouthInside = Colour.Hex(0x6e1e28);
    private static readonly Colour Teeth = Colour.Hex(0xfffaf0);
    private static readonly Colour Tongue = Colour.Hex(0xe2646e);

    // A mouth shape, in head radii: half its width, how far it opens above and below the
    // line between its corners, and how far the corners sit above its middle (a smile).
    private readonly record struct MouthShape(double HalfWidth, double Top, double Bottom, double Smile)
    {
        // This shape moved by a viseme's weight of the way from rest to that viseme.
        public MouthShape Plus(in MouthShape viseme, double weight) => new(
            HalfWidth + (viseme.HalfWidth - RestMouth.HalfWidth) * weight,
            Top + (viseme.Top - RestMouth.Top) * weight,
            Bottom + (viseme.Bottom - RestMouth.Bottom) * weight,
            Smile + (viseme.Smile - RestMouth.Smile) * weight);
    }

    private static readonly MouthShape RestMouth = new(0.30, 0.00, 0.00, 0.07);
    private static readonly MouthShape AaMouth = new(0.28, 0.08, 0.24, 0.03);
    private static readonly MouthShape IhMouth = new(0.32, 0.05, 0.12, 0.05);
    private static readonly MouthShape OuMouth = new(0.13, 0.08, 0.10, 0.00);
    private static readonly MouthShape EeMouth = new(0.38, 0.04, 0.09, 0.07);
    private static readonly MouthShape OhMouth = new(0.20, 0.12, 0.16, 0.00);

    private static readonly double TicksToSeconds = 1.0 / Stopwatch.Frequency;

    // Left and right of the middle, for the features that come in pairs.
    private static readonly int[] Sides = { -1, 1 };

    private readonly AmplitudeLipSyncDriver _lipSync = new();
    private readonly Random _random = new();

    // The face without its eyes, eyebrows and mouth, drawn once; each frame starts as a copy.
    private readonly byte[] _face;
    private readonly byte[] _frame;

    private readonly double _radius;
    private readonly double _centreX;
    private readonly double _centreY;

    // The mouth: set by the audio, read by the render loop.
    private readonly object _mouthLock = new();
    private bool _speaking;
    private VisemeWeights _mouthTarget;
    private long _lastPushAt;

    // Render loop only.
    private VisemeWeights _mouth;
    private double _brow;
    private double _time;
    private double _blinkStartedAt = double.NegativeInfinity;
    private double _nextBlinkAt;

    /// <summary>Creates a cartoon face; it draws nothing until <see cref="AvatarRendererBase.StartVideo"/>.</summary>
    /// <param name="encoder">
    /// The video encoder, which the face owns and disposes. Null for raw frames only
    /// (<see cref="AvatarRendererBase.OnVideoSourceRawSample"/>).
    /// </param>
    /// <param name="options">Frame size, frame rate and logging; the defaults if null.</param>
    public CartoonFaceRenderer(IVideoEncoder? encoder, AvatarRendererOptions? options = null)
        : base(encoder, VideoPixelFormatsEnum.Bgra, options)
    {
        _radius = Math.Min(Width, Height) * HEAD_RADIUS;
        _centreX = Width / 2.0;
        _centreY = Height * HEAD_CENTRE_Y;

        _face = new byte[Width * Height * 4];
        _frame = new byte[_face.Length];
        DrawFace();

        _nextBlinkAt = 1 + _random.NextDouble() * 2;
    }

    // --- The mouth ---------------------------------------------------------------------

    /// <inheritdoc/>
    public override void BeginSpeech()
    {
        long now = Stopwatch.GetTimestamp();
        lock (_mouthLock)
        {
            _speaking = true;
            _mouthTarget = VisemeWeights.Silent;
            _lastPushAt = now;
        }
    }

    /// <inheritdoc/>
    public override void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        if (pcm16.Length == 0 || sampleRateHz <= 0)
        {
            return;
        }

        float[]? rented = null;
        Span<float> samples = pcm16.Length <= 2048
            ? stackalloc float[pcm16.Length]
            : (rented = ArrayPool<float>.Shared.Rent(pcm16.Length)).AsSpan(0, pcm16.Length);
        try
        {
            for (int i = 0; i < pcm16.Length; i++)
            {
                samples[i] = pcm16[i] / 32768f;
            }
            var target = _lipSync.Analyze(samples, sampleRateHz);

            long now = Stopwatch.GetTimestamp();
            lock (_mouthLock)
            {
                _mouthTarget = target;
                _lastPushAt = now;
            }
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<float>.Shared.Return(rented);
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>The mouth buffers nothing, so this is also what <see cref="AvatarRendererBase.AbortSpeech"/> does.</remarks>
    public override void EndSpeech()
    {
        lock (_mouthLock)
        {
            _speaking = false;
            _mouthTarget = VisemeWeights.Silent;
        }
    }

    // --- The frame ---------------------------------------------------------------------

    /// <inheritdoc/>
    protected override byte[] DrawFrame(TimeSpan sinceLastFrame)
    {
        double dt = sinceLastFrame.TotalSeconds;
        _time += dt;
        UpdateMouth(Stopwatch.GetTimestamp(), dt);

        // The eyebrows follow how open the mouth is, slower than the mouth itself.
        double open = Math.Min(1, Total(_mouth));
        _brow += (open - _brow) * (1 - Math.Exp(-dt / BROW_SECONDS));

        _face.AsSpan().CopyTo(_frame);
        DrawBrows();
        DrawEyes(BlinkAmount());
        DrawMouth(Shape(_mouth));
        return _frame;
    }

    // Eases the mouth towards the shape the latest audio asked for.
    private void UpdateMouth(long now, double dt)
    {
        VisemeWeights target;
        lock (_mouthLock)
        {
            bool fresh = (now - _lastPushAt) * TicksToSeconds < MOUTH_HOLD_SECONDS;
            target = _speaking && fresh ? _mouthTarget : VisemeWeights.Silent;
        }

        double tau = Total(target) >= Total(_mouth) ? MOUTH_ATTACK_SECONDS : MOUTH_RELEASE_SECONDS;
        float alpha = (float)(1.0 - Math.Exp(-dt / tau));
        _mouth = _mouth.LerpTo(target, alpha);
    }

    // How shut the eyes are, 0 to 1: a quick close and open every few seconds.
    private double BlinkAmount()
    {
        if (_time >= _nextBlinkAt)
        {
            _blinkStartedAt = _time;
            _nextBlinkAt = _time + BLINK_MIN_GAP_SECONDS + _random.NextDouble() * (BLINK_MAX_GAP_SECONDS - BLINK_MIN_GAP_SECONDS);
        }
        double t = (_time - _blinkStartedAt) / BLINK_SECONDS;
        return t is >= 0 and < 1 ? Math.Sin(Math.PI * t) : 0;
    }

    // The visemes as one mouth shape: rest, moved towards each viseme by its weight.
    private static MouthShape Shape(in VisemeWeights w)
    {
        double total = Total(w);
        double scale = total > 1 ? 1 / total : 1;
        return RestMouth
            .Plus(AaMouth, w.Aa * scale)
            .Plus(IhMouth, w.Ih * scale)
            .Plus(OuMouth, w.Ou * scale)
            .Plus(EeMouth, w.Ee * scale)
            .Plus(OhMouth, w.Oh * scale);
    }

    private static float Total(in VisemeWeights w) => w.Aa + w.Ih + w.Ou + w.Ee + w.Oh;

    // --- Drawing -----------------------------------------------------------------------

    // The background and the head, with its cheeks; everything that doesn't move.
    private void DrawFace()
    {
        double r = _radius;

        for (int y = 0; y < Height; y++)
        {
            var sky = Mix(SkyTop, SkyBottom, Height > 1 ? (double)y / (Height - 1) : 0);
            for (int x = 0; x < Width; x++)
            {
                int i = (y * Width + x) * 4;
                _face[i] = sky.B;
                _face[i + 1] = sky.G;
                _face[i + 2] = sky.R;
                _face[i + 3] = 255;
            }
        }

        // A warm glow around the head, then the head over it, lit from the top left.
        double glow = r * 1.5;
        Rows(_centreY - glow, _centreY + glow, out int top, out int bottom);
        Columns(_centreX - glow, _centreX + glow, out int left, out int right);
        double lightX = _centreX - 0.35 * r, lightY = _centreY - 0.45 * r;
        for (int y = top; y <= bottom; y++)
        {
            double dy = y + 0.5 - _centreY;
            for (int x = left; x <= right; x++)
            {
                double dx = x + 0.5 - _centreX;
                double distance = Math.Sqrt(dx * dx + dy * dy);
                int i = (y * Width + x) * 4;

                double fade = Math.Clamp((distance - r) / (glow - r), 0, 1);
                Blend(_face, i, Glow, 0.28 * (1 - fade) * (1 - fade));

                Blend(_face, i, HeadOutline, Coverage(r - distance));

                double lx = x + 0.5 - lightX, ly = y + 0.5 - lightY;
                var skin = Mix(HeadLight, HeadDark, Math.Min(1, Math.Sqrt(lx * lx + ly * ly) / (1.7 * r)));
                Blend(_face, i, skin, Coverage(r * (1 - OUTLINE) - distance));
            }
        }

        FillEllipse(_face, _centreX - 0.42 * r, _centreY - 0.62 * r, 0.18 * r, 0.09 * r, -0.6, Shine, 0.18);
        foreach (int side in Sides)
        {
            FillEllipse(_face, _centreX + side * CHEEK_X * r, _centreY + CHEEK_Y * r, CHEEK_RX * r, CHEEK_RY * r, 0, Cheek, 0.35);
        }
    }

    private void DrawBrows()
    {
        double r = _radius;
        double y = _centreY + (BROW_Y - BROW_LIFT * _brow) * r;
        foreach (int side in Sides)
        {
            // Tilted so the outer ends sit lower: a friendly look.
            FillEllipse(_frame, _centreX + side * BROW_X * r, y, BROW_RX * r, BROW_RY * r, side * BROW_TILT, Brow);
        }
    }

    private void DrawEyes(double blink)
    {
        double r = _radius;
        double gazeX = GAZE * r * Math.Sin(_time * 0.31 + 2 * Math.Sin(_time * 0.07));
        double gazeY = GAZE * r * 0.6 * Math.Sin(_time * 0.23 + 1.0);
        double eyeY = _centreY + EYE_Y * r;
        double outerRx = (EYE_RX + OUTLINE) * r, outerRy = (EYE_RY + OUTLINE) * r;

        foreach (int side in Sides)
        {
            double eyeX = _centreX + side * EYE_X * r;
            FillEllipse(_frame, eyeX, eyeY, outerRx, outerRy, 0, EyeOutline);
            FillEllipse(_frame, eyeX, eyeY, EYE_RX * r, EYE_RY * r, 0, EyeWhite);

            double irisX = eyeX + gazeX, irisY = eyeY + gazeY;
            FillEllipse(_frame, irisX, irisY, IRIS * r, IRIS * r, 0, Iris);
            FillEllipse(_frame, irisX, irisY, PUPIL * r, PUPIL * r, 0, Pupil);
            FillEllipse(_frame, irisX - 0.03 * r, irisY - 0.035 * r, GLINT * r, GLINT * r, 0, EyeWhite);

            if (blink > 0)
            {
                // The lids are the skin behind the eye, drawn back over it from above and
                // below until they meet in the middle, with a lash line where the top one is.
                // They reach a little past the eye, so its soft edge doesn't show through.
                double upper = eyeY - outerRy + blink * outerRy;
                double lower = eyeY + outerRy - blink * outerRy;
                double lidRx = outerRx + 1.5, lidRy = outerRy + 1.5;
                FillEllipse(_frame, eyeX, eyeY, lidRx, lidRy, 0, default, from: _face, clipBottom: upper);
                FillEllipse(_frame, eyeX, eyeY, lidRx, lidRy, 0, default, from: _face, clipTop: lower);
                double lash = LASH * r / 2;
                FillEllipse(_frame, eyeX, eyeY, outerRx, outerRy, 0, EyeOutline, clipTop: upper - lash, clipBottom: upper + lash);
            }
        }
    }

    // The mouth: lips around an opening, with the top teeth and the tongue showing as it
    // opens. Shut, it's a smiling line that tapers to its corners.
    private void DrawMouth(in MouthShape shape)
    {
        double r = _radius;
        double halfWidth = shape.HalfWidth * r, top = shape.Top * r, bottom = shape.Bottom * r, smile = shape.Smile * r;
        double line = MOUTH_LINE * r, lip = LIP * r;
        double teeth = Math.Min(TEETH * r, 0.3 * (top + bottom));
        double tongue = 0.4 * bottom;
        double cy = _centreY + MOUTH_Y * r;
        if (halfWidth <= 0)
        {
            return;
        }

        double outerHalfWidth = halfWidth + lip;
        Rows(cy - Math.Abs(smile) - top - line - lip, cy + Math.Abs(smile) + bottom + line + lip, out int y0, out int y1);
        Columns(_centreX - outerHalfWidth, _centreX + outerHalfWidth, out int x0, out int x1);

        for (int y = y0; y <= y1; y++)
        {
            double py = y + 0.5;
            for (int x = x0; x <= x1; x++)
            {
                double dx = x + 0.5 - _centreX;
                double across = Math.Abs(dx);
                double u = Math.Min(1, across / halfWidth);
                double q = Math.Sqrt(1 - u * u);
                double qOuter = Math.Sqrt(Math.Max(0, 1 - (across / outerHalfWidth) * (across / outerHalfWidth)));

                // The line between the corners, its middle lower than its ends by the smile.
                double middle = cy + smile * (0.5 - u * u);
                double thin = line * Math.Sqrt(q);
                double openTop = middle - Math.Max(top * q, thin);
                double openBottom = middle + Math.Max(bottom * q, thin);
                double rim = lip * Math.Sqrt(qOuter);

                double lips = Coverage(outerHalfWidth - across) * Coverage(py - (openTop - rim)) * Coverage(openBottom + rim - py);
                if (lips <= 0)
                {
                    continue;
                }
                int i = (y * Width + x) * 4;
                Blend(_frame, i, Lips, lips);

                double opening = Coverage(halfWidth - across) * Coverage(py - openTop) * Coverage(openBottom - py);
                if (opening <= 0)
                {
                    continue;
                }
                Blend(_frame, i, MouthInside, opening);
                if (teeth > 0)
                {
                    Blend(_frame, i, Teeth, opening * Coverage(openTop + teeth * q - py));
                }
                if (tongue > 0)
                {
                    Blend(_frame, i, Tongue, opening * Coverage(py - (openBottom - tongue * q)));
                }
            }
        }
    }

    /// <summary>
    /// Fills an ellipse, anti-aliased, optionally turned and cut off above or below a row.
    /// The colour comes from <paramref name="from"/>'s pixels instead when it's given.
    /// </summary>
    private void FillEllipse(byte[] image, double cx, double cy, double rx, double ry, double angle, Colour colour,
        double opacity = 1, byte[]? from = null,
        double clipTop = double.NegativeInfinity, double clipBottom = double.PositiveInfinity)
    {
        if (rx <= 0 || ry <= 0 || opacity <= 0)
        {
            return;
        }

        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double reachX = Math.Sqrt(rx * rx * cos * cos + ry * ry * sin * sin);
        double reachY = Math.Sqrt(rx * rx * sin * sin + ry * ry * cos * cos);
        Rows(Math.Max(cy - reachY, clipTop), Math.Min(cy + reachY, clipBottom), out int y0, out int y1);
        Columns(cx - reachX, cx + reachX, out int x0, out int x1);
        double irx2 = 1 / (rx * rx), iry2 = 1 / (ry * ry);

        for (int y = y0; y <= y1; y++)
        {
            double py = y + 0.5;
            double clip = Coverage(py - clipTop) * Coverage(clipBottom - py) * opacity;
            if (clip <= 0)
            {
                continue;
            }
            double dy = py - cy;
            for (int x = x0; x <= x1; x++)
            {
                double dx = x + 0.5 - cx;
                double lx = dx * cos + dy * sin, ly = dy * cos - dx * sin;

                // The distance to the edge, from the implicit form's value over its gradient.
                double f = lx * lx * irx2 + ly * ly * iry2 - 1;
                double gx = lx * irx2, gy = ly * iry2;
                double gradient = 2 * Math.Sqrt(gx * gx + gy * gy);
                double inside = gradient > 1e-12 ? Coverage(-f / gradient) : (f < 0 ? 1 : 0);

                int i = (y * Width + x) * 4;
                if (from != null)
                {
                    Blend(image, i, new Colour(from[i + 2], from[i + 1], from[i]), inside * clip);
                }
                else
                {
                    Blend(image, i, colour, inside * clip);
                }
            }
        }
    }

    // The rows a span covers, a pixel either side for the anti-aliasing, inside the frame.
    private void Rows(double from, double to, out int first, out int last)
    {
        first = Math.Max(0, (int)Math.Floor(from) - 1);
        last = Math.Min(Height - 1, (int)Math.Ceiling(to) + 1);
    }

    private void Columns(double from, double to, out int first, out int last)
    {
        first = Math.Max(0, (int)Math.Floor(from) - 1);
        last = Math.Min(Width - 1, (int)Math.Ceiling(to) + 1);
    }

    /// <summary>How much of a pixel is inside an edge, from its centre's distance inside it in pixels.</summary>
    private static double Coverage(double distanceInside) => Math.Clamp(distanceInside + 0.5, 0, 1);

    private static Colour Mix(Colour a, Colour b, double t) => new(
        (byte)(a.R + (b.R - a.R) * t + 0.5),
        (byte)(a.G + (b.G - a.G) * t + 0.5),
        (byte)(a.B + (b.B - a.B) * t + 0.5));

    // Paints a colour over a BGRA pixel by an amount, 0 to 1.
    private static void Blend(byte[] image, int i, Colour colour, double amount)
    {
        if (amount <= 0)
        {
            return;
        }
        if (amount >= 1)
        {
            image[i] = colour.B;
            image[i + 1] = colour.G;
            image[i + 2] = colour.R;
            return;
        }
        int a = (int)(amount * 256);
        image[i] = (byte)(image[i] + ((colour.B - image[i]) * a >> 8));
        image[i + 1] = (byte)(image[i + 1] + ((colour.G - image[i + 1]) * a >> 8));
        image[i + 2] = (byte)(image[i + 2] + ((colour.R - image[i + 2]) * a >> 8));
    }
}
