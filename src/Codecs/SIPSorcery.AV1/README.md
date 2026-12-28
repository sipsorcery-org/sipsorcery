# SIPSorcery.AV1

An AV1 video decoder and realtime encoder for [SIPSorcery](https://www.nuget.org/packages/SIPSorcery), in C# with no native dependencies. Both are ports of [libaom](https://aomedia.googlesource.com/aom/)'s:

- The decoder is generated from libaom 3.15.3's C, and decodes to exactly the same frames. The tools, the C reference and how to regenerate it are in [thirdparty/libaom-av1-dotnet-port](https://github.com/sipsorcery-org/sipsorcery/tree/master/thirdparty/libaom-av1-dotnet-port).
- The encoder is [av1rt](https://github.com/BorgGames/av1rt), a port of libaom's realtime encoder, whose source is in [SIPSorcery.AV1.Encoder](https://github.com/sipsorcery-org/sipsorcery/tree/master/src/Codecs/SIPSorcery.AV1.Encoder).

It needs .NET 10 or later.

`AV1VideoEncoder` does both, so it fits wherever SIPSorcery takes an `IVideoEncoder`.

## Encoding

```csharp
using SIPSorcery.AV1;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;

var codec = new AV1VideoEncoder();
var video = new VideoTestPatternSource(codec);
var pc = new RTCPeerConnection();
pc.addTrack(new MediaStreamTrack(video.GetVideoSourceFormats(), MediaStreamStatusEnum.SendOnly));
pc.OnVideoFormatsNegotiated += formats => video.SetVideoSourceFormat(formats.First());
video.OnVideoSourceEncodedSample += pc.SendVideo;
```

When the receiver asks for a key frame, `RTCPeerConnection` raises `OnKeyFrameRequested`: call `codec.ForceKeyFrame()` from it.

## Decoding

```csharp
var codec = new AV1VideoEncoder();
var pc = new RTCPeerConnection();
pc.addTrack(new MediaStreamTrack(codec.SupportedFormats, MediaStreamStatusEnum.RecvOnly));
pc.OnVideoFrameReceived += (remoteEndPoint, timestamp, frame, format) =>
{
    foreach (VideoSample picture in codec.DecodeVideo(frame, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1))
    {
        // picture.Sample is picture.Width x picture.Height, each row padded to a multiple of 4 bytes.
    }
    if (codec.KeyFrameRequired)
    {
        pc.RequestKeyFrame();   // At most once a second or so.
    }
};
```

- Pictures come as BGR, RGB or I420. `DecodeVideoFaster` gives the same in a buffer the codec re-uses, so nothing the size of a frame is allocated.
- `KeyFrameRequired` is true when a frame didn't decode, or the stream was joined after its key frame. Nothing is shown until the next key frame, and browsers send one only when asked.
- RGB is converted with the colour matrix and range the stream signals, or BT.601 limited range if it signals none, as the library's other decoders do. Ask for I420 to convert it yourself: Chrome sends a canvas as full range BT.709, for example, without saying so in the stream.
- Of a stream with spatial layers it shows the highest. Temporal layers can be dropped before it.
- It decodes 8-bit streams: 4:2:0, and 4:2:2, 4:4:4 and monochrome too, which come out as 4:2:0. It refuses 10 and 12-bit ones, and logs why.
- `DecoderThreads` sets how many threads it uses. The default, 0, chooses by the frame size: 1 up to 640x360, 2 below 1280x720 and 4 from there.

## Speed

The decoder's kernels use AVX2, SSE or Arm's AdvSimd, through .NET's vectors. Milliseconds a frame on a 10 core i9-10900, decoding film to I420:

| Stream | 1 thread | 2 | 4 | 8 |
|---|---:|---:|---:|---:|
| 352x288, realtime | 1.7 | 1.2 | 1.1 | 1.2 |
| 1920x1080, realtime, with tiles | 10.0 | 6.0 | 3.7 | 3.1 |
| 1920x1080, good quality, one tile | 15.4 | 10.3 | 10.1 | 10.1 |

A stream with one tile gains little past two threads, because its symbols have to be read in order. libaom's own C has the same limit.
