//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionEndOfCandidatesUnitTest.cs
//
// Description: Tests that a null or empty remote ICE candidate is treated as an
// end-of-candidates indication (RFC 9429 Section 4.1.19) rather than reported
// as a candidate error, and that remote candidates trickled after one, from
// addIceCandidate or the remote description, are ignored until an ICE restart
// (RFC 8838 Section 14) (issue #1789, C15).
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 29 Nov 2026  Claude          Created.
// 09 Dec 2026  Claude          Candidates after end-of-candidates are ignored.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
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

        /// <summary>
        /// A candidate trickled after an end-of-candidates indication is ignored, whichever form the
        /// indication takes.
        /// </summary>
        [Theory]
        [InlineData(EndOfCandidatesForm.Null)]
        [InlineData(EndOfCandidatesForm.Empty)]
        [InlineData(EndOfCandidatesForm.EmptyWithUsernameFragment)]
        public async Task CandidateAfterEndOfCandidatesIsIgnored(EndOfCandidatesForm form)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (alice, bob) = (NewPeer(), NewPeer());
            try
            {
                await NegotiateAsync(alice, bob);
                string user = IceChannel(alice).LocalIceUser;

                bob.addIceCandidate(Candidate("192.0.2.10", user));
                bob.addIceCandidate(form switch
                {
                    EndOfCandidatesForm.Null => null,
                    EndOfCandidatesForm.Empty => new RTCIceCandidateInit { candidate = "" },
                    _ => new RTCIceCandidateInit { candidate = "", sdpMid = "0", sdpMLineIndex = 0, usernameFragment = user }
                });
                Assert.True(IceChannel(bob).RemoteEndOfCandidates);

                bob.addIceCandidate(Candidate("192.0.2.11", user));

                Assert.Contains("192.0.2.10", RemoteAddresses(bob));
                Assert.DoesNotContain("192.0.2.11", RemoteAddresses(bob));
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        /// <summary>
        /// "a=end-of-candidates" in a remote description: its own candidates are added, ones
        /// trickled after it are not.
        /// </summary>
        [Fact]
        public async Task EndOfCandidatesInTheRemoteDescription()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (alice, bob) = (NewPeer(), NewPeer());
            try
            {
                var offer = alice.createOffer(new RTCOfferOptions { X_ExcludeIceCandidates = true });
                Assert.DoesNotContain("a=end-of-candidates", offer.sdp);
                offer.sdp = offer.sdp.TrimEnd() + "\r\na=candidate:1 1 udp 2130706431 192.0.2.10 40000 typ host\r\na=end-of-candidates\r\n";
                await alice.setLocalDescription(offer);

                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
                Assert.True(IceChannel(bob).RemoteEndOfCandidates);

                bob.addIceCandidate(Candidate("192.0.2.11", IceChannel(alice).LocalIceUser));

                Assert.Contains("192.0.2.10", RemoteAddresses(bob));
                Assert.DoesNotContain("192.0.2.11", RemoteAddresses(bob));
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        /// <summary>
        /// An end-of-candidates indication that isn't for the transport in use, another m= section's
        /// or another ICE generation's, doesn't stop candidates being added.
        /// </summary>
        [Theory]
        [InlineData(1, null)]
        [InlineData(0, "next")]
        public async Task EndOfCandidatesForAnotherTransportIsIgnored(int mLineIndex, string usernameFragment)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (alice, bob) = (NewPeer(), NewPeer());
            try
            {
                await NegotiateAsync(alice, bob);

                bob.addIceCandidate(new RTCIceCandidateInit
                {
                    candidate = "",
                    sdpMid = mLineIndex.ToString(),
                    sdpMLineIndex = (ushort)mLineIndex,
                    usernameFragment = usernameFragment
                });
                Assert.False(IceChannel(bob).RemoteEndOfCandidates);

                bob.addIceCandidate(Candidate("192.0.2.10", IceChannel(alice).LocalIceUser));
                Assert.Contains("192.0.2.10", RemoteAddresses(bob));
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        /// <summary>
        /// An ICE restart, by the remote peer or this one, is a new ICE generation with candidates
        /// of its own, so an end-of-candidates indication from before it no longer applies.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task IceRestartClearsEndOfCandidates(bool remoteRestarts)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (alice, bob) = (NewPeer(), NewPeer());
            try
            {
                await NegotiateAsync(alice, bob);
                bob.addIceCandidate(null);
                Assert.True(IceChannel(bob).RemoteEndOfCandidates);

                if (remoteRestarts)
                {
                    alice.restartIce();
                    await NegotiateAsync(alice, bob);
                }
                else
                {
                    bob.restartIce();
                    await NegotiateAsync(bob, alice);
                }

                Assert.False(IceChannel(bob).RemoteEndOfCandidates);

                bob.addIceCandidate(Candidate("192.0.2.10", IceChannel(alice).LocalIceUser));
                Assert.Contains("192.0.2.10", RemoteAddresses(bob));
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        public enum EndOfCandidatesForm
        {
            Null,
            Empty,
            EmptyWithUsernameFragment
        }

        private static RTCPeerConnection NewPeer()
        {
            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            return pc;
        }

        /// <summary>
        /// An offer/answer exchange without candidates in the descriptions, so neither has an
        /// end-of-candidates indication from gathering having completed.
        /// </summary>
        private static async Task NegotiateAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer(new RTCOfferOptions { X_ExcludeIceCandidates = true });
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer(new RTCAnswerOptions { X_ExcludeIceCandidates = true });
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
        }

        private static RTCIceCandidateInit Candidate(string address, string usernameFragment) =>
            new RTCIceCandidateInit
            {
                candidate = $"candidate:1 1 udp 2130706431 {address} 40000 typ host",
                sdpMid = "0",
                sdpMLineIndex = 0,
                usernameFragment = usernameFragment
            };

        private static List<string> RemoteAddresses(RTCPeerConnection pc) =>
            IceChannel(pc)._remoteCandidates.GetAll().Select(x => x.address).ToList();

        private static RtpIceChannel IceChannel(RTCPeerConnection pc) =>
            (RtpIceChannel)typeof(RTCPeerConnection)
                .GetField("_rtpIceChannel", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(pc);
    }
}
