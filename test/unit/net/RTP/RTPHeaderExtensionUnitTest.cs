using System;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using Xunit;

namespace SIPSorcery.UnitTests.Net
{
    [Trait("Category", "unit")]
    public class RTPHeaderExtensionUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public RTPHeaderExtensionUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public void RTPHeaderExtensionAbsSendTime()
        {
            // Ads Send Time extension use always DateTimeOffset.Now for data
            // So to test Marshalling we use
            //  - the static method AbsSendTime() used by AbsSendTimeExtension.Marshal()
            //  - and a specific DateTimeOffset value

            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());
            
            var extensionId = 2; // Id / Extmap of the extension

            var time = new DateTimeOffset(2024, 2, 11, 14, 51, 02, 999, new TimeSpan(-5, 0, 0));
            var bytes = AbsSendTimeExtension.AbsSendTime(extensionId, AbsSendTimeExtension.RTP_HEADER_EXTENSION_SIZE, time);

            Assert.Equal(0x22, bytes[0]); // 2 for Extension ID and 2 for Length (AbsSendTimeExtension.RTP_HEADER_EXTENSION_SIZE - 1)
            Assert.Equal(155,  bytes[1]);
            Assert.Equal(254,  bytes[2]);
            Assert.Equal(249,  bytes[3]);


        }

        [Fact]
        public void RTPHeaderExtensionAudioLevel()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var extensionId = 2; // Id / Extmap of the extension
            var extension = new AudioLevelExtension(extensionId);

            // Create an audio Level
            var audioLevel = new AudioLevelExtension.AudioLevel()
            { 
                Voice = false,
                Level = 80 // "01010000" in bytes representation
            };
            extension.Set(audioLevel);

            // Marshal
            var bytesMarshalled = extension.Marshal();

            Assert.Equal(0x20, bytesMarshalled[0]); // 2 for Extension ID and 0 for Length (AudioLevelExtension.RTP_HEADER_EXTENSION_SIZE - 1)
            Assert.Equal(Convert.ToByte("01010000", 2), bytesMarshalled[1]);

            // Unmarshal with another extension, as a remote track has, so the level can only come from the bytes.
            var receiving = new AudioLevelExtension(extensionId);
            var audioLevelFromBytes = (AudioLevelExtension.AudioLevel)receiving.Unmarshal(null, new byte[] { bytesMarshalled[1] });
            Assert.Equal(audioLevel.Voice, audioLevelFromBytes.Voice);
            Assert.Equal(audioLevel.Level, audioLevelFromBytes.Level);

            var loudVoice = (AudioLevelExtension.AudioLevel)receiving.Unmarshal(null, new byte[] { 0x80 | 3 });
            Assert.True(loudVoice.Voice);
            Assert.Equal(3, loudVoice.Level);

            // Each packet gets its own level, and reading one doesn't change the level an extension sends.
            Assert.Equal(80, audioLevelFromBytes.Level);
            Assert.Equal(bytesMarshalled, extension.Marshal());
            extension.Unmarshal(null, new byte[] { 0x80 | 3 });
            Assert.Equal(bytesMarshalled, extension.Marshal());
        }

        [Fact]
        public void RTPHeaderExtensionAudioLevelWrongLengthIsNull()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var extension = new AudioLevelExtension(2);

            Assert.Null(extension.Unmarshal(null, null));
            Assert.Null(extension.Unmarshal(null, new byte[0]));
            Assert.Null(extension.Unmarshal(null, new byte[] { 0x80, 0x01 }));
        }

        [Fact]
        public void RTPHeaderExtensionCVO()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var extensionId = 2; // Id / Extmap of the extension
            var extension = new CVOExtension(extensionId);

            // Create an CVO
            var cvo = new CVOExtension.CVO()
            {
                CameraBackFacing = true,
                HorizontalFlip = false,
                VideoRotation = CVOExtension.VideoRotation.CW_90
            };
            extension.Set(cvo);

            // Marshal
            var bytesMarshalled = extension.Marshal();
            Assert.Equal(0x20, bytesMarshalled[0]); // 2 for Extension ID and 0 for Length (CVOExtension.RTP_HEADER_EXTENSION_SIZE - 1)

            // Unmarshal
            var cvoFromBytes = (CVOExtension.CVO) extension.Unmarshal(null, new byte[] { bytesMarshalled[1] });
            Assert.Equal(cvo.CameraBackFacing, cvoFromBytes.CameraBackFacing);
            Assert.Equal(cvo.HorizontalFlip, cvoFromBytes.HorizontalFlip);
            Assert.Equal(cvo.VideoRotation, cvoFromBytes.VideoRotation);
        }
    }
}
