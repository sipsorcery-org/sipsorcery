//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionEndOfCandidatesUnitTest.cs
//
// Description: Tests that a null or empty remote ICE candidate is treated as an
// end-of-candidates indication (RFC 9429 Section 4.1.19) rather than reported
// as a candidate error (issue #1789, C15).
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 29 Nov 2026  Claude          Created.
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
    public class RTCPeerConnectionEndOfCandidatesUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionEndOfCandidatesUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void EmptyCandidateIsEndOfCandidatesNotAnError(string candidate)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var pc = new RTCPeerConnection(null);
            try
            {
                var errors = new List<string>();
                pc.onicecandidateerror += (c, err) => errors.Add(err);

                pc.addIceCandidate(new RTCIceCandidateInit { candidate = candidate, sdpMid = "0", sdpMLineIndex = 0 });

                Assert.Empty(errors);
            }
            finally
            {
                pc.close();
            }
        }

        [Fact]
        public void NullCandidateInitIsEndOfCandidatesNotAnError()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var pc = new RTCPeerConnection(null);
            try
            {
                var errors = new List<string>();
                pc.onicecandidateerror += (c, err) => errors.Add(err);

                pc.addIceCandidate(null);

                Assert.Empty(errors);
            }
            finally
            {
                pc.close();
            }
        }
    }
}
