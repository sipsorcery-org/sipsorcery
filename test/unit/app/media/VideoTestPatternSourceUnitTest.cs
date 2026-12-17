//-----------------------------------------------------------------------------
// Filename: VideoTestPatternSourceUnitTest.cs
//
// Description: Unit test for the VideoTestPatternSource class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Sep 2020	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Microsoft.Extensions.Logging;
using Xunit;
using SIPSorcery.Media;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class VideoTestPatternSourceUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public VideoTestPatternSourceUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private class DummyVideoEncoder : IVideoEncoder
        {
            public List<VideoFormat> SupportedFormats { get; } = new List<VideoFormat>
            {
                new VideoFormat(VideoCodecsEnum.VP8, 96)
            };

            public IEnumerable<VideoSample> DecodeVideo(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
            {
                throw new System.NotImplementedException();
            }

            public IEnumerable<RawImage> DecodeVideoFaster(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
            {
                throw new System.NotImplementedException();
            }

            public void Dispose()
            {
                throw new System.NotImplementedException();
            }

            public byte[] EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
            {
                throw new System.NotImplementedException();
            }

            public byte[] EncodeVideoFaster(RawImage rawImage, VideoCodecsEnum codec)
            {
                throw new System.NotImplementedException();
            }

            public void ForceKeyFrame()
            {
                throw new System.NotImplementedException();
            }
        }

        /// <summary>
        /// Checks that the VideoTestPatternSource class can be instantiated. The constructor creates a
        /// bitmap from an embedded resource so the unit test checks that works correctly.
        /// </summary>
        [Fact]
        public void CanInstantiateUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            VideoTestPatternSource testPatternSource = new VideoTestPatternSource(new DummyVideoEncoder ());

            Assert.NotNull(testPatternSource);
        }

        /// <summary>
        /// An encoder that records being asked to encode after it was disposed, rather than throwing
        /// on a timer thread and ending the test run.
        /// </summary>
        private class DisposeTrackingVideoEncoder : IVideoEncoder
        {
            private volatile bool _isDisposed;
            private volatile bool _encodedAfterDispose;

            public bool IsDisposed => _isDisposed;
            public bool EncodedAfterDispose => _encodedAfterDispose;

            public List<VideoFormat> SupportedFormats { get; } = new List<VideoFormat>
            {
                new VideoFormat(VideoCodecsEnum.VP8, 96)
            };

            public byte[] EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
            {
                if (_isDisposed)
                {
                    _encodedAfterDispose = true;
                    return null;
                }

                return new byte[1];
            }

            public void Dispose() => _isDisposed = true;

            public void ForceKeyFrame() { }

            public byte[] EncodeVideoFaster(RawImage rawImage, VideoCodecsEnum codec) => throw new NotImplementedException();
            public IEnumerable<VideoSample> DecodeVideo(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) => throw new NotImplementedException();
            public IEnumerable<RawImage> DecodeVideoFaster(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) => throw new NotImplementedException();
        }

        /// <summary>
        /// Checks that disposing the source while a frame is being generated waits for that frame to
        /// be encoded, rather than disposing the encoder before the frame reaches it.
        /// </summary>
        [Fact]
        public async Task DisposeWaitsForFrameInProgress()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new DisposeTrackingVideoEncoder();
            var source = new VideoTestPatternSource(encoder);
            source.SetVideoSourceFormat(encoder.SupportedFormats[0]);

            using var frameStarted = new ManualResetEventSlim();
            using var disposeCalled = new ManualResetEventSlim();
            using var heldFrameReturned = new ManualResetEventSlim();
            int framesHeld = 0;

            // The raw sample is raised before the frame is encoded, so holding the first one keeps a
            // frame part way through while Dispose is called.
            source.OnVideoSourceRawSample += (duration, width, height, sample, pixelFormat) =>
            {
                if (Interlocked.Increment(ref framesHeld) == 1)
                {
                    frameStarted.Set();
                    disposeCalled.Wait(TimeSpan.FromSeconds(5));

                    // Long enough for a Dispose that does not wait for this frame to dispose the encoder.
                    Thread.Sleep(250);
                    heldFrameReturned.Set();
                }
            };
            source.OnVideoSourceEncodedSample += (duration, sample) => { };

            try
            {
                await source.StartVideo();
                Assert.True(frameStarted.Wait(TimeSpan.FromSeconds(5)), "No frame was generated.");

                var disposeTask = Task.Run(() =>
                {
                    disposeCalled.Set();
                    source.Dispose();
                    return heldFrameReturned.IsSet;
                });

                Assert.Same(disposeTask, await Task.WhenAny(disposeTask, Task.Delay(TimeSpan.FromSeconds(5))));
                Assert.True(await disposeTask, "Dispose returned while a frame was still being generated.");

                // Give the held frame, and any timer callback queued before Dispose, time to reach the encoder.
                Assert.True(heldFrameReturned.Wait(TimeSpan.FromSeconds(5)));
                await Task.Delay(100);

                Assert.True(encoder.IsDisposed);
                Assert.False(encoder.EncodedAfterDispose, "The encoder was used after it was disposed.");
            }
            finally
            {
                // Stops the timer and lets a held frame finish before the events are disposed, also
                // when an assertion failed early. Disposing the source a second time is harmless.
                disposeCalled.Set();
                source.Dispose();
            }
        }
    }
}
