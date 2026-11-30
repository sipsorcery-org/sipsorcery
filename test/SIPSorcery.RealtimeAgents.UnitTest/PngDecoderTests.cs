//-----------------------------------------------------------------------------
// Filename: PngDecoderTests.cs
//
// Description: Tests for the GLB avatar's PNG texture decoder, against images
// written, and decoded, by ImageSharp.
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
using System.Linq;
using System.Text;
using SIPSorcery.RealtimeAgents.GlbAvatar.Rendering;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public class PngDecoderTests
{
    // Each PNG was written by ImageSharp 3.1 and the expected RGBA is ImageSharp's own
    // decode of it, so the decoder is checked against an implementation it shares
    // nothing with. Between them they cover every colour type, bit depths of 2 to 16,
    // palettes with transparency, the four filters and Adam7 interlacing.
    [Theory]
    [InlineData("RgbaInterlaced", 5, 3, "iVBORw0KGgoAAAANSUhEUgAAAAUAAAADCAYAAAEsMfVuAAAAT0lEQVR4nGNMur+Sl/Fc6F02xuu3it4xPVwpL3BF1fL+Jr1VYcyxa7m+OB+784Zx5tftE2W+PHRg2j9BpyqJ/TNb1fajPjKaYgJX1LreAQAkAx8a5KQgawAAAABJRU5ErkJggg==", "Yt+pDV2tCvTX2nLucRzhZs5V3Qa/kCx6YgfzBnq3xUwcKRYQ1CaK7uGpHxCZ9beR1CU537XpmNGyLqpW")]
    [InlineData("PaletteWithTransparency", 7, 5, "iVBORw0KGgoAAAANSUhEUgAAAAcAAAAFBAMAAAB7tOvrAAAAMFBMVEUAAMg8AMgo0sgUlsiTKMiT3MiMlsjcHsi7eMgNUMjc0sjcHsjc0shQ8MhkHshQeMikVEvrAAAAEHRSTlMA//8A//8AAP//AP//AAD/nM6+6QAAACJJREFUeJxjYJTzLmCY+cR9A8Pk/xkNDEbfzixgULoadQAAdD0Kbta8SKAAAAAASUVORK5CYII=", "AADIADwAyP88AMj/ZB7IAJMoyP/cHsj/3B7IAA1QyP8NUMj/ZB7IAJMoyP+TKMj/3B7IANweyP8NUMj/FJbIAFB4yP9QeMj/jJbIALt4yP+7eMj/FJbIACjSyP9QeMj/jJbIANzSyP/c0sj/3NLIACjSyP8o0sj/UPDIAJPcyP+T3Mj/3NLIANzSyP8=")]
    [InlineData("Rgb16Interlaced", 6, 4, "iVBORw0KGgoAAAANSUhEUgAAAAYAAAAEEAIAAAEF8TXBAAAAo0lEQVR4nAGYAGf/BNzcLy///wTFxcTEgoIEcHCKigMDBHFxICBvb7y8oqJ9feHhIiLc3AT7+3JyIyOXlx8f8fHOzgUFOTkETk5tbbS0iIjy8peXxcVtbb+/BD09BwdWVpWVHBxLS11dbGz+/oeHMjLT0zc3amokJMzMHR1QUAShoQICtraAgKiojIxVVe7u5+fb2+Tkx8fHx+Dg5eUfH8TEj4+ww0xlgNOQ9AAAAABJRU5ErkJggg==", "3C////tyI/9wigP/kpEU/8XEgv9glk3/PQdW/9Ijof8vj5//tsFy/+0rlv+5SOb/cSBv/0nf1/8twuz/0dFu/w7kyP9XPi3/3gkM/17L4v+Eucn/kaVm/30Le/+c73X/")]
    [InlineData("Grey2Bit", 9, 3, "iVBORw0KGgoAAAANSUhEUgAAAAkAAAADAgAAAAAu0WILAAAAFElEQVR4nGN8dmAWY6rFY8ZQxlUAIR0ExGZUvOEAAAAASUVORK5CYII=", "/////6qqqv9VVVX/qqqq/6qqqv+qqqr/VVVV/6qqqv9VVVX/VVVV/6qqqv9VVVX/VVVV/6qqqv9VVVX//////1VVVf+qqqr/VVVV/1VVVf9VVVX/VVVV/1VVVf9VVVX/VVVV/6qqqv8AAAD/")]
    [InlineData("GreyAlphaPaeth", 4, 4, "iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAQAAAAD+Fb1AAAALUlEQVR4nGPhnzJtbsU+z2IWiUKLVVGtnj0sWrLzrz3gP3iLxcWmd0qCFfceAAAfDkBp5Dr0AAAAAElFTkSuQmCC", "Dw8PlKWlpTEdHR3vZmZmYicnJwXd3d2vd3d3dMDAwO5RUVEifHx8hVdXV4OBgYHIlZWVXiIiIhmCgoJTjY2NPw==")]
    [InlineData("RgbAverage", 8, 2, "iVBORw0KGgoAAAANSUhEUgAAAAgAAAACCAIAAADq9gq6AAAAPElEQVR4nGNOFFlwXY1z6ro4rivqV63ENXctLXZ2kYq+x8wkvFAubiJDy5mQT4yTbLw47Y+5CYXK+QYAANEuEavdeo2EAAAAAElFTkSuQmCC", "YRSg/wcwWf+Yxor/Vjds/wBVTf8p5Mv/h7Wp/121Mv8yHfH/OoQ2/2kpLP+zIk3/63eX/5Psd//T4uX/thjb/w==")]
    public void DecodesAsImageSharpDoes(string name, int width, int height, string png, string rgba)
    {
        var texture = PngDecoder.Decode(Convert.FromBase64String(png));

        Assert.True((width, height) == (texture.Width, texture.Height), $"{name}: {texture.Width}x{texture.Height}.");
        Assert.Equal(Convert.FromBase64String(rgba), texture.Rgba);
    }

    [Fact]
    public void RecognisesOnlyPngs()
    {
        Assert.True(PngDecoder.IsPng(Convert.FromBase64String("iVBORw0KGgo=")));
        Assert.False(PngDecoder.IsPng(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46 }));   // A JPEG.
        Assert.False(PngDecoder.IsPng(Array.Empty<byte>()));
    }

    [Fact]
    public void TruncatedImageThrows()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAACCAIAAADq9gq6AAAAPElEQVR4nGNOFFlwXY1z6ro4rivqV63ENXctLXZ2kYq+x8wkvFAubiJDy5mQT4yTbLw47Y+5CYXK+QYAANEuEavdeo2EAAAAAElFTkSuQmCC");

        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(png.AsSpan(0, png.Length / 2)));
    }

    [Fact]
    public void HugeImageIsRefusedNotAllocated()
    {
        Assert.Throws<InvalidDataException>(() => PngDecoder.Decode(Png(100_000, 100_000)));
    }

    // A PNG with a header and an end but no image data.
    private static byte[] Png(int width, int height)
    {
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;                             // Bit depth.
        header[9] = 6;                             // RGBA.

        return Convert.FromBase64String("iVBORw0KGgo=")
            .Concat(Chunk("IHDR", header))
            .Concat(Chunk("IEND", Array.Empty<byte>()))
            .ToArray();
    }

    // The CRC is left zero: the decoder doesn't check it.
    private static byte[] Chunk(string type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        return chunk;
    }
}
