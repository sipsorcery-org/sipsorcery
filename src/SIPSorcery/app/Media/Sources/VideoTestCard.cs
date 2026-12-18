//-----------------------------------------------------------------------------
// Filename: VideoTestCard.cs
//
// Description: Draws the frames of the VideoTestCardSource: an I420 test card
// for a person to judge a video stream by eye. It is the softphone's diagnostic
// test pattern (src/Softphone/desktop/wwwroot/video.js), which draws the same
// picture on a canvas, drawn here without a graphics library so the library
// can generate it on any platform.
//
// Author(s):
// Claude Code
//
// History:
// 18 Dec 2026  Claude Code    Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Globalization;

namespace SIPSorcery.Media
{
    /// <summary>
    /// Draws a test card into I420 frames. Each part of the picture shows a different fault:
    /// <list type="bullet">
    /// <item>75% colour bars across the top, so wrong colours or swapped chroma planes are obvious;</item>
    /// <item>a stepped grey ramp and a smooth gradient below them, for contrast and banding;</item>
    /// <item>a marker sweeping across the ramp, once every four seconds, so stutter is obvious;</item>
    /// <item>a dial with one tick per frame of a second and a hand on this frame's tick, so a dropped
    /// frame shows as a skipped tick and a repeated one as a hand that stays put;</item>
    /// <item>a clock to the millisecond, so the delay can be read by comparing the picture the far end
    /// receives with the sender's screen;</item>
    /// <item>a frame counter, the frame size and rate, and a label (the source puts the codec there).</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// The static parts are drawn once; each frame copies them and draws the moving parts on top,
    /// which is cheap next to an encode. The layout is designed on a 1280x720 frame, the softphone's,
    /// and scaled to the frame size, so other aspect ratios are stretched rather than cropped.
    /// </remarks>
    internal sealed class VideoTestCard
    {
        /// <summary>The smallest width or height a test card can be drawn at.</summary>
        public const int MINIMUM_DIMENSION = 16;

        // The layout, in pixels of the 1280x720 design frame.
        private const double DESIGN_WIDTH = 1280;
        private const double DESIGN_HEIGHT = 720;
        private const double BARS_BOTTOM = 430;
        private const double RAMP_BOTTOM = 500;
        private const double GRADIENT_BOTTOM = 530;     // And the top of the footer.
        private const double DIAL_CENTRE_Y = 215;
        private const double DIAL_RADIUS = 150;
        private const double DIAL_BACKGROUND_RADIUS = DIAL_RADIUS + 18;
        private const double DIAL_BACKGROUND_ALPHA = 0.88;
        private const double TICK_LENGTH = 22;
        private const double TICK_WIDTH = 3;
        private const double LIT_TICK_WIDTH = 6;
        private const double HAND_INSET = 30;
        private const double HAND_WIDTH = 8;
        private const double TICK_NUMBER_RADIUS = 62;
        private const double MARKER_WIDTH = 6;
        private const double CLOCK_Y = 600;
        private const double FOOTER_TEXT_Y = 680;
        private const double FOOTER_MARGIN = 40;

        // Font sizes, as the canvas's pixel sizes, and how many of those make one pixel of a glyph.
        private const double CLOCK_FONT = 64;
        private const double FOOTER_FONT = 28;
        private const double TICK_NUMBER_FONT = 36;
        private const double FONT_PIXELS_PER_GLYPH_PIXEL = 8;

        private const int RAMP_STEPS = 11;
        private const int MARKER_SWEEP_SECONDS = 4;
        private const int COUNTER_DIGITS = 6;
        private const int COUNTER_MODULUS = 1_000_000;
        private const int GLYPH_WIDTH = 5;
        private const int GLYPH_HEIGHT = 7;

        private enum Align { Left, Centre, Right }

        private readonly struct Yuv
        {
            public readonly byte Y;
            public readonly byte U;
            public readonly byte V;

            public Yuv(byte y, byte u, byte v)
            {
                Y = y;
                U = u;
                V = v;
            }
        }

        // BT.601 limited range Y, U, V for 75% colour bars, left to right.
        private static readonly Yuv[] Bars =
        {
            new Yuv(180, 128, 128), // white
            new Yuv(162, 44, 142),  // yellow
            new Yuv(131, 156, 44),  // cyan
            new Yuv(112, 72, 58),   // green
            new Yuv(84, 184, 198),  // magenta
            new Yuv(65, 100, 212),  // red
            new Yuv(35, 212, 114),  // blue
        };

        private static readonly Yuv White = FromRgb(255, 255, 255);
        private static readonly Yuv Black = FromRgb(0, 0, 0);
        private static readonly Yuv Footer = FromRgb(0x10, 0x14, 0x18);
        private static readonly Yuv FooterText = FromRgb(0x9f, 0xb3, 0xad);
        private static readonly Yuv Tick = FromRgb(0x56, 0x64, 0x5f);
        private static readonly Yuv Hand = FromRgb(0xff, 0xd6, 0x0a);
        private static readonly Yuv Marker = FromRgb(0xff, 0x2d, 0x55);

        // 5x7 glyphs, one byte per row, the low five bits are the pixels (bit 4 is the left column).
        // Lower case letters are drawn as upper case, and a character not here as a space.
        private const string GLYPH_CHARACTERS = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ:.-";

        private static readonly byte[] Glyphs =
        {
            0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E, // 0
            0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E, // 1
            0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F, // 2
            0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E, // 3
            0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02, // 4
            0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E, // 5
            0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E, // 6
            0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08, // 7
            0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E, // 8
            0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C, // 9
            0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11, // A
            0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E, // B
            0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E, // C
            0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C, // D
            0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F, // E
            0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10, // F
            0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F, // G
            0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11, // H
            0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E, // I
            0x07, 0x02, 0x02, 0x02, 0x02, 0x12, 0x0C, // J
            0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11, // K
            0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F, // L
            0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11, // M
            0x11, 0x11, 0x19, 0x15, 0x13, 0x11, 0x11, // N
            0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E, // O
            0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10, // P
            0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D, // Q
            0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11, // R
            0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E, // S
            0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04, // T
            0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E, // U
            0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04, // V
            0x11, 0x11, 0x11, 0x15, 0x15, 0x15, 0x0A, // W
            0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11, // X
            0x11, 0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, // Y
            0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F, // Z
            0x00, 0x0C, 0x0C, 0x00, 0x0C, 0x0C, 0x00, // :
            0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C, // .
            0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00, // -
        };

        private readonly int _width;
        private readonly int _height;
        private readonly int _fps;
        private readonly double _scaleX;
        private readonly double _scaleY;
        private readonly double _scale;        // For round things and text, so they keep their shape.
        private readonly double _dialX;
        private readonly double _dialY;
        private readonly int _barsBottom;
        private readonly int _gradientBottom;
        private readonly byte[] _background;

        /// <summary>
        /// Creates a test card for frames of the given size and rate.
        /// </summary>
        /// <param name="width">The frame width: even, and at least <see cref="MINIMUM_DIMENSION"/>.</param>
        /// <param name="height">The frame height: even, and at least <see cref="MINIMUM_DIMENSION"/>.</param>
        /// <param name="fps">The frame rate: the dial has a tick for each frame of a second.</param>
        public VideoTestCard(int width, int height, int fps)
        {
            CheckDimension(width, nameof(width));
            CheckDimension(height, nameof(height));
            if (fps < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(fps), fps, "The frame rate must be at least 1.");
            }

            _width = width;
            _height = height;
            _fps = fps;
            _scaleX = width / DESIGN_WIDTH;
            _scaleY = height / DESIGN_HEIGHT;
            _scale = Math.Min(_scaleX, _scaleY);
            _dialX = width / 2.0;
            _dialY = DIAL_CENTRE_Y * _scaleY;
            _barsBottom = ScaleY(BARS_BOTTOM);
            _gradientBottom = ScaleY(GRADIENT_BOTTOM);
            _background = new byte[I420Size];

            DrawBackground(_background);
        }

        /// <summary>The frame width.</summary>
        public int Width => _width;

        /// <summary>The frame height.</summary>
        public int Height => _height;

        /// <summary>The frame rate the dial was drawn for.</summary>
        public int FramesPerSecond => _fps;

        /// <summary>The size of one I420 frame.</summary>
        public int I420Size => _width * _height * 3 / 2;

        /// <summary>
        /// Checks a frame width or height can be drawn: I420 needs it even.
        /// </summary>
        public static void CheckDimension(int value, string paramName)
        {
            if (value < MINIMUM_DIMENSION || value % 2 != 0)
            {
                throw new ArgumentOutOfRangeException(paramName, value,
                    $"The test card's width and height must be even and at least {MINIMUM_DIMENSION}.");
            }
        }

        /// <summary>
        /// Draws the test card for a frame into <paramref name="i420"/>, which must be at least
        /// <see cref="I420Size"/> bytes.
        /// </summary>
        /// <param name="i420">The frame to draw into.</param>
        /// <param name="frameIndex">The frame number, from 0: it sets the dial, the marker and the counter.</param>
        /// <param name="now">The time to show on the clock.</param>
        /// <param name="label">Shown at the bottom left, or null for none.</param>
        public void Draw(byte[] i420, long frameIndex, DateTime now, string label)
        {
            if (i420 == null)
            {
                throw new ArgumentNullException(nameof(i420));
            }
            else if (i420.Length < _background.Length)
            {
                throw new ArgumentException($"The frame buffer must be at least {_background.Length} bytes.", nameof(i420));
            }

            frameIndex = Math.Max(0, frameIndex);
            Buffer.BlockCopy(_background, 0, i420, 0, _background.Length);

            // The marker sweeps across the grey ramp and gradient.
            int period = _fps * MARKER_SWEEP_SECONDS;
            double markerX = (frameIndex % period) * (double)_width / period;
            int markerWidth = Math.Max(2, ScaleX(MARKER_WIDTH));
            FillRect(i420, (int)Math.Round(markerX - markerWidth / 2.0), _barsBottom, markerWidth, _gradientBottom - _barsBottom, Marker);

            // The dial: this frame's tick lit, the hand on it, and its number opposite the hand.
            int tick = (int)(frameIndex % _fps);
            DrawTick(i420, tick, LIT_TICK_WIDTH, Hand);
            double angle = TickAngle(tick);
            double handLength = (DIAL_RADIUS - HAND_INSET) * _scale;
            DrawLine(i420, _dialX, _dialY, _dialX + Math.Cos(angle) * handLength, _dialY + Math.Sin(angle) * handLength,
                HAND_WIDTH * _scale, Hand);
            double numberRadius = TICK_NUMBER_RADIUS * _scale;
            DrawText(i420, tick.ToString("00", CultureInfo.InvariantCulture),
                _dialX - Math.Cos(angle) * numberRadius, _dialY - Math.Sin(angle) * numberRadius,
                GlyphScale(TICK_NUMBER_FONT), White, Align.Centre);

            // The footer: the clock, the label and the frame counter.
            DrawText(i420, now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), _width / 2.0, CLOCK_Y * _scaleY,
                GlyphScale(CLOCK_FONT), White, Align.Centre);

            int footerScale = GlyphScale(FOOTER_FONT);
            double footerY = FOOTER_TEXT_Y * _scaleY;
            if (!string.IsNullOrEmpty(label))
            {
                DrawText(i420, label, FOOTER_MARGIN * _scaleX, footerY, footerScale, FooterText, Align.Left);
            }

            string counter = (frameIndex % COUNTER_MODULUS).ToString(CultureInfo.InvariantCulture).PadLeft(COUNTER_DIGITS, '0');
            DrawText(i420, "FRAME " + counter, _width - FOOTER_MARGIN * _scaleX, footerY, footerScale, FooterText, Align.Right);
        }

        /// <summary>
        /// The parts that don't move: the bars, the ramp and gradient, the footer band with the frame
        /// size and rate, and the dial's face.
        /// </summary>
        private void DrawBackground(byte[] i420)
        {
            for (int i = 0; i < Bars.Length; i++)
            {
                int x0 = i * _width / Bars.Length;
                int x1 = (i + 1) * _width / Bars.Length;
                FillRect(i420, x0, 0, x1 - x0, _barsBottom, Bars[i]);
            }

            int rampBottom = ScaleY(RAMP_BOTTOM);
            for (int i = 0; i < RAMP_STEPS; i++)
            {
                int x0 = i * _width / RAMP_STEPS;
                int x1 = (i + 1) * _width / RAMP_STEPS;
                int grey = (int)Math.Round(i * 255.0 / (RAMP_STEPS - 1));
                FillRect(i420, x0, _barsBottom, x1 - x0, rampBottom - _barsBottom, FromRgb(grey, grey, grey));
            }

            // The gradient: neutral chroma, then the luma column by column from black to white.
            FillRect(i420, 0, rampBottom, _width, _gradientBottom - rampBottom, Black);
            for (int x = 0; x < _width; x++)
            {
                int grey = x * 255 / (_width - 1);
                byte luma = FromRgb(grey, grey, grey).Y;
                for (int y = rampBottom; y < _gradientBottom; y++)
                {
                    i420[y * _width + x] = luma;
                }
            }

            FillRect(i420, 0, _gradientBottom, _width, _height - _gradientBottom, Footer);
            DrawText(i420, $"{_width}X{_height} {_fps} FPS", _width / 2.0, FOOTER_TEXT_Y * _scaleY,
                GlyphScale(FOOTER_FONT), FooterText, Align.Centre);

            BlendDisc(i420, _dialX, _dialY, DIAL_BACKGROUND_RADIUS * _scale, Footer, DIAL_BACKGROUND_ALPHA);
            for (int tick = 0; tick < _fps; tick++)
            {
                DrawTick(i420, tick, TICK_WIDTH, Tick);
            }
        }

        /// <summary>The angle of a dial tick, clockwise from the top.</summary>
        private double TickAngle(int tick) => tick * 2 * Math.PI / _fps - Math.PI / 2;

        private void DrawTick(byte[] i420, int tick, double width, Yuv colour)
        {
            double angle = TickAngle(tick);
            double inner = (DIAL_RADIUS - TICK_LENGTH) * _scale;
            double outer = DIAL_RADIUS * _scale;
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            DrawLine(i420, _dialX + cos * inner, _dialY + sin * inner, _dialX + cos * outer, _dialY + sin * outer,
                width * _scale, colour);
        }

        private int ScaleX(double designX) => (int)Math.Round(designX * _scaleX);

        private int ScaleY(double designY) => (int)Math.Round(designY * _scaleY);

        /// <summary>How many frame pixels each glyph pixel takes for text the canvas draws at <paramref name="fontPixels"/>.</summary>
        private int GlyphScale(double fontPixels) =>
            Math.Max(1, (int)Math.Round(fontPixels * _scale / FONT_PIXELS_PER_GLYPH_PIXEL, MidpointRounding.AwayFromZero));

        /// <summary>
        /// Draws a line of text, centred vertically on <paramref name="y"/> and aligned horizontally on
        /// <paramref name="x"/>.
        /// </summary>
        private void DrawText(byte[] i420, string text, double x, double y, int scale, Yuv colour, Align align)
        {
            int advance = (GLYPH_WIDTH + 1) * scale;
            int textWidth = text.Length * advance - scale;
            double left = align == Align.Left ? x : align == Align.Centre ? x - textWidth / 2.0 : x - textWidth;
            int left0 = (int)Math.Round(left);
            int top = (int)Math.Round(y - GLYPH_HEIGHT * scale / 2.0);

            for (int i = 0; i < text.Length; i++)
            {
                int glyph = GLYPH_CHARACTERS.IndexOf(char.ToUpperInvariant(text[i]));
                if (glyph < 0)
                {
                    continue;
                }

                for (int row = 0; row < GLYPH_HEIGHT; row++)
                {
                    byte bits = Glyphs[glyph * GLYPH_HEIGHT + row];
                    for (int col = 0; col < GLYPH_WIDTH; col++)
                    {
                        if ((bits & (0x10 >> col)) != 0)
                        {
                            FillRect(i420, left0 + i * advance + col * scale, top + row * scale, scale, scale, colour);
                        }
                    }
                }
            }
        }

        /// <summary>A line with round ends, drawn as a disc stamped at every pixel along it.</summary>
        private void DrawLine(byte[] i420, double x0, double y0, double x1, double y1, double width, Yuv colour)
        {
            double radius = Math.Max(0.75, width / 2);
            double dx = x1 - x0, dy = y1 - y0;
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy)));
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                FillDisc(i420, x0 + dx * t, y0 + dy * t, radius, colour);
            }
        }

        private void FillDisc(byte[] i420, double cx, double cy, double radius, Yuv colour)
        {
            int y0 = (int)Math.Floor(cy - radius);
            int y1 = (int)Math.Ceiling(cy + radius);
            for (int y = y0; y < y1; y++)
            {
                double dy = y + 0.5 - cy;
                if (Math.Abs(dy) > radius)
                {
                    continue;
                }

                double half = Math.Sqrt(radius * radius - dy * dy);
                int xa = (int)Math.Round(cx - half);
                int xb = Math.Max(xa + 1, (int)Math.Round(cx + half));
                FillRect(i420, xa, y, xb - xa, 1, colour);
            }
        }

        /// <summary>
        /// Lays a disc of <paramref name="colour"/> over what's drawn, at <paramref name="alpha"/> opacity,
        /// as the canvas does for the dial's face over the colour bars.
        /// </summary>
        private void BlendDisc(byte[] i420, double cx, double cy, double radius, Yuv colour, double alpha)
        {
            int y0 = Math.Max(0, (int)Math.Floor(cy - radius));
            int y1 = Math.Min(_height, (int)Math.Ceiling(cy + radius));
            for (int y = y0; y < y1; y++)
            {
                double dy = y + 0.5 - cy;
                if (Math.Abs(dy) > radius)
                {
                    continue;
                }

                double half = Math.Sqrt(radius * radius - dy * dy);
                int xa = Math.Max(0, (int)Math.Round(cx - half));
                int xb = Math.Min(_width, (int)Math.Round(cx + half));
                for (int x = xa; x < xb; x++)
                {
                    int i = y * _width + x;
                    i420[i] = Mix(i420[i], colour.Y, alpha);
                }
            }

            // Each chroma sample covers a 2x2 block of luma: blend those whose centre is in the disc.
            int chromaWidth = _width / 2, chromaHeight = _height / 2;
            int uBase = _width * _height;
            int vBase = uBase + chromaWidth * chromaHeight;
            for (int row = 0; row < chromaHeight; row++)
            {
                double dy = row * 2 + 1 - cy;
                if (Math.Abs(dy) > radius)
                {
                    continue;
                }

                double half = Math.Sqrt(radius * radius - dy * dy);
                for (int col = 0; col < chromaWidth; col++)
                {
                    if (Math.Abs(col * 2 + 1 - cx) <= half)
                    {
                        int i = row * chromaWidth + col;
                        i420[uBase + i] = Mix(i420[uBase + i], colour.U, alpha);
                        i420[vBase + i] = Mix(i420[vBase + i], colour.V, alpha);
                    }
                }
            }
        }

        private static byte Mix(byte under, byte over, double alpha) =>
            (byte)Math.Round(over * alpha + under * (1 - alpha));

        /// <summary>
        /// Fills a rectangle in an I420 frame, clipped to the frame. The chroma for every 2x2 block the
        /// rectangle touches is set too, so small shapes keep their colour.
        /// </summary>
        private void FillRect(byte[] i420, int x, int y, int w, int h, Yuv colour)
        {
            int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
            int x1 = Math.Min(_width, x + w), y1 = Math.Min(_height, y + h);
            if (x0 >= x1 || y0 >= y1)
            {
                return;
            }

            for (int row = y0; row < y1; row++)
            {
                i420.AsSpan(row * _width + x0, x1 - x0).Fill(colour.Y);
            }

            int chromaWidth = _width / 2;
            int uBase = _width * _height;
            int vBase = uBase + chromaWidth * (_height / 2);
            int cx0 = x0 / 2, cx1 = Math.Min(chromaWidth, (x1 + 1) / 2);
            int cy0 = y0 / 2, cy1 = Math.Min(_height / 2, (y1 + 1) / 2);
            for (int row = cy0; row < cy1; row++)
            {
                i420.AsSpan(uBase + row * chromaWidth + cx0, cx1 - cx0).Fill(colour.U);
                i420.AsSpan(vBase + row * chromaWidth + cx0, cx1 - cx0).Fill(colour.V);
            }
        }

        /// <summary>BT.601 limited range Y, U, V for an RGB colour.</summary>
        private static Yuv FromRgb(int r, int g, int b) => new Yuv(
            ToByte(16 + (65.738 * r + 129.057 * g + 25.064 * b) / 256),
            ToByte(128 + (-37.945 * r - 74.494 * g + 112.439 * b) / 256),
            ToByte(128 + (112.439 * r - 94.154 * g - 18.285 * b) / 256));

        private static byte ToByte(double value) => (byte)Math.Max(0, Math.Min(255, Math.Round(value)));
    }
}
