//-----------------------------------------------------------------------------
// Author(s):
// Aaron Clauson
// 
// History:
// 
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPReplacesParameterUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPReplacesParameterUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public void ParamsInUserPortionURITest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var replaces = SIPReplacesParameter.Parse(SIPEscape.SIPURIParameterUnescape("a48484fb-ac6e00aa%4010.0.0.12%3Bfrom-tag%3D11e7a0c7ec2ab74eo0%3Bto-tag%3D1313732478"));

            Assert.Equal("a48484fb-ac6e00aa@10.0.0.12", replaces.CallID);
            Assert.Equal("1313732478", replaces.ToTag);
            Assert.Equal("11e7a0c7ec2ab74eo0", replaces.FromTag);

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// A dialog is identified by its Call-ID and both tags, to-tag being the receiver's own (RFC 3891 section 3).
        /// </summary>
        [Theory]
        [InlineData("id1;to-tag=local;from-tag=remote", "local", "remote", true)]
        [InlineData("id1;from-tag=remote;to-tag=local", "local", "remote", true)]
        [InlineData("id1 ; to-tag=local ; from-tag=remote", "local", "remote", true)]
        [InlineData("id2;to-tag=local;from-tag=remote", "local", "remote", false)]
        [InlineData("id1;to-tag=wrong;from-tag=remote", "local", "remote", false)]
        [InlineData("id1;to-tag=local;from-tag=wrong", "local", "remote", false)]
        [InlineData("id1;to-tag=remote;from-tag=local", "local", "remote", false)]
        [InlineData("id1;to-tag=LOCAL;from-tag=remote", "local", "remote", false)]
        [InlineData("id1;to-tag=local;from-tag=0", "local", null, true)]
        [InlineData("id1;to-tag=local;from-tag=0", "local", "remote", false)]
        [InlineData("id1;to-tag=local;from-tag=", "local", null, false)]
        public void MatchesDialogueByCallIDAndTags(string replaces, string localTag, string remoteTag, bool expected)
        {
            var dialogue = new SIPDialogue { CallId = "id1", LocalTag = localTag, RemoteTag = remoteTag };

            Assert.Equal(expected, SIPReplacesParameter.Parse(replaces).IsMatch(dialogue));
            Assert.False(SIPReplacesParameter.Parse(replaces).IsMatch(null));
        }
    }
}
