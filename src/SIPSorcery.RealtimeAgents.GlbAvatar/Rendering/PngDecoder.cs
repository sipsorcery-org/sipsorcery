//-----------------------------------------------------------------------------
// Filename: PngDecoder.cs
//
// Description: A small PNG decoder for the avatar's textures: every colour type
// and bit depth, palettes and transparency, and Adam7 interlacing, decoded to
// 8-bit RGBA. Safe managed code over .NET's own zlib, so loading a model needs
// no image library.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace SIPSorcery.RealtimeAgents.GlbAvatar.Rendering;

/// <summary>Decodes a PNG (ISO/IEC 15948) into an RGBA <see cref="Texture"/>.</summary>
internal static class PngDecoder
{
    // A texture larger than this is refused rather than allocated: 8192 x 8192 is
    // already 256 MB of RGBA, far beyond any avatar's needs.
    private const long MAX_PIXELS = 8192L * 8192;

    private static ReadOnlySpan<byte> Signature => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    // Adam7's seven passes: start x, start y, step x, step y.
    private static readonly (int X, int Y, int DX, int DY)[] Adam7 =
    {
        (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2),
    };

    private enum ColourType : byte { Grey = 0, Rgb = 2, Palette = 3, GreyAlpha = 4, Rgba = 6 }

    /// <summary>True if the data starts with the PNG signature.</summary>
    public static bool IsPng(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..8].SequenceEqual(Signature);

    /// <exception cref="InvalidDataException">The data isn't a PNG this decoder can read.</exception>
    public static Texture Decode(ReadOnlySpan<byte> data)
    {
        if (!IsPng(data))
        {
            throw new InvalidDataException("Not a PNG.");
        }

        int width = 0, height = 0, bitDepth = 0;
        var colourType = ColourType.Grey;
        bool interlaced = false;
        byte[]? palette = null;
        byte[]? transparency = null;
        using var compressed = new MemoryStream();

        int offset = 8;
        bool sawHeader = false, sawEnd = false;
        while (!sawEnd)
        {
            if (offset + 8 > data.Length)
            {
                throw new InvalidDataException("The PNG ends early.");
            }
            int length = BinaryPrimitives.ReadInt32BigEndian(data.Slice(offset));
            var type = data.Slice(offset + 4, 4);
            if (length < 0 || offset + 12L + length > data.Length)
            {
                throw new InvalidDataException("A PNG chunk runs past the end of the data.");
            }
            var chunk = data.Slice(offset + 8, length);
            offset += 12 + length;                 // Length, type, data, CRC.

            if (type.SequenceEqual("IHDR"u8))
            {
                if (length < 13)
                {
                    throw new InvalidDataException("The PNG header is short.");
                }
                width = BinaryPrimitives.ReadInt32BigEndian(chunk);
                height = BinaryPrimitives.ReadInt32BigEndian(chunk.Slice(4));
                bitDepth = chunk[8];
                colourType = (ColourType)chunk[9];
                interlaced = chunk[12] == 1;
                if (chunk[10] != 0 || chunk[11] != 0 || chunk[12] > 1)
                {
                    throw new InvalidDataException("The PNG uses an unknown compression, filter or interlace method.");
                }
                sawHeader = true;
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                palette = chunk.ToArray();
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                transparency = chunk.ToArray();
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                compressed.Write(chunk);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                sawEnd = true;
            }
            // Other chunks (gamma, colour profiles, text) don't change the pixels a texture needs.
        }

        if (!sawHeader)
        {
            throw new InvalidDataException("The PNG has no header.");
        }
        if (width <= 0 || height <= 0 || (long)width * height > MAX_PIXELS)
        {
            throw new InvalidDataException($"The PNG's size, {width}x{height}, is out of range.");
        }

        int channels = colourType switch
        {
            ColourType.Grey => 1,
            ColourType.Rgb => 3,
            ColourType.Palette => 1,
            ColourType.GreyAlpha => 2,
            ColourType.Rgba => 4,
            _ => throw new InvalidDataException($"The PNG colour type {(int)colourType} is unknown."),
        };
        bool depthValid = colourType switch
        {
            ColourType.Grey => bitDepth is 1 or 2 or 4 or 8 or 16,
            ColourType.Palette => bitDepth is 1 or 2 or 4 or 8,
            _ => bitDepth is 8 or 16,
        };
        if (!depthValid)
        {
            throw new InvalidDataException($"The PNG bit depth {bitDepth} isn't valid for colour type {(int)colourType}.");
        }
        if (colourType == ColourType.Palette && palette == null)
        {
            throw new InvalidDataException("The PNG has a palette colour type but no palette.");
        }

        int bitsPerPixel = channels * bitDepth;
        var passes = interlaced ? Adam7 : new[] { (X: 0, Y: 0, DX: 1, DY: 1) };

        long expected = 0;
        foreach (var pass in passes)
        {
            var (pw, ph) = PassSize(width, height, pass);
            if (pw > 0 && ph > 0)
            {
                expected += (long)ph * (1 + RowBytes(pw, bitsPerPixel));
            }
        }

        var filtered = new byte[expected];
        compressed.Position = 0;
        try
        {
            using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
            zlib.ReadExactly(filtered);
        }
        catch (Exception excp) when (excp is EndOfStreamException or InvalidDataException)
        {
            throw new InvalidDataException("The PNG's image data is short or corrupt.", excp);
        }

        var rgba = new byte[width * height * 4];
        var pixels = new Pixels(colourType, bitDepth, palette, transparency);
        int position = 0;
        foreach (var pass in passes)
        {
            var (pw, ph) = PassSize(width, height, pass);
            if (pw == 0 || ph == 0)
            {
                continue;
            }

            int rowBytes = RowBytes(pw, bitsPerPixel);
            int bytesPerPixel = Math.Max(1, bitsPerPixel / 8);
            var previous = new byte[rowBytes];
            var row = new byte[rowBytes];
            var converted = interlaced ? new byte[pw * 4] : null;
            for (int y = 0; y < ph; y++)
            {
                byte filter = filtered[position];
                filtered.AsSpan(position + 1, rowBytes).CopyTo(row);
                position += 1 + rowBytes;
                Unfilter(filter, row, previous, bytesPerPixel);

                int outY = pass.Y + y * pass.DY;
                if (converted == null)
                {
                    pixels.WriteRow(row, pw, rgba.AsSpan(outY * width * 4, width * 4));
                }
                else
                {
                    // An interlaced pass's pixels are spread across the row, DX apart.
                    pixels.WriteRow(row, pw, converted);
                    for (int x = 0; x < pw; x++)
                    {
                        converted.AsSpan(x * 4, 4).CopyTo(rgba.AsSpan((outY * width + pass.X + x * pass.DX) * 4));
                    }
                }

                (previous, row) = (row, previous);
            }
        }

        return new Texture(width, height, rgba);
    }

    private static (int Width, int Height) PassSize(int width, int height, (int X, int Y, int DX, int DY) pass) =>
        (width > pass.X ? (width - pass.X + pass.DX - 1) / pass.DX : 0,
         height > pass.Y ? (height - pass.Y + pass.DY - 1) / pass.DY : 0);

    private static int RowBytes(int width, int bitsPerPixel) => (int)(((long)width * bitsPerPixel + 7) / 8);

    // Undoes a scanline's filter in place, against the unfiltered row above.
    private static void Unfilter(byte filter, Span<byte> row, ReadOnlySpan<byte> previous, int bpp)
    {
        switch (filter)
        {
            case 0:
                break;

            case 1:                                // Sub.
                for (int i = bpp; i < row.Length; i++)
                {
                    row[i] += row[i - bpp];
                }
                break;

            case 2:                                // Up.
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] += previous[i];
                }
                break;

            case 3:                                // Average.
                for (int i = 0; i < row.Length; i++)
                {
                    int left = i >= bpp ? row[i - bpp] : 0;
                    row[i] += (byte)((left + previous[i]) >> 1);
                }
                break;

            case 4:                                // Paeth.
                for (int i = 0; i < row.Length; i++)
                {
                    int a = i >= bpp ? row[i - bpp] : 0;
                    int b = previous[i];
                    int c = i >= bpp ? previous[i - bpp] : 0;
                    row[i] += Paeth(a, b, c);
                }
                break;

            default:
                throw new InvalidDataException($"The PNG uses an unknown filter, {filter}.");
        }
    }

    private static byte Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
    }

    // Turns one pixel of an unfiltered row into RGBA.
    private sealed class Pixels(ColourType colourType, int bitDepth, byte[]? palette, byte[]? transparency)
    {
        private readonly int _max = (1 << bitDepth) - 1;

        // Converts a row of pixels. The 8-bit formats textures use go a row at a time;
        // the rest a pixel at a time.
        public void WriteRow(ReadOnlySpan<byte> row, int pixels, Span<byte> rgba)
        {
            if (bitDepth == 8 && transparency == null)
            {
                switch (colourType)
                {
                    case ColourType.Rgba:
                        row.Slice(0, pixels * 4).CopyTo(rgba);
                        return;

                    case ColourType.Rgb:
                        for (int x = 0, i = 0, o = 0; x < pixels; x++, i += 3, o += 4)
                        {
                            rgba[o] = row[i];
                            rgba[o + 1] = row[i + 1];
                            rgba[o + 2] = row[i + 2];
                            rgba[o + 3] = 255;
                        }
                        return;

                    case ColourType.GreyAlpha:
                        for (int x = 0, i = 0, o = 0; x < pixels; x++, i += 2, o += 4)
                        {
                            rgba[o] = rgba[o + 1] = rgba[o + 2] = row[i];
                            rgba[o + 3] = row[i + 1];
                        }
                        return;

                    case ColourType.Grey:
                        for (int x = 0, o = 0; x < pixels; x++, o += 4)
                        {
                            rgba[o] = rgba[o + 1] = rgba[o + 2] = row[x];
                            rgba[o + 3] = 255;
                        }
                        return;
                }
            }

            for (int x = 0; x < pixels; x++)
            {
                Write(row, x, rgba.Slice(x * 4, 4));
            }
        }

        private void Write(ReadOnlySpan<byte> row, int x, Span<byte> rgba)
        {
            switch (colourType)
            {
                case ColourType.Grey:
                {
                    int grey = Sample(row, x, 0, 1);
                    byte level = Scale(grey);
                    rgba[0] = rgba[1] = rgba[2] = level;
                    rgba[3] = transparency is { Length: >= 2 } && grey == BinaryPrimitives.ReadUInt16BigEndian(transparency) ? (byte)0 : (byte)255;
                    break;
                }
                case ColourType.Rgb:
                {
                    int r = Sample(row, x, 0, 3), g = Sample(row, x, 1, 3), b = Sample(row, x, 2, 3);
                    (rgba[0], rgba[1], rgba[2]) = (Scale(r), Scale(g), Scale(b));
                    rgba[3] = transparency is { Length: >= 6 } &&
                        r == BinaryPrimitives.ReadUInt16BigEndian(transparency) &&
                        g == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(2)) &&
                        b == BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(4)) ? (byte)0 : (byte)255;
                    break;
                }
                case ColourType.Palette:
                {
                    int index = Sample(row, x, 0, 1);
                    if (index * 3 + 2 < palette!.Length)
                    {
                        (rgba[0], rgba[1], rgba[2]) = (palette[index * 3], palette[index * 3 + 1], palette[index * 3 + 2]);
                    }
                    else
                    {
                        rgba[0] = rgba[1] = rgba[2] = 0;   // Out of the palette: black, rather than refuse the texture.
                    }
                    rgba[3] = transparency != null && index < transparency.Length ? transparency[index] : (byte)255;
                    break;
                }
                case ColourType.GreyAlpha:
                    rgba[0] = rgba[1] = rgba[2] = Scale(Sample(row, x, 0, 2));
                    rgba[3] = Scale(Sample(row, x, 1, 2));
                    break;

                case ColourType.Rgba:
                    rgba[0] = Scale(Sample(row, x, 0, 4));
                    rgba[1] = Scale(Sample(row, x, 1, 4));
                    rgba[2] = Scale(Sample(row, x, 2, 4));
                    rgba[3] = Scale(Sample(row, x, 3, 4));
                    break;
            }
        }

        // A channel's raw value, at the image's bit depth.
        private int Sample(ReadOnlySpan<byte> row, int x, int channel, int channels)
        {
            switch (bitDepth)
            {
                case 8:
                    return row[x * channels + channel];
                case 16:
                    return BinaryPrimitives.ReadUInt16BigEndian(row.Slice((x * channels + channel) * 2));
                default:                           // 1, 2 or 4 bits: one channel, packed high bits first.
                    int bit = x * bitDepth;
                    return (row[bit >> 3] >> (8 - bitDepth - (bit & 7))) & _max;
            }
        }

        private byte Scale(int value) => bitDepth switch
        {
            8 => (byte)value,
            16 => (byte)(value >> 8),
            _ => (byte)(value * 255 / _max),
        };
    }
}
