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
using System.Collections.Generic;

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
    }
}
