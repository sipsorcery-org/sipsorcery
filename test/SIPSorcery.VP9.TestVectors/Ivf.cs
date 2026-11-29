//-----------------------------------------------------------------------------
// Filename: Ivf.cs
//
// Description: Minimal IVF container reader and writer for the VP9 test
// streams (32-byte file header, then a 12-byte header per frame).
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace SIPSorcery.VP9.TestVectors;

internal static class Ivf
{
    /// <summary>Reads an IVF file: its width, height and frame payloads.</summary>
    public static (int Width, int Height, List<byte[]> Frames) Read(string path)
    {
        byte[] b = File.ReadAllBytes(path);
        if (b.Length < 32 || b[0] != 'D' || b[1] != 'K' || b[2] != 'I' || b[3] != 'F')
        {
            throw new InvalidDataException("not an IVF file: " + path);
        }
        int headerSize = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(6));
        int w = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(12));
        int h = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(14));
        var frames = new List<byte[]>();
        int pos = headerSize;
        while (pos + 12 <= b.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos));
            pos += 12;
            if (pos + size > b.Length)
            {
                break;
            }
            frames.Add(b.AsSpan(pos, size).ToArray());
            pos += size;
        }
        return (w, h, frames);
    }

    /// <summary>Writes frames as an IVF file (fourcc VP90, timebase 1/30).</summary>
    public static void Write(string path, int width, int height, IReadOnlyList<byte[]> frames)
    {
        using var f = File.Create(path);
        Span<byte> hdr = stackalloc byte[32];
        hdr.Clear();
        "DKIF"u8.CopyTo(hdr);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(6), 32);
        "VP90"u8.CopyTo(hdr.Slice(8));
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(12), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(14), (ushort)height);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(16), 30);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(20), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(24), (uint)frames.Count);
        f.Write(hdr);
        Span<byte> fh = stackalloc byte[12];
        for (int i = 0; i < frames.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(fh, (uint)frames[i].Length);
            BinaryPrimitives.WriteInt64LittleEndian(fh.Slice(4), i);
            f.Write(fh);
            f.Write(frames[i]);
        }
    }
}
