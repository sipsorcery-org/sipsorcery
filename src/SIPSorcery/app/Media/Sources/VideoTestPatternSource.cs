//-----------------------------------------------------------------------------
// Filename: VideoTestPatternSource.cs
//
// Description: Implements a video test pattern source based on a static 
// I420 file.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Sep 2020	Aaron Clauson	Created, Dublin, Ireland.
// 05 Nov 2020  Aaron Clauson   Added video encoder parameter.
// 20 Sep 2026  Aaron Clauson   Raise OnVideoSourceRawSampleFaster for consumers that want the
//                              frame as a RawImage rather than a byte array.
// 17 Dec 2026  Aaron Clauson   Dispose waits for a frame being generated before disposing the
//                              encoder.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Media
{
    public class VideoTestPatternSource : IVideoSource, IDisposable
    {
        public const string TEST_PATTERN_RESOURCE_PATH = "SIPSorcery.media.testpattern.i420";
        public const int TEST_PATTERN_WIDTH = 640;
        public const int TEST_PATTERN_HEIGHT = 480;

        private const int VIDEO_SAMPLING_RATE = 90000;
        private const int MAXIMUM_FRAMES_PER_SECOND = 60;           // Note the Threading.Timer's maximum callback rate is approx 60/s so allowing higher has no effect.
        private const int DEFAULT_FRAMES_PER_SECOND = 30;
        private const int MINIMUM_FRAMES_PER_SECOND = 1;
        private const int STAMP_BOX_SIZE = 20;
        private const int STAMP_BOX_PADDING = 10;
        private const int TIMER_DISPOSE_WAIT_MILLISECONDS = 1000;

        public static readonly ILogger logger = LogFactory.CreateLogger<VideoTestPatternSource>();

        private int _frameSpacing;
        private byte[] _testI420Buffer;
        private Timer _sendTestPatternTimer;
        private bool _isStarted;
        private bool _isPaused;
        private bool _isClosed;
        private bool _isMaxFrameRate;
        private int _frameCount;
        private IVideoEncoder _videoEncoder;
        private MediaFormatManager<VideoFormat> _formatManager;

        /// <summary>
        /// Held while a frame is generated and encoded, and by <see cref="Dispose"/> while it disposes
        /// the encoder, so the encoder is never disposed part way through a frame.
        /// </summary>
        private readonly object _generateLock = new object();

        /// <summary>
        /// Unencoded test pattern samples.
        /// </summary>
        public event RawVideoSampleDelegate OnVideoSourceRawSample;

        /// <summary>
        /// Unencoded test pattern samples handed over as a <see cref="RawImage"/>, for consumers
        /// that would rather not take a byte array copy per frame.
        /// </summary>
        public event RawVideoSampleFasterDelegate OnVideoSourceRawSampleFaster;

        /// <summary>
        /// If a video encoder has been set then this event contains the encoded video
        /// samples.
        /// </summary>
        public event EncodedSampleDelegate OnVideoSourceEncodedSample;

        /// <summary>
        /// Raised when a frame can't be generated or encoded, for example because the encoder's native
        /// libraries aren't installed. The source keeps trying with the next frame.
        /// </summary>
        public event SourceErrorDelegate OnVideoSourceError;

        public VideoTestPatternSource(IVideoEncoder encoder)
        {
            if(encoder == null)
            {
                throw new ArgumentNullException(nameof(encoder), "A video encoder must be provided for the test pattern source.");
            }
            else
            {
                _videoEncoder = encoder;
                _formatManager = new MediaFormatManager<VideoFormat>(encoder.SupportedFormats);
            }

            var assem = typeof(VideoTestPatternSource).GetTypeInfo().Assembly;
            var testPatternStm = assem.GetManifestResourceStream(TEST_PATTERN_RESOURCE_PATH);

            if (testPatternStm == null)
            {
                OnVideoSourceError?.Invoke($"Test pattern embedded resource could not be found, {TEST_PATTERN_RESOURCE_PATH}.");
            }
            else
            {
                _testI420Buffer = new byte[TEST_PATTERN_WIDTH * TEST_PATTERN_HEIGHT * 3 / 2];
#if NET9_0_OR_GREATER
                testPatternStm.ReadExactly(_testI420Buffer, 0, _testI420Buffer.Length);
#else
                testPatternStm.Read(_testI420Buffer, 0, _testI420Buffer.Length);
#endif
                testPatternStm.Close();
                _sendTestPatternTimer = new Timer(GenerateTimedFrame, null, Timeout.Infinite, Timeout.Infinite);
                _frameSpacing = 1000 / DEFAULT_FRAMES_PER_SECOND;
            }
        }

        public void RestrictFormats(Func<VideoFormat, bool> filter) => _formatManager.RestrictFormats(filter);
        public List<VideoFormat> GetVideoSourceFormats() => _formatManager.GetSourceFormats();
        public void SetVideoSourceFormat(VideoFormat videoFormat) => _formatManager.SetSelectedFormat(videoFormat);
        public List<VideoFormat> GetVideoSinkFormats() => _formatManager.GetSourceFormats();
        public void SetVideoSinkFormat(VideoFormat videoFormat) => _formatManager.SetSelectedFormat(videoFormat);

        public void ForceKeyFrame() => _videoEncoder?.ForceKeyFrame();
        public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;
        
        public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat) =>
            throw new NotImplementedException("The test pattern video source does not offer any encoding services for external sources.");
        
        public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage) =>
            throw new NotImplementedException("The test pattern video source does not offer any encoding services for external sources.");

        public Task<bool> InitialiseVideoSourceDevice() =>
            throw new NotImplementedException("The test pattern video source does not use a device.");
        public bool IsVideoSourcePaused() => _isPaused;

        public void SetFrameRate(int framesPerSecond)
        {
            if (framesPerSecond < MINIMUM_FRAMES_PER_SECOND || framesPerSecond > MAXIMUM_FRAMES_PER_SECOND)
            {
                logger.LogWarning("{FramesPerSecond} fames per second not in the allowed range of {MinimumFramesPerSecond} to {MaximumFramesPerSecond}, ignoring.", framesPerSecond, MINIMUM_FRAMES_PER_SECOND, MAXIMUM_FRAMES_PER_SECOND);
            }
            else
            {
                _frameSpacing = 1000 / framesPerSecond;

                if (_isStarted)
                {
                    _sendTestPatternTimer.Change(0, _frameSpacing);
                }
            }
        }

        /// <summary>
        /// If this gets set the frames will be generated in a loop with no pause. Ideally this would
        /// only ever be done in load test scenarios.
        /// </summary>
        public void SetMaxFrameRate(bool isMaxFrameRate)
        {
            if (_isMaxFrameRate != isMaxFrameRate)
            {
                _isMaxFrameRate = isMaxFrameRate;

                if (_isStarted)
                {
                    if (_isMaxFrameRate)
                    {
                        _sendTestPatternTimer.Change(Timeout.Infinite, Timeout.Infinite);
                        GenerateMaxFrames();
                    }
                    else
                    {
                        _sendTestPatternTimer.Change(0, _frameSpacing);
                    }
                }
            }
        }

        public Task PauseVideo()
        {
            _isPaused = true;
            _sendTestPatternTimer.Change(Timeout.Infinite, Timeout.Infinite);
            return Task.CompletedTask;
        }

        public Task ResumeVideo()
        {
            _isPaused = false;
            _sendTestPatternTimer.Change(0, _frameSpacing);
            return Task.CompletedTask;
        }

        public Task StartVideo()
        {
            if (!_isStarted)
            {
                _isStarted = true;
                if (_isMaxFrameRate)
                {
                    GenerateMaxFrames();
                }
                else
                {
                    _sendTestPatternTimer.Change(0, _frameSpacing);
                }
            }
            return Task.CompletedTask;
        }

        public Task CloseVideo()
        {
            if (!_isClosed)
            {
                _isClosed = true;

                ManualResetEventSlim mre = new ManualResetEventSlim();
                _sendTestPatternTimer?.Dispose(mre.WaitHandle);
                return Task.Run(() => mre.Wait(TIMER_DISPOSE_WAIT_MILLISECONDS));
            }
            return Task.CompletedTask;
        }

        private void GenerateMaxFrames()
        {
            DateTime lastGenerateTime = DateTime.Now;

            while (!_isClosed && _isMaxFrameRate)
            {
                _frameSpacing = Convert.ToInt32(DateTime.Now.Subtract(lastGenerateTime).TotalMilliseconds);
                GenerateTestPattern(null);
                lastGenerateTime = DateTime.Now;
            }
        }

        /// <summary>
        /// The timer's callback. An exception on a timer thread would end the process, so it's logged and
        /// passed to the application with <see cref="OnVideoSourceError"/> instead.
        /// </summary>
        private void GenerateTimedFrame(object state)
        {
            try
            {
                GenerateTestPattern(state);
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "Exception generating a test pattern frame. {ErrorMessage}", excp.Message);
                OnVideoSourceError?.Invoke($"Exception generating a test pattern frame. {excp.Message}");
            }
        }

        private void GenerateTestPattern(object state)
        {
            lock (_generateLock)
            {
                if (!_isClosed && (OnVideoSourceRawSample != null || OnVideoSourceRawSampleFaster != null || OnVideoSourceEncodedSample != null))
                {
                    _frameCount++;

                    StampI420Buffer(_testI420Buffer, TEST_PATTERN_WIDTH, TEST_PATTERN_HEIGHT, _frameCount);

                    if (OnVideoSourceRawSample != null)
                    {
                        GenerateRawSample(TEST_PATTERN_WIDTH, TEST_PATTERN_HEIGHT, _testI420Buffer);
                    }

                    if (OnVideoSourceRawSampleFaster != null)
                    {
                        GenerateRawSampleFaster(TEST_PATTERN_WIDTH, TEST_PATTERN_HEIGHT, _testI420Buffer);
                    }

                    // A raw sample handler can dispose the source from this thread, since the lock is
                    // reentrant, so check again before the encoder is used.
                    if (!_isClosed && _videoEncoder != null && OnVideoSourceEncodedSample != null && !_formatManager.SelectedFormat.IsEmpty())
                    {
                        var encodedBuffer = _videoEncoder.EncodeVideo(TEST_PATTERN_WIDTH, TEST_PATTERN_HEIGHT, _testI420Buffer, VideoPixelFormatsEnum.I420, _formatManager.SelectedFormat.Codec);

                        if (encodedBuffer != null)
                        {
                            uint fps = (_frameSpacing > 0) ? 1000 / (uint)_frameSpacing : DEFAULT_FRAMES_PER_SECOND;
                            uint durationRtpTS = VIDEO_SAMPLING_RATE / fps;

                            OnVideoSourceEncodedSample?.Invoke(durationRtpTS, encodedBuffer);
                        }
                    }

                    if (_frameCount == int.MaxValue)
                    {
                        _frameCount = 0;
                    }
                }
            }
        }

        /// <summary>
        /// Consumers subscribing to the <seealso cref="OnVideoSourceRawSample"/> will most likely want bitmap samples.
        /// This method takes the I420 buffer for the test patten frame, converts it to BGR and fire the event.
        /// </summary>
        /// <param name="i420Buffer">The I420 buffer representing the test pattern.</param>
        private void GenerateRawSample(int width, int height, byte[] i420Buffer)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            var bgr = PixelConverter.I420toBGR(i420Buffer, width, height, out _);
#pragma warning restore CS0618 // Type or member is obsolete
            OnVideoSourceRawSample?.Invoke((uint)_frameSpacing, width, height, bgr, VideoPixelFormatsEnum.Bgr);
        }

        /// <summary>
        /// The <see cref="RawImage"/> counterpart to <seealso cref="GenerateRawSample"/>. Converts the
        /// I420 test pattern frame to BGR, the same format the byte array event supplies, and points a
        /// <see cref="RawImage"/> at it.
        /// </summary>
        /// <param name="i420Buffer">The I420 buffer representing the test pattern.</param>
        /// <remarks>
        /// The converted buffer is pinned only for the duration of the event, which is exactly how long
        /// <see cref="RawImage.Sample"/> is documented to be valid for. A handler that needs the frame
        /// after it returns must copy it, for example with <see cref="RawImage.GetBuffer"/>.
        /// </remarks>
        private void GenerateRawSampleFaster(int width, int height, byte[] i420Buffer)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            var bgr = PixelConverter.I420toBGR(i420Buffer, width, height, out int stride);
#pragma warning restore CS0618 // Type or member is obsolete

            if (bgr == null)
            {
                return;
            }

            var pinnedBgr = GCHandle.Alloc(bgr, GCHandleType.Pinned);

            try
            {
                OnVideoSourceRawSampleFaster?.Invoke((uint)_frameSpacing, new RawImage
                {
                    Width = width,
                    Height = height,
                    Stride = stride,
                    Sample = pinnedBgr.AddrOfPinnedObject(),
                    PixelFormat = VideoPixelFormatsEnum.Bgr
                });
            }
            finally
            {
                pinnedBgr.Free();
            }
        }

        /// <summary>
        /// TODO: Add something better for a dynamic stamp on an I420 buffer. This is useful to provide
        /// a visual indication to the receiver that the video stream has not stalled.
        /// </summary>
        public static void StampI420Buffer(byte[] i420Buffer, int width, int height, int frameNumber)
        {
            // Draws a varying grey scale square in the bottom right corner on the base I420 buffer.
            int startX = width - STAMP_BOX_SIZE - STAMP_BOX_PADDING;
            int startY = height - STAMP_BOX_SIZE - STAMP_BOX_PADDING;

            for (int y = startY; y < startY + STAMP_BOX_SIZE; y++)
            {
                for (int x = startX; x < startX + STAMP_BOX_SIZE; x++)
                {
                    i420Buffer[y * width + x] = (byte)(frameNumber % 255);
                }
            }
        }

        /// <summary>
        /// Stops the test pattern and disposes the video encoder. A frame already being generated
        /// on a timer thread is finished first, so this can block for up to one frame's encode.
        /// </summary>
        public void Dispose()
        {
            _isClosed = true;
            _sendTestPatternTimer?.Dispose();

            // A timer callback that got past its _isClosed check holds the lock until its encode
            // returns. A callback that takes the lock after this one sees _isClosed and does nothing.
            lock (_generateLock)
            {
                _videoEncoder?.Dispose();
            }
        }
    }
}
