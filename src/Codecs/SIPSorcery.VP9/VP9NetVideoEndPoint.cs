//-----------------------------------------------------------------------------
// Filename: VP9NetVideoEndPoint.cs
//
// Description: A SIPSorcery video sink for the pure C# VP9 decoder: give it
// the frames an RTP session assembles and it raises the decoded pictures.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created, from SIPSorcery.H264's H264NetVideoEndPoint.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.VP9;

/// <summary>
/// A video sink that decodes VP9 with <see cref="VP9Codec"/>. Wire
/// <c>RTCPeerConnection.OnVideoFrameReceived</c> to <see cref="GotVideoFrame"/> and handle
/// <see cref="OnVideoSinkDecodedSample"/> or <see cref="OnVideoSinkDecodedSampleFaster"/>, which
/// carry BGR pictures. Handle <see cref="OnKeyFrameRequired"/> by sending the sender an RTCP PLI.
/// </summary>
public sealed class VP9NetVideoEndPoint : IVideoSink, IDisposable
{
    /// <summary>The shortest time between two <see cref="OnKeyFrameRequired"/> events.</summary>
    public const int KEY_FRAME_REQUEST_INTERVAL_MS = 1000;

    /// <summary>The formats the sink decodes: VP9, any profile with 8-bit samples.</summary>
    public static readonly List<VideoFormat> SupportedFormats = new()
    {
        new VideoFormat(VideoCodecsEnum.VP9, VP9Codec.VP9_SUGGESTED_FORMAT_ID)
    };

    private readonly MediaFormatManager<VideoFormat> _formatManager;
    private readonly VP9Codec _codec = new();
    // So the first request is never held back (Environment.TickCount64 starts at 0).
    private long _lastKeyFrameRequest = -KEY_FRAME_REQUEST_INTERVAL_MS;
    private bool _isClosed;

    /// <summary>
    /// Raised for each decoded picture, as BGR with each row padded to a multiple of 4 bytes, in an
    /// array the handler may keep.
    /// </summary>
    public event VideoSinkSampleDecodedDelegate OnVideoSinkDecodedSample;

    /// <summary>
    /// Raised for each decoded picture, as BGR in a buffer the sink re-uses, so nothing frame sized is
    /// allocated per picture. The <see cref="RawImage.Sample"/> pointer is only valid during the handler.
    /// </summary>
    public event VideoSinkSampleDecodedFasterDelegate OnVideoSinkDecodedSampleFaster;

    /// <summary>
    /// Raised when the decoder needs a key frame to recover: the stream was joined after its key frame,
    /// or a frame was lost or damaged. A WebRTC receiver answers it with an RTCP PLI to the sender.
    /// Raised at most once every <see cref="KEY_FRAME_REQUEST_INTERVAL_MS"/> while the need lasts.
    /// </summary>
    public event Action OnKeyFrameRequired;

    /// <summary>Creates a sink.</summary>
    public VP9NetVideoEndPoint()
    {
        _formatManager = new MediaFormatManager<VideoFormat>(SupportedFormats);
    }

    /// <summary>True when the last frame did not decode, see <see cref="VP9Codec.KeyFrameRequired"/>.</summary>
    public bool KeyFrameRequired => _codec.KeyFrameRequired;

    /// <inheritdoc/>
    public List<VideoFormat> GetVideoSinkFormats() => _formatManager.GetSourceFormats();

    /// <inheritdoc/>
    public void SetVideoSinkFormat(VideoFormat videoFormat) => _formatManager.SetSelectedFormat(videoFormat);

    /// <inheritdoc/>
    public void RestrictFormats(Func<VideoFormat, bool> filter) => _formatManager.RestrictFormats(filter);

    /// <summary>Not supported: the sink needs whole frames, which the RTP session assembles. Use <see cref="GotVideoFrame"/>.</summary>
    public void GotVideoRtp(IPEndPoint remoteEndPoint, uint ssrc, uint seqnum, uint timestamp, int payloadID, bool marker, byte[] payload) =>
        throw new NotSupportedException("The VP9 video end point needs whole frames rather than RTP packets; use GotVideoFrame.");

    /// <summary>Decodes one VP9 frame (or superframe) and raises the picture it shows.</summary>
    public void GotVideoFrame(IPEndPoint remoteEndPoint, uint timestamp, byte[] frame, VideoFormat format)
    {
        if (_isClosed || frame == null || frame.Length == 0)
        {
            return;
        }

        var arrayHandler = OnVideoSinkDecodedSample;
        var rawHandler = OnVideoSinkDecodedSampleFaster;

        if (rawHandler != null || arrayHandler == null)
        {
            // Decoded even with no subscriber, so a handler added later starts from current
            // reference frames instead of waiting for a key frame.
            foreach (var image in _codec.DecodeVideoFaster(frame, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.VP9))
            {
                rawHandler?.Invoke(image);
                arrayHandler?.Invoke(image.GetBuffer(), (uint)image.Width, (uint)image.Height, image.Stride, image.PixelFormat);
            }
        }
        else
        {
            foreach (var sample in _codec.DecodeVideo(frame, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.VP9))
            {
                arrayHandler(sample.Sample, sample.Width, sample.Height, sample.Sample.Length / (int)sample.Height, sample.PixelFormat);
            }
        }

        if (_codec.KeyFrameRequired)
        {
#if NETSTANDARD2_1
            long now = Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
#else
            long now = Environment.TickCount64;
#endif
            if (now - _lastKeyFrameRequest >= KEY_FRAME_REQUEST_INTERVAL_MS)
            {
                _lastKeyFrameRequest = now;
                OnKeyFrameRequired?.Invoke();
            }
        }
    }

    /// <inheritdoc/>
    public Task PauseVideoSink() => Task.CompletedTask;

    /// <inheritdoc/>
    public Task ResumeVideoSink() => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StartVideoSink() => Task.CompletedTask;

    /// <summary>Stops decoding and releases the decoder.</summary>
    public Task CloseVideoSink()
    {
        if (!_isClosed)
        {
            _isClosed = true;
            Dispose();
        }
        return Task.CompletedTask;
    }

    /// <summary>A <see cref="MediaEndPoints"/> with this sink as its video sink.</summary>
    public MediaEndPoints ToMediaEndPoints() => new MediaEndPoints { VideoSink = this };

    /// <inheritdoc/>
    public void Dispose()
    {
        _isClosed = true;
        _codec.Dispose();
    }
}
