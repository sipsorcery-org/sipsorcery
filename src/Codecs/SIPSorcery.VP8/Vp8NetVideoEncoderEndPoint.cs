//-----------------------------------------------------------------------------
// Filename: Vp8NetVideoEncoderEndPoint.cs
//
// Description: Implements a video source and sink for the VP8.Net video decoder.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 28 Jan 2021  Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;

namespace Vpx.Net
{
    public class Vp8NetVideoEncoderEndPoint : IVideoSource, IVideoSourceSpan, IVideoSink, IDisposable
    {
        private const int VIDEO_SAMPLING_RATE = 90000;
        private const int DEFAULT_FRAMES_PER_SECOND = 30;
        private const int VP8_FORMAT_ID = 96;

        private static ILogger logger = SIPSorcery.LogFactory.CreateLogger<Vp8NetVideoEncoderEndPoint>();

        public static readonly List<VideoFormat> SupportedFormats = new List<VideoFormat>
        {
            new VideoFormat(VideoCodecsEnum.VP8, VP8_FORMAT_ID, VIDEO_SAMPLING_RATE)
        };

        private MediaFormatManager<VideoFormat> _formatManager;
        private VP8Codec _vp8Codec;
        private bool _isClosed;

        /// <summary>
        /// This video source DOES NOT generate raw samples. Subscribe to the encoded samples event
        /// to get samples ready for passing to the RTP transport layer.
        /// </summary>
        [Obsolete("This video source only generates encoded samples. No raw video samples will be supplied to this event.")]
        public event RawVideoSampleDelegate OnVideoSourceRawSample { add { } remove { } }

        /// <summary>
        /// This event will be fired whenever a video sample is encoded and is ready to transmit to the remote party.
        /// </summary>
        public event EncodedSampleDelegate OnVideoSourceEncodedSample
        {
            add => _encodedSamples.OnVideoSourceEncodedSample += value;
            remove => _encodedSamples.OnVideoSourceEncodedSample -= value;
        }

        /// <summary>
        /// Fired, like <see cref="OnVideoSourceEncodedSample"/>, for every encoded frame, but with the frame in a buffer
        /// the end point re-uses for the next one rather than in a new array, so no array is allocated for each frame.
        /// The sample is only valid for the duration of the handler. Subscribing an RTP session's span based send,
        /// <c>OnVideoSourceEncodedSampleFaster += rtpSession.SendVideo</c>, sends each frame without copying it into an
        /// array first. If both events have subscribers, each frame is encoded once and raised on both.
        /// </summary>
        public event EncodedSampleFasterDelegate OnVideoSourceEncodedSampleFaster
        {
            add => _encodedSamples.OnVideoSourceEncodedSampleFaster += value;
            remove => _encodedSamples.OnVideoSourceEncodedSampleFaster -= value;
        }

        // Both encoded sample events, and the buffer frames are encoded into for the span event.
        private readonly EncodedVideoSampleEvents _encodedSamples = new EncodedVideoSampleEvents();

        /// <summary>
        /// This event is fired after the sink decodes a video frame from the remote party.
        /// </summary>
        public event VideoSinkSampleDecodedDelegate OnVideoSinkDecodedSample;

#pragma warning disable CS0067
        public event SourceErrorDelegate OnVideoSourceError;
        public event RawVideoSampleFasterDelegate OnVideoSourceRawSampleFaster;
        public event VideoSinkSampleDecodedFasterDelegate OnVideoSinkDecodedSampleFaster;
#pragma warning restore CS0067

        /// <summary>
        /// Creates a new video source that can encode and decode samples.
        /// </summary>
        public Vp8NetVideoEncoderEndPoint()
        {
            _formatManager = new MediaFormatManager<VideoFormat>(SupportedFormats);
            _vp8Codec = new VP8Codec();
        }

        /// <summary>
        /// Number of frames between forced keyframes (the GOP length). Defaults to the
        /// <see cref="VP8Codec"/> default. A short GOP bounds how long a packet-loss-induced
        /// decode error can persist: inter frames predict from the previous frame, so until a
        /// keyframe arrives a single lost RTP packet corrupts every subsequent frame. A receiver
        /// that asks for a keyframe (RTCP PLI or FIR) raises RTPSession.OnKeyFrameRequested, which
        /// VoIPMediaSession answers with <see cref="ForceKeyFrame"/>; an application sending
        /// through RTCPeerConnection calls it from that event. With a receiver that can't ask,
        /// the next scheduled keyframe is the only recovery point, so for high-motion sources
        /// sent over a lossy/bursty path a short interval (or 1, i.e. every frame a keyframe)
        /// is far more robust. Range [1, int.MaxValue].
        /// </summary>
        public int KeyframeIntervalFrames
        {
            get => _vp8Codec.KeyframeIntervalFrames;
            set => _vp8Codec.KeyframeIntervalFrames = value;
        }

        /// <summary>
        /// Target bitrate in kilobits per second, or 0 (the default) to choose it by frame size. See
        /// <see cref="VP8Codec.TargetBitrateKbps"/>.
        /// </summary>
        public int TargetBitrateKbps
        {
            get => _vp8Codec.TargetBitrateKbps;
            set => _vp8Codec.TargetBitrateKbps = value;
        }

        /// <summary>
        /// A fixed VP8 quantiser index, in the range [0, 127] (higher = smaller frames and lower quality), used for
        /// every frame in place of a target bitrate. Defaults to -1: the rate control chooses. See
        /// <see cref="VP8Codec.BaseQIndex"/>.
        /// </summary>
        public int BaseQIndex
        {
            get => _vp8Codec.BaseQIndex;
            set => _vp8Codec.BaseQIndex = value;
        }

        /// <summary>
        /// The frame rate to stamp frames at, or 0 (the default) to time them by their arrival. See
        /// <see cref="VP8Codec.FrameRate"/>.
        /// </summary>
        public int FrameRate
        {
            get => _vp8Codec.FrameRate;
            set => _vp8Codec.FrameRate = value;
        }

        /// <summary>
        /// Has no effect. See <see cref="VP8Codec.EnableIntraFallback"/>.
        /// </summary>
        [Obsolete("The encoder always considers intra prediction. This has no effect.")]
        public bool EnableIntraFallback { get; set; }

        /// <summary>
        /// True when the received picture is missing or damaged until the next key frame, so the sender should be asked
        /// for one. See <see cref="VP8Codec.KeyFrameRequired"/>.
        /// </summary>
        public bool KeyFrameRequired => _vp8Codec.KeyFrameRequired;

        public void RestrictFormats(Func<VideoFormat, bool> filter) => _formatManager.RestrictFormats(filter);
        public List<VideoFormat> GetVideoSourceFormats() => _formatManager.GetSourceFormats();
        public void SetVideoSourceFormat(VideoFormat videoFormat) => _formatManager.SetSelectedFormat(videoFormat);
        public List<VideoFormat> GetVideoSinkFormats() => _formatManager.GetSourceFormats();
        public void SetVideoSinkFormat(VideoFormat videoFormat) => _formatManager.SetSelectedFormat(videoFormat);

        public void ForceKeyFrame() => _vp8Codec.ForceKeyFrame();
        public void GotVideoRtp(IPEndPoint remoteEndPoint, uint ssrc, uint seqnum, uint timestamp, int payloadID, bool marker, byte[] payload) =>
            throw new ApplicationException("The VP8 Video End Point requires full video frames rather than individual RTP packets.");
        public bool HasEncodedVideoSubscribers() => _encodedSamples.HasSubscribers;
        public bool IsVideoSourcePaused() => false;
        public Task PauseVideo() => Task.CompletedTask;
        public Task ResumeVideo() => Task.CompletedTask;
        public Task StartVideo() => Task.CompletedTask;
        public Task CloseVideoSink() => Task.CompletedTask;
        public Task PauseVideoSink() => Task.CompletedTask;
        public Task ResumeVideoSink() => Task.CompletedTask;
        public Task StartVideoSink() => Task.CompletedTask;

        public MediaEndPoints ToMediaEndPoints()
        {
            return new MediaEndPoints
            {
                VideoSource = this,
                VideoSink = this
            };
        }

        public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat)
        {
            if (!_isClosed)
            {
                if (_encodedSamples.HasSpanSubscribers)
                {
                    // The span overload would read a null sample as an empty one, so it is refused here, as the array
                    // overload refuses it.
                    if (sample == null)
                    {
                        throw new ArgumentNullException(nameof(sample));
                    }

                    // The lambda takes what it needs from the state rather than capturing it, so it does not allocate.
                    _encodedSamples.EncodeAndRaise(GetDurationRtpUnits(durationMilliseconds),
                        (Codec: _vp8Codec, Width: width, Height: height, Sample: sample, PixelFormat: pixelFormat),
                        (frame, output) => frame.Codec.EncodeVideo(frame.Width, frame.Height, frame.Sample, frame.PixelFormat, VideoCodecsEnum.VP8, output) > 0);
                }
                else if (_encodedSamples.HasSubscribers)
                {
                    var encodedBuffer = _vp8Codec.EncodeVideo(width, height, sample, pixelFormat, VideoCodecsEnum.VP8);

                    if (encodedBuffer != null)
                    {
                        _encodedSamples.Raise(GetDurationRtpUnits(durationMilliseconds), encodedBuffer);
                    }
                }
            }
        }

        private static uint GetDurationRtpUnits(uint durationMilliseconds)
        {
            // Scale the duration straight to RTP clock units, as FFmpegVideoEndPoint does. Going via an integer frame
            // rate truncates twice (a 17 ms frame came out as 1551 units rather than 1530) and divides by zero for a
            // frame longer than a second.
            return (durationMilliseconds > 0) ?
                (uint)((ulong)VIDEO_SAMPLING_RATE * durationMilliseconds / 1000) :
                VIDEO_SAMPLING_RATE / DEFAULT_FRAMES_PER_SECOND;
        }

        public void GotVideoFrame(IPEndPoint remoteEndPoint, uint timestamp, byte[] frame, VideoFormat format)
        {
            if (!_isClosed)
            {
                foreach (var decoded in _vp8Codec.DecodeVideo(frame, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.VP8))
                {
                    // Each row is padded to a multiple of 4 bytes.
                    int stride = decoded.Sample.Length / (int)decoded.Height;
                    OnVideoSinkDecodedSample?.Invoke(decoded.Sample, decoded.Width, decoded.Height, stride, decoded.PixelFormat);
                }
            }
        }

        public Task CloseVideo()
        {
            if (!_isClosed)
            {
                _isClosed = true;
                Dispose();
            }

            return Task.CompletedTask;
        }

        public void Dispose()
        {
            _vp8Codec?.Dispose();
        }

        public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage)
        {
            throw new NotImplementedException();
        }
    }
}
