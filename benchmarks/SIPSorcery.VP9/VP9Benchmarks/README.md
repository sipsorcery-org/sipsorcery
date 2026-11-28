# VP9Benchmarks

Speed benchmark for [SIPSorcery.VP9](../../../src/SIPSorcery.VP9), the C# port
of libvpx's VP9 codec. It encodes or decodes flat out for a while after a
couple of seconds' warm-up, and reports the frame rate and what was allocated
once warmed up.

```
dotnet run -c Release -- encode|decode <width>x<height> [seconds] [options]
```

The frames are camera-like (H264Benchmarks' `TestFrames`: a textured
background panning at a sub-pixel rate, a block crossing it, sensor noise).
`decode` first encodes a clip of them with the same threads (up to 4) and
decodes that.

| Option | |
|---|---|
| `--c` | C kernels only, no SIMD (the `SIPSorcery.VP9.DisableSimd` switch) |
| `--threads n` | encoder or decoder threads (1) |
| `--tiles n` | log2 of the encoder's tile columns (default log2 of the threads, as libwebrtc) |
| `--speed n` | the encoder's cpu-used, 5 to 9 (7) |
| `--kbps n` | the encoder's target bitrate (default 0.05 bits a pixel) |
| `--row-mt` | row based multithreading; the port runs its jobs on the calling thread, so tile columns are what it threads |

1080p at speed 7 on an i9-10900 (about 3 Mbit/s):

| A frame | `--c` | 1 thread | `--threads 2` | `--threads 4` |
|---|---|---|---|---|
| `encode 1920x1080` | 312 ms | 48.7 ms | 28.0 ms | 16.4 ms |
| `decode 1920x1080` | 58.7 ms | 9.7 ms | 5.4 ms | 3.1 ms |

## Profiling

It runs in one process, so a sampling profiler can watch it. Without any tool
installed, the runtime's EventPipe can write a trace (PowerShell):

```
$env:DOTNET_EnableEventPipe = "1"
$env:DOTNET_EventPipeOutputPath = "encode.nettrace"
$env:DOTNET_EventPipeConfig = "Microsoft-DotNETCore-SampleProfiler:0:5,Microsoft-Windows-DotNETRuntime:0x4c14fccbd:5"
dotnet bin/Release/net10.0/VP9Benchmarks.dll encode 1920x1080 10
```

Open `encode.nettrace` in PerfView or Visual Studio, or convert it for
speedscope with `dotnet-trace convert`.
