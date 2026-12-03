# VP9Benchmarks

Speed benchmark for [SIPSorcery.VP9](../../../src/Codecs/SIPSorcery.VP9), the C# port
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
| `--tiles n` | log2 of the encoder's tile columns (default log2 of the threads, as `VP9Codec`; the encoder caps it by the width) |
| `--speed n` | the encoder's cpu-used, 5 to 9 (7) |
| `--kbps n` | the encoder's target bitrate (default 0.05 bits a pixel) |
| `--no-row-mt` | no row based multithreading, which is on with more than one thread (as `VP9Codec` has it): only tile columns on threads |

1080p at speed 7 on an i9-10900 (about 3 Mbit/s), the best of several runs
(runs of the same set-up on this machine, a desktop in use, varied by up to a
third):

| A frame | `--c` | 1 thread | `--threads 2` | `--threads 4` | `--threads 8` | `--threads 16` |
|---|---|---|---|---|---|---|
| `encode 1920x1080` | 315 ms | 42.0 ms | 25.8 ms | 13.7 ms | 10.9 ms | 9.9 ms |
| `decode 1920x1080` | 62.3 ms | 9.7 ms | 5.6 ms | 3.2 ms | | |

`encode 1920x1080 --threads 4 --no-row-mt` (4 tile columns) took 16.5 ms at
best, within a few percent of row based multithreading run beside it: more
threads than tile columns is where row based multithreading helps.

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
