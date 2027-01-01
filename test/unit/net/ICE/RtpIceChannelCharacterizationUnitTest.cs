//-----------------------------------------------------------------------------
// Filename: RtpIceChannelCharacterizationUnitTest.cs
//
// Description: Characterization tests for the public behaviour of RtpIceChannel.
// These pin the externally observable contract - initial state, remote candidate
// validation rules, credential handling and host candidate gathering - so that an
// upcoming refactor that pulls the candidate-gathering, ICE-server/TURN and
// connectivity-check responsibilities out of RtpIceChannel can be verified to
// preserve behaviour.
//
// They are deterministic and use only loopback UDP sockets, without external ICE
// servers. Internal candidate and checklist collections expose the publication
// boundary before a candidate pair is inserted (InternalsVisibleTo SIPSorcery.UnitTests).
//
// Author(s):
// Aaron Clauson
//
// History:
// 08 Jun 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelCharacterizationUnitTest
    {
        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelCharacterizationUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private static RTCIceCandidate Remote(
            string address,
            ushort port = 5000,
            RTCIceProtocol protocol = RTCIceProtocol.udp,
            RTCIceComponent component = RTCIceComponent.rtp,
            ushort sdpMLineIndex = 0)
        {
            return new RTCIceCandidate(new RTCIceCandidateInit())
            {
                address = address,
                port = port,
                protocol = protocol,
                component = component,
                sdpMLineIndex = sdpMLineIndex
            };
        }

        [Fact]
        public void NewChannelHasNewGatheringAndConnectionState()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            try
            {
                Assert.Equal(RTCIceGatheringState.@new, channel.IceGatheringState);
                Assert.Equal(RTCIceConnectionState.@new, channel.IceConnectionState);
                Assert.Equal(RTCIceComponent.rtp, channel.Component);
                Assert.False(string.IsNullOrEmpty(channel.LocalIceUser));
                Assert.False(string.IsNullOrEmpty(channel.LocalIcePassword));
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        [Fact]
        public void SetRemoteCredentialsStoresUserAndPassword()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            try
            {
                channel.SetRemoteCredentials("remoteuser", "remotepassword");

                Assert.Equal("remoteuser", channel.RemoteIceUser);
                Assert.Equal("remotepassword", channel.RemoteIcePassword);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A well-formed remote candidate is accepted: no error is raised and it is stored in the
        /// remote candidate set ready for checklist processing.
        /// </summary>
        [Fact]
        public void AddRemoteCandidateAcceptsValidCandidate()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            try
            {
                var errors = new List<string>();
                channel.OnIceCandidateError += (c, err) => errors.Add(err);

                channel.AddRemoteCandidate(Remote("192.168.1.50", 5000));

                Assert.Empty(errors);
                Assert.Single(channel._remoteCandidates.GetAll());
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// Each of the deterministic validation rules in AddRemoteCandidate must reject the candidate by
        /// raising OnIceCandidateError and must NOT add it to the remote candidate set. The OS-IPv6 rule is
        /// intentionally excluded because it depends on the host network configuration.
        /// </summary>
        [Theory]
        [InlineData("empty-address")]
        [InlineData("wrong-component")]
        [InlineData("nonzero-mline")]
        [InlineData("non-udp")]
        [InlineData("wildcard-ipv4")]
        [InlineData("wildcard-ipv6")]
        [InlineData("zero-port")]
        public void AddRemoteCandidateRejectsInvalidCandidate(string scenario)
        {
            logger.LogDebug("--> {MethodName} ({Scenario})", TestHelper.GetCurrentMethodName(), scenario);

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            try
            {
                RTCIceCandidate candidate = scenario switch
                {
                    "empty-address"   => Remote("   "),
                    "wrong-component" => Remote("192.168.1.50", component: RTCIceComponent.rtcp),
                    "nonzero-mline"   => Remote("192.168.1.50", sdpMLineIndex: 1),
                    "non-udp"         => Remote("192.168.1.50", protocol: RTCIceProtocol.tcp),
                    "wildcard-ipv4"   => Remote("0.0.0.0"),
                    "wildcard-ipv6"   => Remote("::"),
                    "zero-port"       => Remote("192.168.1.50", port: 0),
                    _                 => null
                };

                var errors = new List<string>();
                channel.OnIceCandidateError += (c, err) => errors.Add(err);

                channel.AddRemoteCandidate(candidate);

                Assert.NotEmpty(errors);
                Assert.Empty(channel._remoteCandidates.GetAll());
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        [Fact]
        public void AddNullRemoteCandidateRaisesErrorAndIsNotStored()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            try
            {
                var errors = new List<string>();
                channel.OnIceCandidateError += (c, err) => errors.Add(err);

                channel.AddRemoteCandidate(null);

                Assert.NotEmpty(errors);
                Assert.Empty(channel._remoteCandidates.GetAll());
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// An authenticated request can arrive after a known candidate is published but before
        /// its pair is added. Both ordinary and translated sources must succeed,
        /// and a repeated request must reuse the pair without creating a peer-reflexive candidate.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task BindingRequestBeforeChecklistInsertionCreatesOnePair(bool translateSource)
        {
            logger.LogDebug("--> {MethodName} ({TranslateSource})", TestHelper.GetCurrentMethodName(), translateSource);
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            using var source = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                var sourceEndPoint = (IPEndPoint)source.Client.LocalEndPoint;
                var candidate = PublishKnownRemoteCandidate(channel, sourceEndPoint, translateSource);
                Assert.Empty(channel._checklist.GetEntries());
                var replies = new List<STUNMessageTypesEnum>();
                channel.OnStunMessageSent += (message, _, _) => replies.Add(message.Header.MessageType);
                var request = CreateBindingRequest(channel, validIntegrity: true);

                await channel.ProcessStunMessage(request, sourceEndPoint, wasRelayed: false);
                await channel.ProcessStunMessage(request, sourceEndPoint, wasRelayed: false);

                Assert.Equal(new[] { STUNMessageTypesEnum.BindingSuccessResponse, STUNMessageTypesEnum.BindingSuccessResponse }, replies);
                Assert.Same(candidate, Assert.Single(channel._checklist.GetEntries()).RemoteCandidate);
                Assert.Single(channel._remoteCandidates.GetAll());
                Assert.Null(channel.NominatedEntry);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// Creating a missing pair must not bypass message integrity or relay-only policy.
        /// </summary>
        [Theory]
        [InlineData(RTCIceTransportPolicy.all, false, 401)]
        [InlineData(RTCIceTransportPolicy.relay, true, 403)]
        public async Task RejectedBindingRequestDoesNotCreatePair(RTCIceTransportPolicy policy, bool validIntegrity, int expectedErrorCode)
        {
            logger.LogDebug("--> {MethodName} ({Policy}, {ValidIntegrity})",
                TestHelper.GetCurrentMethodName(), policy, validIntegrity);
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, policy: policy);
            using var source = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                var sourceEndPoint = (IPEndPoint)source.Client.LocalEndPoint;
                PublishKnownRemoteCandidate(channel, sourceEndPoint, translateSource: false);
                var replies = new List<STUNMessage>();
                channel.OnStunMessageSent += (message, _, _) => replies.Add(message);

                await channel.ProcessStunMessage(
                    CreateBindingRequest(channel, validIntegrity), sourceEndPoint, wasRelayed: false);

                var reply = Assert.Single(replies);
                Assert.Equal(STUNMessageTypesEnum.BindingErrorResponse, reply.Header.MessageType);
                Assert.Equal(expectedErrorCode, GetErrorCode(reply));
                Assert.Empty(channel._checklist.GetEntries());
                Assert.Single(channel._remoteCandidates.GetAll());
                Assert.Null(channel.NominatedEntry);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// RFC 8445 Section 7.3 and RFC 8489 Section 9.1.3: a binding request whose USERNAME is missing gets
        /// a 400, and one whose USERNAME is not "local-ufrag:remote-ufrag" gets a 401, even when its
        /// MESSAGE-INTEGRITY is valid. Neither creates a candidate pair.
        /// </summary>
        [Theory]
        [InlineData("missing", 400)]
        [InlineData("no-colon", 401)]
        [InlineData("wrong-ufrag", 401)]
        [InlineData("reversed", 401)]
        [InlineData("ufrag-prefix", 401)]
        public async Task BindingRequestWithInvalidUsernameIsRejected(string scenario, int expectedErrorCode)
        {
            logger.LogDebug("--> {MethodName} ({Scenario})", TestHelper.GetCurrentMethodName(), scenario);
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            using var source = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                var sourceEndPoint = (IPEndPoint)source.Client.LocalEndPoint;
                PublishKnownRemoteCandidate(channel, sourceEndPoint, translateSource: false);
                var replies = new List<STUNMessage>();
                channel.OnStunMessageSent += (message, _, _) => replies.Add(message);

                string username = scenario switch
                {
                    "missing" => null,
                    "no-colon" => channel.LocalIceUser,
                    "wrong-ufrag" => "zzzz:remote",
                    "reversed" => $"remote:{channel.LocalIceUser}",
                    "ufrag-prefix" => $"{channel.LocalIceUser.Substring(0, channel.LocalIceUser.Length - 1)}:remote",
                    _ => null
                };

                var request = CreateBindingRequest(
                    channel, validIntegrity: true, includeUsername: scenario != "missing", username: username);

                await channel.ProcessStunMessage(request, sourceEndPoint, wasRelayed: false);

                var reply = Assert.Single(replies);
                Assert.Equal(STUNMessageTypesEnum.BindingErrorResponse, reply.Header.MessageType);
                Assert.Equal(expectedErrorCode, GetErrorCode(reply));
                Assert.Empty(channel._checklist.GetEntries());
                Assert.Null(channel.NominatedEntry);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// The error response sent on the wire carries an ERROR-CODE (RFC 8489 Section 14.8) and a
        /// FINGERPRINT (RFC 8445 Section 7.2.2) so the remote ICE agent can act on it.
        /// </summary>
        [Fact]
        public async Task BindingErrorResponseOnWireHasErrorCodeAndFingerprint()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            using var source = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                var sourceEndPoint = (IPEndPoint)source.Client.LocalEndPoint;
                PublishKnownRemoteCandidate(channel, sourceEndPoint, translateSource: false);
                channel.StartRtpReceiver();
                var request = CreateBindingRequest(channel, validIntegrity: false);

                await channel.ProcessStunMessage(request, sourceEndPoint, wasRelayed: false);

                var receiveTask = source.ReceiveAsync();
                Assert.Same(receiveTask, await Task.WhenAny(receiveTask, Task.Delay(5000)));
                var buffer = (await receiveTask).Buffer;
                var response = STUNMessage.ParseSTUNMessage(buffer, buffer.Length);

                Assert.Equal(STUNMessageTypesEnum.BindingErrorResponse, response.Header.MessageType);
                Assert.Equal(request.Header.TransactionId, response.Header.TransactionId);
                Assert.Equal(401, GetErrorCode(response));
                Assert.Contains(response.Attributes, x => x.AttributeType == STUNAttributeTypesEnum.FingerPrint);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        private static int GetErrorCode(STUNMessage response)
        {
            var errorCodeAttribute = response.Attributes.Single(x => x.AttributeType == STUNAttributeTypesEnum.ErrorCode);
            return errorCodeAttribute is STUNErrorCodeAttribute typed
                ? typed.ErrorCode
                : new STUNErrorCodeAttribute(errorCodeAttribute.Value).ErrorCode;
        }

        private static RTCIceCandidate PublishKnownRemoteCandidate(
            RtpIceChannel channel, IPEndPoint sourceEndPoint, bool translateSource)
        {
            var canonicalEndPoint = sourceEndPoint;
            if (translateSource)
            {
                canonicalEndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), sourceEndPoint.Port);
                channel.RemoteEndpointTranslator = _ => canonicalEndPoint;
            }

            var candidate = Remote(canonicalEndPoint.Address.ToString(), checked((ushort)canonicalEndPoint.Port));
            candidate.SetDestinationEndPoint(canonicalEndPoint);
            channel._remoteCandidates.AddPeerReflexive(candidate);
            return candidate;
        }

        private static STUNMessage CreateBindingRequest(
            RtpIceChannel channel, bool validIntegrity, bool includeUsername = true, string username = null)
        {
            var request = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            if (includeUsername)
            {
                request.AddUsernameAttribute(username ?? $"{channel.LocalIceUser}:remote");
            }
            var priority = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32BigEndian(priority, 1);
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Priority, priority));
            var password = validIntegrity ? channel.LocalIcePassword : "incorrect-test-password";
            var bytes = request.ToByteBufferStringKey(password, true);
            return STUNMessage.ParseSTUNMessage(bytes, bytes.Length);
        }

        /// <summary>
        /// With no ICE servers configured, gathering on a specific (loopback) bind address completes
        /// synchronously: the gathering state advances new -> gathering -> complete, a single host
        /// candidate is produced for the bind address, and it is exposed via the Candidates collection.
        /// </summary>
        [Fact]
        public void StartGatheringWithNoIceServersProducesHostCandidateAndCompletes()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            try
            {
                var gatheringStates = new List<RTCIceGatheringState>();
                var emittedCandidates = new List<RTCIceCandidate>();
                channel.OnIceGatheringStateChange += s => gatheringStates.Add(s);
                channel.OnIceCandidate += c => emittedCandidates.Add(c);

                channel.StartGathering();

                Assert.Contains(RTCIceGatheringState.gathering, gatheringStates);
                Assert.Contains(RTCIceGatheringState.complete, gatheringStates);
                Assert.Equal(RTCIceGatheringState.complete, channel.IceGatheringState);

                var host = Assert.Single(emittedCandidates);
                Assert.Equal(RTCIceCandidateType.host, host.type);
                Assert.Equal(IPAddress.Loopback.ToString(), host.address);

                Assert.Contains(channel.Candidates, c => c.type == RTCIceCandidateType.host);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }
    }
}
