//-----------------------------------------------------------------------------
// Filename: EncoderReferenceTests.cs
//
// Description: The encoder must write the packets libaom's own encoder writes
// for the same pictures. The reference hashes in encoder-reference.tsv come
// from a C only build of libaom d03d2c63a1 with the port's one fix applied.
//
// To renew them: set AV1_WRITE_CLIPS to a folder and run WriteClips, encode
// each clip with av1rt's tools/oracle/av1rt_oracle and the options of Cases,
// and hash the packets of its IVF files.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Av1rt;
using Xunit;

namespace SIPSorcery.AV1.UnitTest.Encoder;

[Trait("Category", "unit")]
public class EncoderReferenceTests
{
    // name, content, width, height, frames, options
    public static readonly TheoryData<string, string, int, int, int, string> Cases = new()
    {
        { "pan", "pan", 640, 360, 20, "--threads 1 --bitrate 800" },
        { "pan-tiles", "pan", 1280, 720, 10, "--threads 4 --bitrate 2000" },
        { "pan-odd", "pan", 321, 243, 12, "--threads 1 --bitrate 300" },
        { "pan-speed", "pan", 640, 360, 12, "--threads 2 --bitrate 500 --speed 11 --sb 64" },
        { "pan-keys", "pan", 352, 288, 12, "--threads 1 --bitrate 400 --kf-interval 4" },
        { "pan-low", "pan", 640, 360, 20, "--threads 1 --bitrate 60 --drop 30" },
        { "cells", "cells", 640, 480, 30, "--threads 1 --bitrate 1000 --fps 30" },
        { "colour", "pan", 352, 288, 5, "--threads 1 --primaries 1 --transfer 1 --matrix 1 --range 1" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void WritesThePacketsLibaomDoes(string name, string content, int width, int height, int frames, string options)
    {
        string[] want = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Encoder", "encoder-reference.tsv"))
            .Select(l => l.Split('\t')).Where(p => p[0] == name).Select(p => p[2]).ToArray();
        Assert.NotEmpty(want);

        var o = Options(options);
        o.Width = width;
        o.Height = height;
        using var encoder = new Av1Encoder(o);
        var output = new ArrayBufferWriter<byte>();
        var got = new List<string>();
        for (int t = 0; t < frames; t++)
        {
            output.ResetWrittenCount();
            if (!encoder.Encode(Frame(content, width, height, t), output).Dropped)
            {
                got.Add(Convert.ToHexStringLower(MD5.HashData(output.WrittenSpan)));
            }
        }
        Assert.Equal(want, got);
    }

    [Fact]
    public void WriteClips()
    {
        string? folder = Environment.GetEnvironmentVariable("AV1_WRITE_CLIPS");
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }
        foreach (object?[] c in Cases.Select(r => (object?[])r))
        {
            int width = (int)c[2]!, height = (int)c[3]!;
            using var f = File.Create(Path.Combine(folder, c[0] + ".y4m"));
            f.Write(Encoding.ASCII.GetBytes($"YUV4MPEG2 W{width} H{height} F60:1 Ip A1:1 C420jpeg\n"));
            for (int t = 0; t < (int)c[4]!; t++)
            {
                f.Write("FRAME\n"u8);
                f.Write(Frame((string)c[1]!, width, height, t));
            }
            File.WriteAllText(Path.Combine(folder, c[0] + ".opts"), (string)c[5]!);
        }
    }

    /// <summary>
    /// "pan": texture sliding one way and a box moving the other. "cells": a barcode of 16x16 cells
    /// that flips over a still picture, the case the port's fix to libaom is for.
    /// </summary>
    internal static byte[] Frame(string content, int w, int h, int t)
    {
        int cw = (w + 1) >> 1, ch = (h + 1) >> 1;
        var f = new byte[w * h + 2 * cw * ch];
        bool cells = content == "cells";
        int shift = cells ? 0 : 3 * t, bx = (5 * t + 40) % w, by = (3 * t + 30) % h;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int u = x + shift, n = (u * 7919 + y * 104729) * 31;
                int v = 60 + ((u * u / 97 + y * 3) & 63) + ((u >> 4 ^ y >> 4) & 1) * 40 + ((n >> 7) & 3);
                if (!cells && x - bx is >= 0 and < 72 && y - by is >= 0 and < 56)
                {
                    v = 220 - ((x - bx) ^ (y - by)) % 48;
                }
                if (cells && y is >= 304 and < 320 && x is >= 64 and < 576)
                {
                    v = (((t / 3 * 2654435761L) >> (x / 16 % 24)) & 1) != 0 ? 235 : 16;
                }
                f[y * w + x] = (byte)v;
            }
        }
        for (int y = 0; y < ch; y++)
        {
            for (int x = 0; x < cw; x++)
            {
                f[w * h + y * cw + x] = (byte)(128 + ((x + shift / 2) / 8 & 31) - 16);
                f[w * h + cw * ch + y * cw + x] = (byte)(128 + ((y + x) / 4 & 15) - 8);
            }
        }
        return f;
    }

    private static Av1EncoderOptions Options(string text)
    {
        var o = new Av1EncoderOptions();
        string[] a = text.Split(' ');
        for (int i = 0; i + 1 < a.Length; i += 2)
        {
            int n = int.Parse(a[i + 1], CultureInfo.InvariantCulture);
            switch (a[i])
            {
                case "--threads": o.Threads = n; break;
                case "--bitrate": o.TargetBitrateKbps = n; break;
                case "--speed": o.Speed = n; break;
                case "--sb": o.Superblock = n == 64 ? Av1SuperblockSize.Size64 : Av1SuperblockSize.Size128; break;
                case "--drop": o.FrameDropThreshold = n; break;
                case "--kf-interval": o.KeyFrameInterval = n; break;
                case "--fps": o.FrameRate = n; break;
                case "--primaries": o.ColorPrimaries = (Av1ColorPrimaries)n; break;
                case "--transfer": o.TransferCharacteristics = (Av1TransferCharacteristics)n; break;
                case "--matrix": o.MatrixCoefficients = (Av1MatrixCoefficients)n; break;
                case "--range": o.FullRange = n != 0; break;
                default: throw new ArgumentException(a[i]);
            }
        }
        return o;
    }
}
