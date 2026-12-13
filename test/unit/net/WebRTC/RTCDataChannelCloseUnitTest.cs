//-----------------------------------------------------------------------------
// Filename: RTCDataChannelCloseUnitTest.cs
//
// Description: Tests for closing a data channel, by the application or with its
// SCTP transport (W3C WebRTC sections 6.2 and 6.2.5).
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 13 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCDataChannelCloseUnitTest
    {
        private readonly ILogger logger;

        public RTCDataChannelCloseUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Closing a channel twice raises one close event: once it's closed there's nothing to do (W3C WebRTC
        /// section 6.2, close()).
        /// </summary>
        [Fact]
        public void CloseTwiceRaisesOneCloseEvent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var dc = new RTCDataChannel(null) { label = "dc1" };
            int closes = 0;
            dc.onclose += () => closes++;

            dc.close();
            dc.close();

            Assert.Equal(RTCDataChannelState.closed, dc.readyState);
            Assert.Equal(1, closes);
        }

        /// <summary>
        /// A channel whose SCTP transport closed with an error gets an error event and then a close event (W3C
        /// WebRTC section 6.2.5).
        /// </summary>
        [Fact]
        public void AnnounceClosedWithAnErrorRaisesErrorThenClose()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var dc = new RTCDataChannel(null) { label = "dc1", IsOpened = true, readyState = RTCDataChannelState.open };
            var events = new List<string>();
            dc.onerror += (error) => events.Add($"error {error}");
            dc.onclose += () => events.Add("close");

            dc.AnnounceClosed("sctp-failure: test");

            Assert.Equal(new[] { "error sctp-failure: test", "close" }, events);
            Assert.Equal(RTCDataChannelState.closed, dc.readyState);
            Assert.False(dc.IsOpened);
            Assert.Equal("sctp-failure: test", dc.Error);
        }

        /// <summary>
        /// A channel whose SCTP transport closed without an error gets only a close event.
        /// </summary>
        [Fact]
        public void AnnounceClosedWithoutAnErrorRaisesOnlyClose()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var dc = new RTCDataChannel(null) { label = "dc1" };
            var events = new List<string>();
            dc.onerror += (error) => events.Add($"error {error}");
            dc.onclose += () => events.Add("close");

            dc.AnnounceClosed(null);

            Assert.Equal(new[] { "close" }, events);
            Assert.Equal(RTCDataChannelState.closed, dc.readyState);
        }

        /// <summary>
        /// A channel already closed, as by the application before the peer connection closes its SCTP transport, is
        /// left as it is when the transport closes (W3C WebRTC section 6.2.5, step 2).
        /// </summary>
        [Fact]
        public void AnnounceClosedAfterCloseDoesNothing()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var dc = new RTCDataChannel(null) { label = "dc1" };
            var events = new List<string>();
            dc.close();
            dc.onerror += (error) => events.Add($"error {error}");
            dc.onclose += () => events.Add("close");

            dc.AnnounceClosed("sctp-failure: test");

            Assert.Empty(events);
            Assert.Null(dc.Error);
        }
    }
}
