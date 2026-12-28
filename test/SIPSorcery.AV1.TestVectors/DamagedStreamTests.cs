//-----------------------------------------------------------------------------
// Filename: DamagedStreamTests.cs
//
// Description: Decodes the test streams with frames damaged as a bad
// network would: cut short, with bits flipped, overwritten in part, marked lost
// or left out. The port has to report the same error, corrupted flag and frame
// as the C decoder does (reference/damage.tsv, av1ref.c's damage), and never
// read outside a frame: each is given at the end of a page the next page of
// which can't be read (Windows only; elsewhere, in a buffer of its size).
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Xunit;

namespace SIPSorcery.AV1.TestVectors;

public unsafe class DamagedStreamTests
{
    private const int Page = 4096;

    [DllImport("kernel32", SetLastError = true)]
    private static extern byte* VirtualAlloc(byte* address, nuint size, uint type, uint protect);

    [DllImport("kernel32", SetLastError = true)]
    private static extern int VirtualProtect(byte* address, nuint size, uint protect, out uint old);

    [DllImport("kernel32", SetLastError = true)]
    private static extern int VirtualFree(byte* address, nuint size, uint type);

    /// <summary>Memory for a frame, ending at a page that can't be read.</summary>
    private sealed class GuardedBuffer : IDisposable
    {
        private readonly byte* _base;
        private readonly int _size;

        public GuardedBuffer(int capacity)
        {
            _size = (capacity + Page - 1) / Page * Page;
            if (OperatingSystem.IsWindows())
            {
                _base = VirtualAlloc(null, (nuint)(_size + Page), 0x3000, 4);   // MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE
                Assert.True(_base != null);
                Assert.NotEqual(0, VirtualProtect(_base + _size, Page, 1, out _));   // PAGE_NOACCESS
            }
            else
            {
                _base = (byte*)NativeMemory.Alloc((nuint)_size);
            }
        }

        public byte* Put(ReadOnlySpan<byte> data)
        {
            byte* p = _base + _size - data.Length;
            data.CopyTo(new Span<byte>(p, data.Length));
            return p;
        }

        public void Dispose()
        {
            if (OperatingSystem.IsWindows())
            {
                VirtualFree(_base, 0, 0x8000);   // MEM_RELEASE
            }
            else
            {
                NativeMemory.Free(_base);
            }
        }
    }

    private static uint Xs(ref uint s)
    {
        s ^= s << 13;
        s ^= s >> 17;
        s ^= s << 5;
        return s;
    }

    /// <summary>av1ref.c's damage: false for a frame left out.</summary>
    private static bool Damage(ref uint seed, byte[] buf, ref int size)
    {
        uint kind = Xs(ref seed) % 16;
        if (size == 0)
        {
            return true;
        }
        switch (kind)
        {
            case 0:
                size = (int)(Xs(ref seed) % (uint)size);
                break;
            case 1:
            {
                uint n = 1 + Xs(ref seed) % 8;
                for (uint i = 0; i < n; i++)
                {
                    uint at = Xs(ref seed) % (uint)size;
                    buf[at] ^= (byte)(1u << (int)(Xs(ref seed) % 8));
                }
                break;
            }
            case 2:
            {
                uint at = Xs(ref seed) % (uint)size;
                uint n = 1 + Xs(ref seed) % 64;
                for (uint i = 0; i < n && at + i < size; i++)
                {
                    buf[at + i] = (byte)Xs(ref seed);
                }
                break;
            }
            case 3:
                size = 0;
                break;
            case 4:
                return false;
            case 5:
            {
                uint at = 3 + Xs(ref seed) % 40;
                if (at < size)
                {
                    buf[at] = (byte)Xs(ref seed);
                }
                break;
            }
        }
        return true;
    }

    [Theory]
    [MemberData(nameof(DecoderTests.Streams), MemberType = typeof(DecoderTests))]
    public void DamagedFramesMatchReference(string name) => Decode(name, 1);

    /// <summary>
    /// Streams with a frame whose damage goes unnoticed and has it read pixels not decoded yet. With
    /// threads what is there is chance: the C's pictures differ from run to run, so only errors compare.
    /// </summary>
    private static readonly HashSet<string> s_chance = new HashSet<string> { "allintra.ivf", "altref.ivf", "cut.ivf", "screen_intra.ivf" };

    /// <summary>Errors met by worker threads are reported, and recovered from, as by one thread.</summary>
    [Theory]
    [MemberData(nameof(DecoderTests.Streams), MemberType = typeof(DecoderTests))]
    public void DamagedFramesWithThreads(string name) => Decode(name, 4);

    private static void Decode(string name, int threads)
    {
        long liveBefore = aom_mem.aom_mem_live_allocations;
        var expected = DecoderTests.Reference("damage.tsv", name);
        var frames = Ivf.Read(Path.Combine(DecoderTests.VectorDir, name)).Frames;
        int row = 0;
        using var guarded = new GuardedBuffer(frames.Max(f => f.Length));
        foreach (uint seed0 in new[] { 7919u, 2 * 7919u, 3 * 7919u })
        {
            uint seed = seed0;
            aom_codec_ctx_t codec = DecoderTests.NewDecoder(threads);
            try
            {
                for (int i = 0; i < frames.Count; i++)
                {
                    byte[] buf = (byte[])frames[i].Clone();
                    int size = buf.Length;
                    if (!Damage(ref seed, buf, ref size))
                    {
                        continue;
                    }
                    byte* p = size == 0 ? null : guarded.Put(buf.AsSpan(0, size));
                    int corrupted = 0;
                    int err = aom_decoder.aom_codec_decode(&codec, p, (nuint)size, null);
                    aom_codec.aom_codec_control(&codec, aomdx.AOMD_GET_FRAME_CORRUPTED, (nint)(&corrupted));
                    void* iter = null;
                    aom_image_t* img = aom_decoder.aom_codec_get_frame(&codec, &iter);
                    string actual = $"{seed0}\t{i}\t{err}\t{corrupted}\t{(img != null ? DecoderTests.ImageMd5(img) : "-")}";
                    bool same = threads > 1 && s_chance.Contains(name)
                        ? expected[row].Substring(0, expected[row].LastIndexOf('\t')) == actual.Substring(0, actual.LastIndexOf('\t'))
                        : expected[row] == actual;
                    Assert.True(same, $"{name} row {row}: expected {expected[row]}, got {actual}");
                    row++;
                }
            }
            finally
            {
                aom_codec.aom_codec_destroy(&codec);
            }
        }
        Assert.Equal(expected.Count, row);
        Assert.Equal(liveBefore, aom_mem.aom_mem_live_allocations);
    }
}
