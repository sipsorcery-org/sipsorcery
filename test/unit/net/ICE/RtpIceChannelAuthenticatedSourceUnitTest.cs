//-----------------------------------------------------------------------------
// Filename: RtpIceChannelAuthenticatedSourceUnitTest.cs
//
// Description: Tests that a media stream on an ICE channel accepts RTP from any
// of the remote peer's addresses ICE has authenticated, not only the nominated
// one, and still turns the rest away. Chrome on a host with several network
// adapters has ICE nominate one of its addresses and then sends RTP from
// another. A stream without ICE (the SIP path) keeps its old rules.
//
// The remote peer is played by loopback UDP sockets that send STUN binding
// requests signed with the channel's credentials, as Chrome's checks are.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelAuthenticatedSourceUnitTest
    {
        private const string PEER_UFRAG = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";
        private const uint REMOTE_SSRC = 1234;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelAuthenticatedSourceUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The peer nominates one address, then checks a second and sends its RTP from there. The
        /// stream accepts the RTP (it takes the SSRC as the remote party's) and goes on sending to
        /// the nominated address: where to send stays ICE's choice.
        /// </summary>
        [Fact]
        public async Task AcceptsRtpFromAnotherAuthenticatedAddress()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewControlledChannel();
            using var nominated = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                SendBindingRequest(channel, nominated, useCandidate: true);
                await WaitFor(() => channel.NominatedEntry != null, "connected");
                SendBindingRequest(channel, other, useCandidate: false);
                await WaitFor(() => channel.IsAuthenticatedRemoteEndPoint(EndPoint(other)), "the second address checked");

                var stream = CreateStream(channel, channel.NominatedEntry.RemoteCandidate.DestinationEndPoint);
                int switches = 0;
                stream.OnRtpEndPointSwitchedByIndex += (i, m, from, to) => switches++;

                Receive(stream, EndPoint(other));

                Assert.Equal(REMOTE_SSRC, stream.RemoteTrack.Ssrc);
                Assert.Equal(EndPoint(nominated), stream.DestinationEndPoint);
                Assert.Equal(0, switches);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// RTP from addresses ICE hasn't authenticated is still turned away: one the peer has only
        /// advertised as a candidate, which no check has succeeded on, and one whose binding request
        /// failed the integrity check. Neither sets the remote SSRC or moves the destination, which
        /// RTP from the nominated address then does set.
        /// </summary>
        [Fact]
        public async Task RejectsRtpFromUnauthenticatedAddresses()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewControlledChannel();
            using var nominated = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var advertised = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var forger = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                SendBindingRequest(channel, nominated, useCandidate: true);
                await WaitFor(() => channel.NominatedEntry != null, "connected");

                var candidate = new RTCIceCandidate(RTCIceProtocol.udp, IPAddress.Loopback, (ushort)EndPoint(advertised).Port, RTCIceCandidateType.host);
                candidate.SetDestinationEndPoint(EndPoint(advertised));
                channel.AddRemoteCandidate(candidate);
                Assert.True(channel.IsKnownRemoteEndPoint(EndPoint(advertised)));

                SendBindingRequest(channel, forger, useCandidate: false, forgedPassword: "notthechannelspasswordatall");
                var answer = await ReceiveStun(forger);
                Assert.Equal(STUNMessageTypesEnum.BindingErrorResponse, answer.Header.MessageType);

                var stream = CreateStream(channel, channel.NominatedEntry.RemoteCandidate.DestinationEndPoint);
                int switches = 0;
                stream.OnRtpEndPointSwitchedByIndex += (i, m, from, to) => switches++;

                Receive(stream, EndPoint(advertised));
                Receive(stream, EndPoint(forger));

                Assert.Equal(0u, stream.RemoteTrack.Ssrc);
                Assert.Equal(EndPoint(nominated), stream.DestinationEndPoint);

                Receive(stream, EndPoint(nominated));

                Assert.Equal(REMOTE_SSRC, stream.RemoteTrack.Ssrc);
                Assert.Equal(0, switches);
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A pair counts once one of our checks on it has succeeded or the peer has sent an
        /// authenticated binding request on it, and only then. The source is matched on address and
        /// port, as an IPv4-mapped IPv6 address too, and through the hairpin translator. An ICE
        /// restart forgets every pair.
        /// </summary>
        [Fact]
        public void OnlyCheckedPairsAuthenticateTheirAddress()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            try
            {
                var succeeded = AddEntry(channel, "203.0.113.1", ChecklistEntryState.Succeeded, 0);
                var checkedByPeer = AddEntry(channel, "203.0.113.2", ChecklistEntryState.Waiting, 1);
                var checkedByPeerFailedByUs = AddEntry(channel, "203.0.113.3", ChecklistEntryState.Failed, 2);
                var frozen = AddEntry(channel, "203.0.113.4", ChecklistEntryState.Frozen, 0);
                var waiting = AddEntry(channel, "203.0.113.5", ChecklistEntryState.Waiting, 0);
                var inProgress = AddEntry(channel, "203.0.113.6", ChecklistEntryState.InProgress, 0);
                var failed = AddEntry(channel, "203.0.113.7", ChecklistEntryState.Failed, 0);

                Assert.True(channel.IsAuthenticatedRemoteEndPoint(succeeded));
                Assert.True(channel.IsAuthenticatedRemoteEndPoint(checkedByPeer));
                Assert.True(channel.IsAuthenticatedRemoteEndPoint(checkedByPeerFailedByUs));
                Assert.False(channel.IsAuthenticatedRemoteEndPoint(frozen));
                Assert.False(channel.IsAuthenticatedRemoteEndPoint(waiting));
                Assert.False(channel.IsAuthenticatedRemoteEndPoint(inProgress));
                Assert.False(channel.IsAuthenticatedRemoteEndPoint(failed));

                Assert.False(channel.IsAuthenticatedRemoteEndPoint(null));
                Assert.False(channel.IsAuthenticatedRemoteEndPoint(new IPEndPoint(succeeded.Address, succeeded.Port + 1)));
                Assert.False(channel.IsAuthenticatedRemoteEndPoint(new IPEndPoint(IPAddress.Parse("198.51.100.1"), succeeded.Port)));
                Assert.True(channel.IsAuthenticatedRemoteEndPoint(new IPEndPoint(succeeded.Address.MapToIPv6(), succeeded.Port)));

                var hairpin = new IPEndPoint(IPAddress.Parse("192.168.0.10"), 40000);
                Assert.False(channel.IsAuthenticatedRemoteEndPoint(hairpin));
                channel.RemoteEndpointTranslator = ep => ep.Equals(hairpin) ? succeeded : ep;
                Assert.True(channel.IsAuthenticatedRemoteEndPoint(hairpin));

                channel.Restart();
                Assert.False(channel.IsAuthenticatedRemoteEndPoint(succeeded));
            }
            finally
            {
                channel.Close();
                channel.Close("normal");
            }
        }

        /// <summary>
        /// Without ICE (the SIP path) nothing below RTP authenticates an address, so the stream's
        /// rules are as they were: RTP from an address other than the SDP's is turned away.
        /// </summary>
        [Fact]
        public void PlainRtpChannelKeepsTheStreamRules()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var rtpChannel = new RTPChannel(false, IPAddress.Loopback);
            var sdpEndPoint = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 10000);
            var otherEndPoint = new IPEndPoint(IPAddress.Parse("198.51.100.9"), 20000);
            var stream = CreateStream(rtpChannel, sdpEndPoint);

            Assert.False(rtpChannel.IsAuthenticatedRemoteEndPoint(otherEndPoint));

            Receive(stream, otherEndPoint);

            Assert.Equal(0u, stream.RemoteTrack.Ssrc);
            Assert.Equal(sdpEndPoint, stream.DestinationEndPoint);
        }

        private static RtpIceChannel NewControlledChannel()
        {
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp);
            channel.SetRemoteCredentials(PEER_UFRAG, PEER_PASSWORD);
            channel.StartGathering();
            return channel;
        }

        private static IPEndPoint EndPoint(UdpClient udp) => (IPEndPoint)udp.Client.LocalEndPoint;

        /// <summary>
        /// Sends a binding request from <paramref name="udp"/> as the remote peer's checks are sent:
        /// signed with the channel's own password, or with <paramref name="forgedPassword"/> if set.
        /// </summary>
        private static void SendBindingRequest(RtpIceChannel channel, UdpClient udp, bool useCandidate, string forgedPassword = null)
        {
            var request = new STUNMessage(STUNMessageTypesEnum.BindingRequest);
            request.Header.TransactionId = Encoding.ASCII.GetBytes(Crypto.GetRandomString(STUNHeader.TRANSACTION_ID_LENGTH));
            request.AddUsernameAttribute($"{channel.LocalIceUser}:{PEER_UFRAG}");
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Priority, BitConverter.GetBytes(1_000_000u)));
            request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.IceControlling, NetConvert.GetBytes(1UL)));
            if (useCandidate)
            {
                request.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.UseCandidate, null));
            }

            var bytes = request.ToByteBufferStringKey(forgedPassword ?? channel.LocalIcePassword, true);
            udp.Send(bytes, bytes.Length, channel.RTPLocalEndPoint);
        }

        /// <summary>
        /// Waits for the channel's answer to a binding request, skipping any checks of its own.
        /// </summary>
        private static async Task<STUNMessage> ReceiveStun(UdpClient udp)
        {
            var deadline = DateTime.Now.AddSeconds(5);
            while (DateTime.Now < deadline)
            {
                var receive = udp.ReceiveAsync();
                if (await Task.WhenAny(receive, Task.Delay(deadline - DateTime.Now)) != receive)
                {
                    break;
                }

                var message = STUNMessage.ParseSTUNMessage(receive.Result.Buffer, receive.Result.Buffer.Length);
                if (message != null && message.Header.MessageClass != STUNClassTypesEnum.Request)
                {
                    return message;
                }
            }

            throw new TimeoutException("No answer to the binding request.");
        }

        private static IPEndPoint AddEntry(RtpIceChannel channel, string address, ChecklistEntryState state, int bindingRequestsReceived)
        {
            var remoteEndPoint = new IPEndPoint(IPAddress.Parse(address), 50000);
            var remote = new RTCIceCandidate(RTCIceProtocol.udp, remoteEndPoint.Address, (ushort)remoteEndPoint.Port, RTCIceCandidateType.prflx);
            remote.SetDestinationEndPoint(remoteEndPoint);

            var entry = new ChecklistEntry(channel._checklist.LocalCandidate, remote, false)
            {
                State = state,
                BindingRequestsReceived = bindingRequestsReceived
            };
            channel._checklist.Add(entry);

            return remoteEndPoint;
        }

        private static AudioStream CreateStream(RTPChannel rtpChannel, IPEndPoint destination)
        {
            var stream = new AudioStream(new RtpSessionConfig { RtpSecureMediaOption = RtpSecureMediaOptionEnum.None }, 0);
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) });
            stream.RemoteTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, true,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) });
            stream.AddRtpChannel(rtpChannel);
            stream.SetDestination(destination, destination);
            return stream;
        }

        private static void Receive(MediaStream stream, IPEndPoint from)
        {
            var packet = new RTPPacket(80);
            packet.Header.PayloadType = (int)SDPWellKnownMediaFormatsEnum.PCMU;
            packet.Header.SequenceNumber = 1;
            packet.Header.SyncSource = REMOTE_SSRC;
            var buffer = packet.GetBytes();
            stream.OnReceiveRTPPacket(new RTPHeader(buffer), 0, from, buffer);
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            var deadline = DateTime.Now.AddSeconds(5);
            while (!condition())
            {
                if (DateTime.Now > deadline)
                {
                    throw new TimeoutException($"Timed out waiting until {what}.");
                }

                await Task.Delay(20);
            }
        }
    }
}
