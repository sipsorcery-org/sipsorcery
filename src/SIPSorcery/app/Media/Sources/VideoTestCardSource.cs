//-----------------------------------------------------------------------------
// Filename: VideoTestCardSource.cs
//
// Description: A video source that generates a test card a person can judge a
// stream by: colour bars, a grey ramp, a dial that steps once per frame, a
// clock to the millisecond and a frame counter. The same picture as the
// softphone's diagnostic test pattern. It can be given several encoders, one
// per codec, and encodes with the one for the codec that was negotiated, so a
// renegotiation can change the codec mid-call.
//
// Author(s):
// Claude Code
//
// History:
// 18 Dec 2026  Claude Code    Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Media
{
    /// <summary>
    /// A video source that generates a test card for a person to judge a stream by eye: colour bars,
    /// a grey ramp, a dial whose hand steps once per frame (a dropped frame shows as a skipped tick), a
    /// clock to the millisecond (compare the picture the far end receives with the sender's screen for
    /// the delay), a frame counter, and the codec the frame was sent in. Where
    /// <see cref="VideoTestPatternSource"/> stamps a small square onto a fixed image, this draws every
    /// frame, at any size.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The source can be given one encoder or several. Given several, typically one per codec such as
    /// VP8, VP9 and H264, it offers every format they support and encodes each frame with the encoder for
    /// the codec of the format set by <see cref="SetVideoSourceFormat"/>. When a renegotiation changes
    /// the codec the newly chosen encoder starts with a key frame.
    /// </para>
    /// <para>
    /// A timer tick that comes while the last frame is still being encoded, by an encoder slower than the
    /// frame rate, is skipped rather than queued, and the dial shows it. The duration sent with each frame
    /// follows the clock rather than the frame count, so skipped ticks and pauses don't leave the RTP
    /// timestamps behind the wall clock.
    /// </para>
    /// <para>
    /// The clock shows local time, as <see cref="DateTime.Now"/>, the clock RTCP sender reports are filled
    /// from.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var source = new VideoTestCardSource(new List&lt;IVideoEncoder&gt; { new VP8Codec(), new VP9Codec(), new H264Codec() });
    /// var track = new MediaStreamTrack(source.GetVideoSourceFormats(), MediaStreamStatusEnum.SendOnly);
    /// pc.addTrack(track);
    /// source.OnVideoSourceEncodedSample += pc.SendVideo;
    /// pc.OnVideoFormatsNegotiated += formats => source.SetVideoSourceFormat(formats.First());
    /// </code>
    /// </example>
    public class VideoTestCardSource : IVideoSource, IDisposable
    {
        /// <summary>The frame width when none is given.</summary>
        public const int DEFAULT_WIDTH = 640;

        /// <summary>The frame height when none is given.</summary>
        public const int DEFAULT_HEIGHT = 480;

        /// <summary>The smallest width or height the test card can be drawn at. Both must also be even.</summary>
        public const int MINIMUM_DIMENSION = VideoTestCard.MINIMUM_DIMENSION;

        public const int DEFAULT_FRAMES_PER_SECOND = 30;
        public const int MINIMUM_FRAMES_PER_SECOND = 1;
        public const int MAXIMUM_FRAMES_PER_SECOND = 60;            // The Threading.Timer's maximum callback rate is approx 60/s.

        private const int VIDEO_SAMPLING_RATE = 90000;
        private const int TIMER_DISPOSE_WAIT_MILLISECONDS = 1000;

        private static readonly ILogger logger = LogFactory.CreateLogger<VideoTestCardSource>();

        private readonly int _width;
        private readonly int _height;
        private readonly List<IVideoEncoder> _encoders;
        private readonly Dictionary<VideoCodecsEnum, IVideoEncoder> _encoderByCodec;
        private readonly MediaFormatManager<VideoFormat> _formatManager;
        private readonly byte[] _frame;
        private readonly Timer _timer;

        /// <summary>
        /// Held while a frame is generated and encoded, and by <see cref="Dispose"/> while it disposes
        /// the encoders, so an encoder is never disposed part way through a frame.
        /// </summary>
        private readonly object _generateLock = new object();

        private readonly Stopwatch _sinceFirstFrame = new Stopwatch();

        private VideoTestCard _card;
        private int _framesPerSecond = DEFAULT_FRAMES_PER_SECOND;
        private long _frameIndex;
        private long _rtpUnitsSent;
        private IVideoEncoder _lastEncoder;
        private bool _isStarted;
        private bool _isPaused;
        private volatile bool _isClosed;

        /// <summary>
        /// Unencoded test card frames, as BGR.
        /// </summary>
        public event RawVideoSampleDelegate OnVideoSourceRawSample;

        /// <summary>
        /// Unencoded test card frames as a BGR <see cref="RawImage"/>, for consumers that would rather
        /// not take a byte array copy per frame.
        /// </summary>
        public event RawVideoSampleFasterDelegate OnVideoSourceRawSampleFaster;

        /// <summary>
        /// The test card frames encoded in the codec of the format set by <see cref="SetVideoSourceFormat"/>.
        /// </summary>
        public event EncodedSampleDelegate OnVideoSourceEncodedSample;

        /// <summary>
        /// A frame could not be generated or encoded. Frames carry on being generated.
        /// </summary>
        public event SourceErrorDelegate OnVideoSourceError;

        /// <summary>
        /// Creates a test card source that encodes with one encoder.
        /// </summary>
        /// <param name="encoder">The encoder. The source offers the formats it supports and disposes it
        /// when the source is disposed.</param>
        /// <param name="width">The frame width: even, and at least <see cref="MINIMUM_DIMENSION"/>.</param>
        /// <param name="height">The frame height: even, and at least <see cref="MINIMUM_DIMENSION"/>.</param>
        public VideoTestCardSource(IVideoEncoder encoder, int width = DEFAULT_WIDTH, int height = DEFAULT_HEIGHT)
            : this(new[] { encoder ?? throw new ArgumentNullException(nameof(encoder), "A video encoder must be provided for the test card source.") },
                  width, height)
        { }

        /// <summary>
        /// Creates a test card source that can encode in any of several codecs, such as one encoder each
        /// for VP8, VP9 and H264. Each frame is encoded by the encoder for the codec of the format set by
        /// <see cref="SetVideoSourceFormat"/>, so the codec can change when a call is renegotiated.
        /// </summary>
        /// <param name="encoders">The encoders, in order of preference. The source offers the formats
        /// they support in that order. Where two support the same codec the first is used for it and the
        /// other's formats for that codec aren't offered. A format whose payload ID an earlier one already
        /// has, as VP8Codec's and H264Codec's do, is offered with a free dynamic ID instead. The source
        /// disposes the encoders when it is disposed.</param>
        /// <param name="width">The frame width: even, and at least <see cref="MINIMUM_DIMENSION"/>.</param>
        /// <param name="height">The frame height: even, and at least <see cref="MINIMUM_DIMENSION"/>.</param>
        public VideoTestCardSource(IEnumerable<IVideoEncoder> encoders, int width = DEFAULT_WIDTH, int height = DEFAULT_HEIGHT)
        {
            if (encoders == null)
            {
                throw new ArgumentNullException(nameof(encoders), "The video encoders must be provided for the test card source.");
            }

            _encoders = encoders.ToList();
            if (_encoders.Count == 0)
            {
                throw new ArgumentException("At least one video encoder must be provided for the test card source.", nameof(encoders));
            }
            else if (_encoders.Any(x => x == null))
            {
                throw new ArgumentException("The list of video encoders for the test card source contained a null entry.", nameof(encoders));
            }

            VideoTestCard.CheckDimension(width, nameof(width));
            VideoTestCard.CheckDimension(height, nameof(height));

            _encoders = _encoders.Distinct().ToList();
            _width = width;
            _height = height;
            _encoderByCodec = new Dictionary<VideoCodecsEnum, IVideoEncoder>();
            _formatManager = new MediaFormatManager<VideoFormat>(CombineFormats(_encoders, _encoderByCodec));
            _card = new VideoTestCard(width, height, _framesPerSecond);
            _frame = new byte[_card.I420Size];
            _timer = new Timer(_ => GenerateFrame(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>The frame width.</summary>
        public int Width => _width;

        /// <summary>The frame height.</summary>
        public int Height => _height;

        /// <summary>The frame rate set by <see cref="SetFrameRate"/>.</summary>
        public int FramesPerSecond => _framesPerSecond;

        public void RestrictFormats(Func<VideoFormat, bool> filter) => _formatManager.RestrictFormats(filter);
        public List<VideoFormat> GetVideoSourceFormats() => _formatManager.GetSourceFormats();
        public void SetVideoSourceFormat(VideoFormat videoFormat) => _formatManager.SetSelectedFormat(videoFormat);

        public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;
        public bool IsVideoSourcePaused() => _isPaused;

        /// <summary>
        /// Asks the encoder for the selected codec, or before one is selected every encoder, to make
        /// the next frame a key frame.
        /// </summary>
        public void ForceKeyFrame()
        {
            if (TryGetSelectedEncoder(out var encoder))
            {
                encoder.ForceKeyFrame();
            }
            else
            {
                foreach (var each in _encoders)
                {
                    each.ForceKeyFrame();
                }
            }
        }

        public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat) =>
            throw new NotSupportedException("The test card video source does not offer any encoding services for external sources.");

        public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage) =>
            throw new NotSupportedException("The test card video source does not offer any encoding services for external sources.");

        /// <summary>
        /// Sets the frame rate, from <see cref="MINIMUM_FRAMES_PER_SECOND"/> to
        /// <see cref="MAXIMUM_FRAMES_PER_SECOND"/>. A rate outside that is ignored. The dial has a tick
        /// for each frame of a second.
        /// </summary>
        public void SetFrameRate(int framesPerSecond)
        {
            if (framesPerSecond < MINIMUM_FRAMES_PER_SECOND || framesPerSecond > MAXIMUM_FRAMES_PER_SECOND)
            {
                logger.LogWarning("{FramesPerSecond} frames per second not in the allowed range of {MinimumFramesPerSecond} to {MaximumFramesPerSecond}, ignoring.",
                    framesPerSecond, MINIMUM_FRAMES_PER_SECOND, MAXIMUM_FRAMES_PER_SECOND);
                return;
            }

            lock (_generateLock)
            {
                if (framesPerSecond == _framesPerSecond)
                {
                    return;
                }

                _framesPerSecond = framesPerSecond;
                _card = new VideoTestCard(_width, _height, framesPerSecond);
            }

            if (_isStarted && !_isPaused)
            {
                ChangeTimer(0);
            }
        }

        public Task StartVideo()
        {
            if (!_isStarted && !_isClosed)
            {
                _isStarted = true;
                if (!_isPaused)
                {
                    ChangeTimer(0);
                }
            }
            return Task.CompletedTask;
        }

        public Task PauseVideo()
        {
            _isPaused = true;
            ChangeTimer(Timeout.Infinite);
            return Task.CompletedTask;
        }

        public Task ResumeVideo()
        {
            _isPaused = false;
            if (_isStarted)
            {
                ChangeTimer(0);
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// Stops generating frames. The encoders are disposed by <see cref="Dispose"/>.
        /// </summary>
        public Task CloseVideo()
        {
            if (!_isClosed)
            {
                _isClosed = true;

                var timerDisposed = new ManualResetEventSlim();
                _timer.Dispose(timerDisposed.WaitHandle);
                return Task.Run(() =>
                {
                    timerDisposed.Wait(TIMER_DISPOSE_WAIT_MILLISECONDS);
                    timerDisposed.Dispose();
                });
            }
            return Task.CompletedTask;
        }

        /// <summary>
        /// Stops the test card and disposes the encoders. A frame already being generated on a timer
        /// thread is finished first, so this can block for up to one frame's encode.
        /// </summary>
        public void Dispose()
        {
            _isClosed = true;
            _timer.Dispose();

            // A timer callback that got past its _isClosed check holds the lock until its encode
            // returns. A callback that takes the lock after this one sees _isClosed and does nothing.
            lock (_generateLock)
            {
                foreach (var encoder in _encoders)
                {
                    try
                    {
                        encoder.Dispose();
                    }
                    catch (Exception excp)
                    {
                        logger.LogWarning(excp, "Exception disposing a video encoder of the test card source. {ErrorMessage}", excp.Message);
                    }
                }
            }
        }

        /// <summary>
        /// Draws, raises and encodes the next frame. Called by the timer once a frame period; internal
        /// so tests can generate frames without waiting on it.
        /// </summary>
        /// <remarks>
        /// A tick that comes while the last frame is still being encoded, by an encoder slower than the
        /// frame rate, is skipped rather than queued behind it: queued ticks would hold thread pool
        /// threads and then send their frames in a burst. The dial shows the skipped frame.
        /// </remarks>
        internal void GenerateFrame()
        {
            if (!Monitor.TryEnter(_generateLock))
            {
                return;
            }

            try
            {
                if (_isClosed || (OnVideoSourceRawSample == null && OnVideoSourceRawSampleFaster == null && OnVideoSourceEncodedSample == null))
                {
                    return;
                }

                try
                {
                    bool hasEncoder = TryGetSelectedEncoder(out var encoder);
                    VideoFormat format = _formatManager.SelectedFormat;

                    _card.Draw(_frame, _frameIndex, DateTime.Now, format.IsEmpty() ? null : format.FormatName);
                    _frameIndex++;

                    uint durationRtpUnits = NextFrameDuration();
                    uint durationMilliseconds = Math.Max(1u, (uint)Math.Round(durationRtpUnits * 1000.0 / VIDEO_SAMPLING_RATE));

                    if (OnVideoSourceRawSample != null || OnVideoSourceRawSampleFaster != null)
                    {
                        RaiseRawSample(durationMilliseconds);
                    }

                    // A raw sample handler can dispose the source from this thread, since the lock is
                    // reentrant, so check again before the encoder is used.
                    if (!_isClosed && hasEncoder && OnVideoSourceEncodedSample != null)
                    {
                        // An encoder that hasn't been sending, or was sending before a renegotiation
                        // chose another codec, has nothing the far end can decode from: start it with a
                        // key frame.
                        if (encoder != _lastEncoder)
                        {
                            encoder.ForceKeyFrame();
                            _lastEncoder = encoder;
                        }

                        var encoded = encoder.EncodeVideo(_width, _height, _frame, VideoPixelFormatsEnum.I420, format.Codec);
                        if (encoded != null && encoded.Length > 0)
                        {
                            OnVideoSourceEncodedSample?.Invoke(durationRtpUnits, encoded);
                        }
                    }
                }
                catch (Exception excp)
                {
                    // On a timer thread an exception would end the process: report it instead.
                    logger.LogWarning(excp, "Exception generating a test card frame. {ErrorMessage}", excp.Message);
                    OnVideoSourceError?.Invoke($"Exception generating a test card frame. {excp.Message}");
                }
            }
            finally
            {
                Monitor.Exit(_generateLock);
            }
        }

        /// <summary>
        /// The duration to send with this frame, in RTP units: the time from this frame to the one
        /// expected a frame period after it. It's measured against a clock rather than counted in
        /// frames, so skipped ticks, a late timer and a pause don't leave the RTP clock behind the wall
        /// clock.
        /// </summary>
        private uint NextFrameDuration()
        {
            long period = VIDEO_SAMPLING_RATE / _framesPerSecond;

            if (!_sinceFirstFrame.IsRunning)
            {
                _sinceFirstFrame.Start();
                _rtpUnitsSent = period;
                return (uint)period;
            }

            long due = (long)(_sinceFirstFrame.Elapsed.TotalSeconds * VIDEO_SAMPLING_RATE) + period;
            long duration = Math.Max(1, due - _rtpUnitsSent);
            _rtpUnitsSent += duration;
            return (uint)Math.Min(duration, uint.MaxValue);
        }

        /// <summary>
        /// Converts the frame to BGR, the format <see cref="VideoTestPatternSource"/> raises too, and raises
        /// the raw sample events.
        /// </summary>
        /// <remarks>
        /// The converted buffer is pinned only for the duration of the <see cref="OnVideoSourceRawSampleFaster"/>
        /// event, which is exactly how long <see cref="RawImage.Sample"/> is documented to be valid for. A handler
        /// that needs the frame after it returns must copy it, for example with <see cref="RawImage.GetBuffer"/>.
        /// </remarks>
        private void RaiseRawSample(uint durationMilliseconds)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            var bgr = PixelConverter.I420toBGR(_frame, _width, _height, out int stride);
#pragma warning restore CS0618 // Type or member is obsolete

            if (bgr == null)
            {
                return;
            }

            OnVideoSourceRawSample?.Invoke(durationMilliseconds, _width, _height, bgr, VideoPixelFormatsEnum.Bgr);

            if (OnVideoSourceRawSampleFaster != null)
            {
                var pinnedBgr = GCHandle.Alloc(bgr, GCHandleType.Pinned);
                try
                {
                    OnVideoSourceRawSampleFaster?.Invoke(durationMilliseconds, new RawImage
                    {
                        Width = _width,
                        Height = _height,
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
        }

        private bool TryGetSelectedEncoder(out IVideoEncoder encoder)
        {
            var format = _formatManager.SelectedFormat;
            encoder = null;
            return !format.IsEmpty() && _encoderByCodec.TryGetValue(format.Codec, out encoder);
        }

        /// <summary>Starts the timer due now, a frame period apart, or stops it.</summary>
        private void ChangeTimer(int dueMilliseconds)
        {
            if (_isClosed)
            {
                return;
            }

            try
            {
                if (dueMilliseconds == Timeout.Infinite)
                {
                    _timer.Change(Timeout.Infinite, Timeout.Infinite);
                }
                else
                {
                    _timer.Change(dueMilliseconds, 1000 / _framesPerSecond);
                }
            }
            catch (ObjectDisposedException)
            {
                // Closed by another thread in the meantime.
            }
        }

        /// <summary>
        /// The formats a set of encoders can be offered with, and the encoder for each codec. Each codec
        /// goes to the first encoder that supports it, and each format keeps its payload ID unless an
        /// earlier format has it, when it takes the lowest dynamic ID no encoder asked for.
        /// </summary>
        private static List<VideoFormat> CombineFormats(List<IVideoEncoder> encoders, Dictionary<VideoCodecsEnum, IVideoEncoder> encoderByCodec)
        {
            var formats = new List<VideoFormat>();
            var usedIDs = new HashSet<int>();
            var askedForIDs = new HashSet<int>(encoders
                .SelectMany(x => x.SupportedFormats ?? new List<VideoFormat>())
                .Select(x => x.FormatID));

            foreach (var encoder in encoders)
            {
                var codecs = new HashSet<VideoCodecsEnum>();

                foreach (var supported in encoder.SupportedFormats ?? new List<VideoFormat>())
                {
                    if (supported.IsEmpty() || encoderByCodec.ContainsKey(supported.Codec))
                    {
                        continue;
                    }

                    var format = supported;
                    if (usedIDs.Contains(format.FormatID))
                    {
                        int freeID = FreeDynamicID(usedIDs, askedForIDs);
                        if (freeID < 0)
                        {
                            logger.LogWarning("No dynamic payload ID left for the test card source's {Codec} format, it won't be offered.", format.FormatName);
                            continue;
                        }

                        logger.LogDebug("Test card source offering {Codec} with payload ID {FreeID}, as {FormatID} is already offered.",
                            format.FormatName, freeID, format.FormatID);
                        format.FormatID = freeID;
                    }

                    usedIDs.Add(format.FormatID);
                    formats.Add(format);
                    codecs.Add(format.Codec);
                }

                foreach (var codec in codecs)
                {
                    encoderByCodec[codec] = encoder;
                }
            }

            return formats;
        }

        /// <summary>
        /// The lowest dynamic payload ID that isn't used, preferring one no encoder asked for, or -1 if
        /// they're all used.
        /// </summary>
        private static int FreeDynamicID(HashSet<int> usedIDs, HashSet<int> askedForIDs)
        {
            for (int id = VideoFormat.DYNAMIC_ID_MIN; id <= VideoFormat.DYNAMIC_ID_MAX; id++)
            {
                if (!usedIDs.Contains(id) && !askedForIDs.Contains(id))
                {
                    return id;
                }
            }

            for (int id = VideoFormat.DYNAMIC_ID_MIN; id <= VideoFormat.DYNAMIC_ID_MAX; id++)
            {
                if (!usedIDs.Contains(id))
                {
                    return id;
                }
            }

            return -1;
        }
    }
}
