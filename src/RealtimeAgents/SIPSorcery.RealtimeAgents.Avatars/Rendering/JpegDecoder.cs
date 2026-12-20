//-----------------------------------------------------------------------------
// Filename: JpegDecoder.cs
//
// Description: A small baseline JPEG decoder for the avatar's textures: Huffman
// coded, 8-bit, greyscale or three-component (YCbCr or RGB), any chroma
// subsampling and restart intervals, decoded to 8-bit RGBA. Progressive,
// arithmetic-coded and 12-bit JPEGs are refused. Safe managed code, so loading
// a model needs no image library.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.IO;

namespace SIPSorcery.RealtimeAgents.Avatars.Rendering;

/// <summary>Decodes a baseline (sequential DCT, Huffman) JPEG (ITU-T T.81) into an RGBA <see cref="Texture"/>.</summary>
internal static class JpegDecoder
{
    // A texture larger than this is refused rather than allocated, as for a PNG.
    private const long MAX_PIXELS = 8192L * 8192;

    // Position in the 8x8 block, row by row, of each coefficient in zig-zag order.
    private static readonly byte[] ZigZag =
    {
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    };

    // The inverse DCT's basis: Cos[x * 8 + u] = c(u) cos((2x + 1) u pi / 16) / 2.
    private static readonly float[] Cos = BuildCos();

    private sealed class Component
    {
        public int Id;
        public int H, V;                        // Sampling factors.
        public int QuantTable;
        public int DcTable, AcTable;
        public int Predictor;                   // The last DC value, for the next block's difference.
        public int BlocksWide, BlocksHigh;      // The block grid of the whole frame, padded to whole MCUs.
        public byte[] Plane = Array.Empty<byte>();
        public int Stride => BlocksWide * 8;
    }

    private sealed class Huffman
    {
        private const int FAST_BITS = 9;

        // The next FAST_BITS bits give (code length << 8) | value, or 0 for a longer code.
        public readonly ushort[] Fast = new ushort[1 << FAST_BITS];
        public readonly int[] MaxCode = new int[17];
        public readonly int[] MinCode = new int[17];
        public readonly int[] ValuePointer = new int[17];
        public byte[] Values = Array.Empty<byte>();

        public static Huffman Build(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> values)
        {
            var table = new Huffman { Values = values.ToArray() };
            int code = 0, k = 0;
            for (int length = 1; length <= 16; length++)
            {
                int count = counts[length - 1];
                table.ValuePointer[length] = k;
                table.MinCode[length] = code;
                for (int i = 0; i < count; i++, code++, k++)
                {
                    if (code >= 1 << length)
                    {
                        throw new InvalidDataException("A JPEG Huffman table has more codes than its lengths allow.");
                    }
                    if (length <= FAST_BITS)
                    {
                        int shift = FAST_BITS - length;
                        for (int fill = code << shift; fill < (code + 1) << shift; fill++)
                        {
                            table.Fast[fill] = (ushort)((length << 8) | values[k]);
                        }
                    }
                }
                table.MaxCode[length] = count > 0 ? code - 1 : -1;
                code <<= 1;
            }
            return table;
        }

        public int Decode(ref BitReader bits)
        {
            int fast = Fast[bits.Peek(FAST_BITS)];
            if (fast != 0)
            {
                bits.Skip(fast >> 8);
                return fast & 0xFF;
            }
            for (int length = FAST_BITS + 1; length <= 16; length++)
            {
                int code = bits.Peek(length);
                if (code <= MaxCode[length])
                {
                    bits.Skip(length);
                    return Values[ValuePointer[length] + code - MinCode[length]];
                }
            }
            throw new InvalidDataException("A JPEG Huffman code isn't in its table.");
        }
    }

    // Reads the entropy-coded data of a scan: bytes are stuffed (FF 00 stands for FF),
    // and a marker ends it. Past a marker, or the end of the data, it reads zeros and
    // counts them, so a scan that needed them is known to be short.
    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private ulong _buffer;
        private int _count;
        private long _realBits;
        private long _usedBits;
        private bool _overranBefore;

        public BitReader(ReadOnlySpan<byte> data, int position)
        {
            _data = data;
            Position = position;
        }

        /// <summary>Where the next byte would be read: at a marker, once one has been reached.</summary>
        public int Position { get; private set; }

        public bool AtMarker { get; private set; }

        /// <summary>True if more bits were used than the data had.</summary>
        public readonly bool Overran => _overranBefore || _usedBits > _realBits;

        public int Peek(int n)
        {
            if (_count < n)
            {
                Fill();
            }
            return (int)(_buffer >> (64 - n));
        }

        public void Skip(int n)
        {
            _buffer <<= n;
            _count -= n;
            _usedBits += n;
        }

        public int Receive(int n)
        {
            if (n == 0)
            {
                return 0;
            }
            int value = Peek(n);
            Skip(n);
            return value;
        }

        /// <summary>Drops the bits left over and steps past a restart marker.</summary>
        public void Restart()
        {
            _overranBefore = Overran;
            _buffer = 0;
            _count = 0;
            _usedBits = _realBits = 0;
            AtMarker = false;

            // The marker should be next; past damage, look for the next one.
            while (Position + 1 < _data.Length)
            {
                if (_data[Position] == 0xFF && _data[Position + 1] >= 0xD0 && _data[Position + 1] <= 0xD7)
                {
                    Position += 2;
                    return;
                }
                Position++;
            }
            throw new InvalidDataException("A JPEG restart marker is missing.");
        }

        private void Fill()
        {
            while (_count <= 56)
            {
                int b = 0;
                if (!AtMarker && Position < _data.Length)
                {
                    b = _data[Position];
                    if (b == 0xFF)
                    {
                        int next = Position + 1 < _data.Length ? _data[Position + 1] : -1;
                        if (next == 0)
                        {
                            Position += 2;
                            _realBits += 8;
                        }
                        else
                        {
                            AtMarker = true;
                            b = 0;
                        }
                    }
                    else
                    {
                        Position++;
                        _realBits += 8;
                    }
                }
                _buffer |= (ulong)b << (56 - _count);
                _count += 8;
            }
        }
    }

    /// <summary>True if the data starts with a JPEG's start-of-image marker.</summary>
    public static bool IsJpeg(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    /// <exception cref="InvalidDataException">The data isn't a JPEG this decoder can read.</exception>
    public static Texture Decode(ReadOnlySpan<byte> data)
    {
        if (!IsJpeg(data))
        {
            throw new InvalidDataException("Not a JPEG.");
        }

        var quant = new int[4][];
        var dcTables = new Huffman?[4];
        var acTables = new Huffman?[4];
        Component[]? components = null;
        int width = 0, height = 0, maxH = 1, maxV = 1, restartInterval = 0, scans = 0;
        int adobeTransform = -1;

        int position = 2;
        while (true)
        {
            // Markers may be preceded by fill bytes of FF.
            while (position < data.Length && data[position] != 0xFF)
            {
                position++;
            }
            while (position < data.Length && data[position] == 0xFF)
            {
                position++;
            }
            if (position >= data.Length)
            {
                break;                             // No end-of-image marker: what was decoded stands.
            }
            int marker = data[position++];
            if (marker == 0xD9)
            {
                break;                             // End of image.
            }
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD8))
            {
                continue;                          // Markers with no segment.
            }

            if (position + 2 > data.Length)
            {
                throw new InvalidDataException("The JPEG ends early.");
            }
            int length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(position));
            if (length < 2 || position + length > data.Length)
            {
                throw new InvalidDataException("A JPEG segment runs past the end of the data.");
            }
            var segment = data.Slice(position + 2, length - 2);
            position += length;

            switch (marker)
            {
                case 0xDB:
                    ReadQuantTables(segment, quant);
                    break;

                case 0xC4:
                    ReadHuffmanTables(segment, dcTables, acTables);
                    break;

                case 0xC0:                         // Baseline.
                case 0xC1:                         // Extended sequential, Huffman: the same decoding at 8 bits.
                    if (components != null)
                    {
                        throw new InvalidDataException("The JPEG has more than one frame.");
                    }
                    components = ReadFrame(segment, out width, out height, out maxH, out maxV);
                    break;

                case 0xC2: case 0xC3: case 0xC5: case 0xC6: case 0xC7:
                case 0xC9: case 0xCA: case 0xCB: case 0xCD: case 0xCE: case 0xCF:
                    throw new InvalidDataException($"The JPEG is {FrameKind(marker)}; only baseline JPEGs are read.");

                case 0xDD:
                    if (segment.Length < 2)
                    {
                        throw new InvalidDataException("The JPEG restart interval is short.");
                    }
                    restartInterval = BinaryPrimitives.ReadUInt16BigEndian(segment);
                    break;

                case 0xEE:                         // Adobe: says whether three components are YCbCr or RGB.
                    if (segment.Length >= 12 && segment[..5].SequenceEqual("Adobe"u8))
                    {
                        adobeTransform = segment[11];
                    }
                    break;

                case 0xDA:
                    if (components == null)
                    {
                        throw new InvalidDataException("A JPEG scan comes before its frame.");
                    }
                    position = DecodeScan(data, position, segment, components, width, height, maxH, maxV, quant, dcTables, acTables, restartInterval);
                    scans++;
                    break;

                default:
                    break;                         // Application data, comments and the like.
            }
        }

        if (components == null || scans == 0)
        {
            throw new InvalidDataException("The JPEG has no image data.");
        }
        return ToTexture(components, width, height, maxH, maxV, adobeTransform);
    }

    private static string FrameKind(int marker) => marker switch
    {
        0xC2 or 0xC6 or 0xCA or 0xCE => "progressive",
        0xC3 or 0xC7 or 0xCB or 0xCF => "lossless",
        _ => "arithmetic coded or hierarchical",
    };

    private static void ReadQuantTables(ReadOnlySpan<byte> segment, int[][] quant)
    {
        int offset = 0;
        while (offset < segment.Length)
        {
            int precision = segment[offset] >> 4, id = segment[offset] & 0x0F;
            int size = precision == 0 ? 64 : 128;
            if (id > 3 || precision > 1 || offset + 1 + size > segment.Length)
            {
                throw new InvalidDataException("A JPEG quantization table is malformed.");
            }
            var table = new int[64];
            for (int k = 0; k < 64; k++)
            {
                table[k] = precision == 0
                    ? segment[offset + 1 + k]
                    : BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(offset + 1 + 2 * k));
            }
            quant[id] = table;
            offset += 1 + size;
        }
    }

    private static void ReadHuffmanTables(ReadOnlySpan<byte> segment, Huffman?[] dc, Huffman?[] ac)
    {
        int offset = 0;
        while (offset < segment.Length)
        {
            if (offset + 17 > segment.Length)
            {
                throw new InvalidDataException("A JPEG Huffman table is short.");
            }
            int kind = segment[offset] >> 4, id = segment[offset] & 0x0F;
            var counts = segment.Slice(offset + 1, 16);
            int total = 0;
            foreach (var count in counts)
            {
                total += count;
            }
            if (kind > 1 || id > 3 || total > 256 || offset + 17 + total > segment.Length)
            {
                throw new InvalidDataException("A JPEG Huffman table is malformed.");
            }
            var table = Huffman.Build(counts, segment.Slice(offset + 17, total));
            (kind == 0 ? dc : ac)[id] = table;
            offset += 17 + total;
        }
    }

    private static Component[] ReadFrame(ReadOnlySpan<byte> segment, out int width, out int height, out int maxH, out int maxV)
    {
        if (segment.Length < 6)
        {
            throw new InvalidDataException("The JPEG frame header is short.");
        }
        int precision = segment[0];
        height = BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(1));
        width = BinaryPrimitives.ReadUInt16BigEndian(segment.Slice(3));
        int count = segment[5];
        if (precision != 8)
        {
            throw new InvalidDataException($"The JPEG has {precision}-bit samples; only 8-bit JPEGs are read.");
        }
        if (width == 0 || height == 0)
        {
            throw new InvalidDataException("The JPEG has no width or height (or gives its height later, which isn't supported).");
        }
        if ((long)width * height > MAX_PIXELS)
        {
            throw new InvalidDataException($"The JPEG is {width}x{height}, larger than a texture can be.");
        }
        if ((count != 1 && count != 3) || segment.Length < 6 + 3 * count)
        {
            throw new InvalidDataException($"The JPEG has {count} components; only greyscale and three-component JPEGs are read.");
        }

        var components = new Component[count];
        maxH = 1;
        maxV = 1;
        for (int i = 0; i < count; i++)
        {
            var c = new Component
            {
                Id = segment[6 + 3 * i],
                H = segment[7 + 3 * i] >> 4,
                V = segment[7 + 3 * i] & 0x0F,
                QuantTable = segment[8 + 3 * i],
            };
            if (c.H < 1 || c.H > 4 || c.V < 1 || c.V > 4 || c.QuantTable > 3)
            {
                throw new InvalidDataException("A JPEG component's sampling or quantization table is malformed.");
            }
            maxH = Math.Max(maxH, c.H);
            maxV = Math.Max(maxV, c.V);
            components[i] = c;
        }

        int mcusWide = (width + 8 * maxH - 1) / (8 * maxH);
        int mcusHigh = (height + 8 * maxV - 1) / (8 * maxV);
        foreach (var c in components)
        {
            c.BlocksWide = mcusWide * c.H;
            c.BlocksHigh = mcusHigh * c.V;
            c.Plane = new byte[c.BlocksWide * 8 * c.BlocksHigh * 8];
        }
        return components;
    }

    // Decodes one scan and returns where the data after it starts.
    private static int DecodeScan(
        ReadOnlySpan<byte> data, int position, ReadOnlySpan<byte> header, Component[] frame,
        int width, int height, int maxH, int maxV,
        int[][] quant, Huffman?[] dcTables, Huffman?[] acTables, int restartInterval)
    {
        int count = header.Length > 0 ? header[0] : 0;
        if (count < 1 || count > 4 || header.Length < 1 + 2 * count + 3)
        {
            throw new InvalidDataException("A JPEG scan header is malformed.");
        }
        var scan = new Component[count];
        for (int i = 0; i < count; i++)
        {
            int id = header[1 + 2 * i];
            var c = Array.Find(frame, f => f.Id == id) ?? throw new InvalidDataException($"A JPEG scan names component {id}, which the frame doesn't have.");
            c.DcTable = header[2 + 2 * i] >> 4;
            c.AcTable = header[2 + 2 * i] & 0x0F;
            if (c.DcTable > 3 || c.AcTable > 3 || dcTables[c.DcTable] == null || acTables[c.AcTable] == null || quant[c.QuantTable] == null)
            {
                throw new InvalidDataException("A JPEG scan uses a Huffman or quantization table it hasn't been given.");
            }
            c.Predictor = 0;
            scan[i] = c;
        }

        var bits = new BitReader(data, position);
        Span<float> block = stackalloc float[64];
        int mcusWide, mcusHigh;
        if (count == 1)
        {
            // One component on its own: its blocks one at a time, over its own sampled size.
            var c = scan[0];
            mcusWide = CeilDiv(CeilDiv(width * c.H, maxH), 8);
            mcusHigh = CeilDiv(CeilDiv(height * c.V, maxV), 8);
        }
        else
        {
            mcusWide = CeilDiv(width, 8 * maxH);
            mcusHigh = CeilDiv(height, 8 * maxV);
        }

        int mcus = mcusWide * mcusHigh;
        for (int mcu = 0; mcu < mcus; mcu++)
        {
            if (restartInterval > 0 && mcu > 0 && mcu % restartInterval == 0)
            {
                bits.Restart();
                foreach (var c in scan)
                {
                    c.Predictor = 0;
                }
            }

            int mx = mcu % mcusWide, my = mcu / mcusWide;
            if (count == 1)
            {
                DecodeBlock(ref bits, scan[0], quant, dcTables, acTables, block, mx, my);
                continue;
            }
            foreach (var c in scan)
            {
                for (int by = 0; by < c.V; by++)
                {
                    for (int bx = 0; bx < c.H; bx++)
                    {
                        DecodeBlock(ref bits, c, quant, dcTables, acTables, block, mx * c.H + bx, my * c.V + by);
                    }
                }
            }
        }

        if (bits.Overran)
        {
            throw new InvalidDataException("The JPEG ends early.");
        }

        // The next marker: not a stuffed FF 00, a restart marker or a fill byte.
        int end = bits.Position;
        while (end + 1 < data.Length &&
            !(data[end] == 0xFF && data[end + 1] != 0x00 && data[end + 1] != 0xFF && (data[end + 1] < 0xD0 || data[end + 1] > 0xD7)))
        {
            end++;
        }
        return end;
    }

    private static int CeilDiv(int a, int b) => (a + b - 1) / b;

    private static void DecodeBlock(
        ref BitReader bits, Component c, int[][] quant, Huffman?[] dcTables, Huffman?[] acTables,
        scoped Span<float> block, int blockX, int blockY)
    {
        var q = quant[c.QuantTable];
        var dc = dcTables[c.DcTable]!;
        var ac = acTables[c.AcTable]!;

        block.Clear();
        int size = dc.Decode(ref bits);
        if (size > 11)
        {
            throw new InvalidDataException("A JPEG DC difference is too large.");
        }
        c.Predictor += Extend(bits.Receive(size), size);
        block[0] = c.Predictor * q[0];

        bool acOnly = true;
        for (int k = 1; k < 64;)
        {
            int rs = ac.Decode(ref bits);
            int run = rs >> 4, magnitude = rs & 0x0F;
            if (magnitude == 0)
            {
                if (run != 15)
                {
                    break;                         // End of block.
                }
                k += 16;
                continue;
            }
            k += run;
            if (k > 63)
            {
                throw new InvalidDataException("A JPEG block has more than 64 coefficients.");
            }
            block[ZigZag[k]] = Extend(bits.Receive(magnitude), magnitude) * q[k];
            acOnly = false;
            k++;
        }

        if (blockX >= c.BlocksWide || blockY >= c.BlocksHigh)
        {
            return;                                // Past the padded grid: decoded only to stay in step.
        }
        int stride = c.Stride;
        int origin = blockY * 8 * stride + blockX * 8;
        if (acOnly)
        {
            byte value = Clamp(block[0] / 8f + 128f);
            for (int y = 0; y < 8; y++)
            {
                c.Plane.AsSpan(origin + y * stride, 8).Fill(value);
            }
            return;
        }
        InverseDct(block, c.Plane.AsSpan(origin), stride);
    }

    // A difference coded in "size" bits: the top half of the range positive, the bottom negative.
    private static int Extend(int value, int size) =>
        size == 0 ? 0 : value < 1 << (size - 1) ? value - (1 << size) + 1 : value;

    // A separable inverse DCT: the rows, then the columns, then the level shift.
    private static void InverseDct(Span<float> block, Span<byte> output, int stride)
    {
        Span<float> rows = stackalloc float[64];
        var cos = Cos;
        for (int y = 0; y < 8; y++)
        {
            var row = block.Slice(y * 8, 8);
            for (int x = 0; x < 8; x++)
            {
                float sum = 0;
                int basis = x * 8;
                for (int u = 0; u < 8; u++)
                {
                    sum += cos[basis + u] * row[u];
                }
                rows[y * 8 + x] = sum;
            }
        }
        for (int x = 0; x < 8; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                float sum = 0;
                int basis = y * 8;
                for (int v = 0; v < 8; v++)
                {
                    sum += cos[basis + v] * rows[v * 8 + x];
                }
                output[y * stride + x] = Clamp(sum + 128f);
            }
        }
    }

    private static float[] BuildCos()
    {
        var cos = new float[64];
        for (int x = 0; x < 8; x++)
        {
            for (int u = 0; u < 8; u++)
            {
                double scale = u == 0 ? 1 / Math.Sqrt(2) : 1;
                cos[x * 8 + u] = (float)(scale * Math.Cos((2 * x + 1) * u * Math.PI / 16) / 2);
            }
        }
        return cos;
    }

    private static byte Clamp(float value) => value <= 0f ? (byte)0 : value >= 255f ? (byte)255 : (byte)(value + 0.5f);

    // Each component brought up to the full size, then YCbCr made RGB as JFIF defines it.
    private static Texture ToTexture(Component[] components, int width, int height, int maxH, int maxV, int adobeTransform)
    {
        var rgba = new byte[width * height * 4];
        if (components.Length == 1)
        {
            var grey = Upsample(components[0], width, height, maxH, maxV);
            for (int i = 0; i < width * height; i++)
            {
                rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = grey[i];
                rgba[i * 4 + 3] = 255;
            }
            return new Texture(width, height, rgba);
        }

        // Three components are YCbCr unless an Adobe marker, or the components' ids, say RGB.
        bool rgb = adobeTransform == 0 ||
            (adobeTransform < 0 && components[0].Id == 'R' && components[1].Id == 'G' && components[2].Id == 'B');
        var p0 = Upsample(components[0], width, height, maxH, maxV);
        var p1 = Upsample(components[1], width, height, maxH, maxV);
        var p2 = Upsample(components[2], width, height, maxH, maxV);
        for (int i = 0; i < width * height; i++)
        {
            int o = i * 4;
            if (rgb)
            {
                rgba[o] = p0[i];
                rgba[o + 1] = p1[i];
                rgba[o + 2] = p2[i];
            }
            else
            {
                float y = p0[i], cb = p1[i] - 128f, cr = p2[i] - 128f;
                rgba[o] = Clamp(y + 1.402f * cr);
                rgba[o + 1] = Clamp(y - 0.344136f * cb - 0.714136f * cr);
                rgba[o + 2] = Clamp(y + 1.772f * cb);
            }
            rgba[o + 3] = 255;
        }
        return new Texture(width, height, rgba);
    }

    // A component at the full image size. Halved chroma, across, down or both, is
    // interpolated between its neighbouring samples with libjpeg's "fancy upsampling"
    // (weights 3:1 each way, the same rounding), so it decodes as libjpeg does; any
    // other ratio repeats each sample.
    private static byte[] Upsample(Component c, int width, int height, int maxH, int maxV)
    {
        var full = new byte[width * height];
        int stride = c.Stride;
        var plane = c.Plane;
        int sampledWidth = CeilDiv(width * c.H, maxH), sampledHeight = CeilDiv(height * c.V, maxV);
        bool across = c.H * 2 == maxH && sampledWidth > 1, down = c.V * 2 == maxV && sampledHeight > 1;
        bool fancy = (across || c.H == maxH) && (down || c.V == maxV) && (across || down);

        if (!fancy)
        {
            for (int y = 0; y < height; y++)
            {
                int row = y * c.V / maxV * stride;
                for (int x = 0; x < width; x++)
                {
                    full[y * width + x] = plane[row + x * c.H / maxH];
                }
            }
            return full;
        }

        // Each sampled row gives one output row, or two when halved down: the upper leans
        // on the row above, the lower on the row below (the edge rows repeat themselves).
        var columnSums = new int[sampledWidth];
        for (int y = 0; y < height; y++)
        {
            int sampledRow = down ? y / 2 : y;
            int near = sampledRow * stride;
            if (down)
            {
                bool upper = (y & 1) == 0;
                int farRow = Math.Clamp(upper ? sampledRow - 1 : sampledRow + 1, 0, sampledHeight - 1);
                int far = farRow * stride;
                for (int x = 0; x < sampledWidth; x++)
                {
                    columnSums[x] = plane[near + x] * 3 + plane[far + x];
                }
                if (!across)
                {
                    int bias = upper ? 1 : 2;
                    for (int x = 0; x < width; x++)
                    {
                        full[y * width + x] = (byte)((columnSums[x] + bias) >> 2);
                    }
                    continue;
                }
                AcrossFromSums(columnSums, sampledWidth, full.AsSpan(y * width, width));
            }
            else
            {
                AcrossFromRow(plane.AsSpan(near, sampledWidth), full.AsSpan(y * width, width));
            }
        }
        return full;
    }

    // Halved across only (libjpeg's h2v1): each sample makes two, each 3:1 with its nearer neighbour.
    private static void AcrossFromRow(ReadOnlySpan<byte> row, Span<byte> output)
    {
        int n = row.Length;
        for (int x = 0; x < n; x++)
        {
            int value = row[x] * 3;
            Put(output, 2 * x, (byte)(x == 0 ? row[0] : (value + row[x - 1] + 1) >> 2));
            Put(output, 2 * x + 1, (byte)(x == n - 1 ? row[x] : (value + row[x + 1] + 2) >> 2));
        }
    }

    // Halved both ways (libjpeg's h2v2): the column sums already weigh the two rows 3:1,
    // and each sum makes two outputs, each 3:1 with its nearer neighbour.
    private static void AcrossFromSums(int[] sums, int n, Span<byte> output)
    {
        for (int x = 0; x < n; x++)
        {
            int value = sums[x] * 3;
            int left = x == 0 ? (sums[0] * 4 + 8) >> 4 : (value + sums[x - 1] + 8) >> 4;
            int right = x == n - 1 ? (sums[x] * 4 + 7) >> 4 : (value + sums[x + 1] + 7) >> 4;
            Put(output, 2 * x, (byte)left);
            Put(output, 2 * x + 1, (byte)right);
        }
    }

    // The last sample of an odd width makes one more output than the image has.
    private static void Put(Span<byte> output, int x, byte value)
    {
        if (x < output.Length)
        {
            output[x] = value;
        }
    }
}
