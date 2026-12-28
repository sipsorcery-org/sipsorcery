//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: Speed benchmark for SIPSorcery.VP8, the C# port of libvpx's VP8
// codec.
//
//   VP8Benchmarks encode|decode <width>x<height> [seconds] [options]
//       Encodes or decodes flat out for a while (10 s by default) after a
//       warm-up, and reports the frame rate and what was allocated once warmed
//       up. Without a harness of its own, so it can run under a profiler (see
//       the README).
//
//   Options:
//       --c            C kernels only (no SIMD), the SIPSorcery.VP8.DisableSimd switch.
//       --threads n    encoder or decoder threads (1).
//       --speed n      the encoder's realtime speed, 1 to 16 (6).
//       --kbps n       the encoder's target bitrate (0.1 bits a pixel).
//       --yuv file     raw I420 frames to use instead of the generated ones.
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

using System.Diagnostics;
using H264Benchmarks;
using VP8Benchmarks;

const int FRAMES = 60;

var options = new List<string>(args);
bool cKernels = Flag("--c");
int threads = Value("--threads", 1);
string? yuv = Text("--yuv");
var settings = new EncoderSettings
{
    Threads = threads,
    Speed = Value("--speed", 6),
    Kbps = Value("--kbps", 0),
};
if (options.Count < 2 || (options[0] != "encode" && options[0] != "decode"))
{
    Console.Error.WriteLine("Usage: VP8Benchmarks encode|decode <width>x<height> [seconds] [--c] [--threads n] [--speed n] [--kbps n] [--yuv file]");
    return 1;
}
if (cKernels)
{
    AppContext.SetSwitch("SIPSorcery.VP8.DisableSimd", true);
}
bool encode = options[0] == "encode";
var (width, height) = Resolutions.Parse(options[1]);
double seconds = options.Count > 2 ? double.Parse(options[2]) : 10;

Console.WriteLine($"{(yuv != null ? "Reading" : "Generating")} {FRAMES} {width}x{height} frames ...");
byte[][] frames = yuv != null ? ReadYuv(yuv, width, height, FRAMES) : TestFrames.Generate(width, height, FRAMES);

using var encoder = new BenchEncoder(width, height, settings);
using var decoder = new BenchDecoder(threads);
List<byte[]>? clip = null;
if (!encode)
{
    Console.WriteLine($"Encoding a {2 * (FRAMES - 1)} frame clip to decode ...");
    using var clipEncoder = new BenchEncoder(width, height, new EncoderSettings { Kbps = settings.Kbps, Threads = Math.Min(threads, 4) }) { KeepLast = true };
    clip = new List<byte[]>();
    for (int i = 0; i < 2 * (FRAMES - 1); i++)
    {
        clipEncoder.Encode(frames[TestFrames.PingPong(i, FRAMES)]);
        clip.Add(clipEncoder.Last!);
    }
}
long index = 0;
long bytes = 0;

long Step()
{
    if (encode)
    {
        return encoder.Encode(frames[TestFrames.PingPong(index++, frames.Length)]);
    }
    // The clip repeats from its key frame, and only the first frame is one.
    byte[] frame = clip![(int)(index++ % clip.Count)];
    if (!decoder.Decode(frame))
    {
        throw new InvalidOperationException($"Frame {index - 1} did not decode.");
    }
    return frame.Length;
}

// A couple of seconds' warm-up, for tiered compilation and for the codec's buffers.
var warmup = Stopwatch.StartNew();
while (warmup.Elapsed.TotalSeconds < 2)
{
    Step();
}

long startFrames = index;
// The whole process's, so the codec's threads count too.
long startAllocated = GC.GetTotalAllocatedBytes(true);
int startGen0 = GC.CollectionCount(0);
int startSkipped = encoder.Skipped;
var sw = Stopwatch.StartNew();
while (sw.Elapsed.TotalSeconds < seconds)
{
    bytes += Step();
}
sw.Stop();
long done = index - startFrames;
long allocated = GC.GetTotalAllocatedBytes(true) - startAllocated;

string kernels = (cKernels ? "C kernels" : "SIMD kernels") + (threads > 1 ? $", {threads} threads" : ", 1 thread");
Console.WriteLine($"{(encode ? "Encoded" : "Decoded")} {done} {width}x{height} frames in {sw.Elapsed.TotalSeconds:0.00} s ({kernels}): " +
    $"{done / sw.Elapsed.TotalSeconds:0.0} frames a second, {sw.Elapsed.TotalMilliseconds / done:0.00} ms a frame.");
if (encode)
{
    Console.WriteLine($"Speed {settings.Speed}, {encoder.Kbps} kbps target, {encoder.Skipped - startSkipped} dropped, " +
        $"{bytes * 8 / 1000.0 / (done / (double)BenchEncoder.FRAME_RATE):0} kbps coded at {BenchEncoder.FRAME_RATE} fps.");
}
Console.WriteLine($"Allocated {allocated} bytes ({allocated / (double)done:0.0} a frame), {GC.CollectionCount(0) - startGen0} gen0 collections.");
return 0;

bool Flag(string name) => options.Remove(name);

string? Text(string name)
{
    int at = options.IndexOf(name);
    if (at < 0 || at + 1 >= options.Count)
    {
        return null;
    }
    string value = options[at + 1];
    options.RemoveRange(at, 2);
    return value;
}

// Raw I420 frames, so the same ones can be given to vp8ref enctime.
static byte[][] ReadYuv(string path, int width, int height, int count)
{
    using var file = File.OpenRead(path);
    int size = width * height + 2 * ((width + 1) / 2) * ((height + 1) / 2);
    var frames = new byte[count][];
    for (int i = 0; i < count; i++)
    {
        file.ReadExactly(frames[i] = new byte[size]);
    }
    return frames;
}

int Value(string name, int fallback)
{
    int at = options.IndexOf(name);
    if (at < 0)
    {
        return fallback;
    }
    if (at + 1 >= options.Count || !int.TryParse(options[at + 1], out int value))
    {
        throw new ArgumentException($"{name} takes a number.");
    }
    options.RemoveRange(at, 2);
    return value;
}
