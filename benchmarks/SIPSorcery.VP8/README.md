# SIPSorcery.VP8 benchmarks

Speed of the [VP8 port](../../src/Codecs/SIPSorcery.VP8), encoding or decoding flat out on generated
camera-like frames (or a file's), after a warm-up:

```
dotnet run -c Release --project VP8Benchmarks -- encode 1920x1088 10 --threads 4
dotnet run -c Release --project VP8Benchmarks -- decode 1920x1088 10
```

`--c` turns the SIMD kernels off, `--speed`, `--kbps` and `--threads` set the encoder, and `--yuv file`
reads raw I420 frames. It has no harness of its own, so it can run under `dotnet-trace`.

On an i9-10900 with .NET 10, 28 December 2026, milliseconds a frame:

| Encode | 1 thread | 2 | 4 | 8 |
|---|---|---|---|---|
| 640x480 | 3.71 | | 1.85 | |
| 1280x720 | 10.01 | | 4.69 | |
| 1920x1088 | 22.70 | 14.27 | 10.69 | 7.80 |

Decoding 1920x1088 takes 5.16 ms, without conversion from I420. Nothing is allocated a frame once warmed
up. These drive the codec directly; the package's README has `VP8Codec`'s times on a film clip.
