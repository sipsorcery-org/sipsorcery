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
        /// An encoder that fails, as the FFmpeg one does without its libraries, is reported to the
        /// application. Unhandled on the timer's thread, the exception would end the process.
        /// </summary>
        [Fact]
        public async Task ReportsAnEncoderError()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new DummyVideoEncoder();
            var source = new VideoTestPatternSource(encoder);
            source.SetVideoSourceFormat(encoder.SupportedFormats[0]);

            var reported = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            source.OnVideoSourceError += message => reported.TrySetResult(message);
            source.OnVideoSourceEncodedSample += (duration, sample) => { };

            await source.StartVideo();
            var first = await Task.WhenAny(reported.Task, Task.Delay(TimeSpan.FromSeconds(30)));
            await source.CloseVideo();

            Assert.Same(reported.Task, first);
            Assert.Contains("Exception generating a test pattern frame.", await reported.Task);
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

            // Declared before the source so they are disposed after it: disposing the source stops the
            // timer and waits for a held frame, so no handler is still using them.
            using var frameStarted = new ManualResetEventSlim();
            using var disposeCalled = new ManualResetEventSlim();
            using var heldFrameReturned = new ManualResetEventSlim();
            int framesHeld = 0;

            using var source = new VideoTestPatternSource(encoder);
            source.SetVideoSourceFormat(encoder.SupportedFormats[0]);

            // The raw sample is raised before the frame is encoded, so holding the first one keeps a
            // frame part way through while Dispose is called.
            source.OnVideoSourceRawSample += (duration, width, height, sample, pixelFormat) =>
            {
                if (Interlocked.Increment(ref framesHeld) == 1)
                {
                    frameStarted.Set();
                    disposeCalled.Wait(TimeSpan.FromSeconds(30));

                    // Long enough for a Dispose that does not wait for this frame to dispose the encoder.
                    Thread.Sleep(250);
                    heldFrameReturned.Set();
                }
            };
            source.OnVideoSourceEncodedSample += (duration, sample) => { };

            await source.StartVideo();
            Assert.True(frameStarted.Wait(TimeSpan.FromSeconds(30)), "No frame was generated.");

            // A thread of its own rather than Task.Run: in a full parallel test run the thread pool
            // can leave a queued work item waiting for seconds.
            bool heldFrameDoneWhenDisposeReturned = false;
            var disposeThread = new Thread(() =>
            {
                disposeCalled.Set();
                source.Dispose();
                heldFrameDoneWhenDisposeReturned = heldFrameReturned.IsSet;
            });
            disposeThread.IsBackground = true;
            disposeThread.Start();

            Assert.True(disposeThread.Join(TimeSpan.FromSeconds(30)), "Dispose did not return.");
            Assert.True(heldFrameDoneWhenDisposeReturned, "Dispose returned while a frame was still being generated.");

            // Give any timer callback queued before Dispose time to reach the encoder.
            await Task.Delay(100);

            Assert.True(encoder.IsDisposed);
            Assert.False(encoder.EncodedAfterDispose, "The encoder was used after it was disposed.");
        }
    }
}
