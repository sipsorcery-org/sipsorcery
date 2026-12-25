//-----------------------------------------------------------------------------
// Filename: SIPUserAgentIceRestartTest.cs
//
// Description: A WebRTC call over SIP restarting ICE with a re-INVITE, as a phone
// does after a change of network.
//
// History:
// 20 Dec 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.SIP.IntegrationTests
{
    [Trait("Category", "integration")]
    public class SIPUserAgentIceRestartTest
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

        private readonly ILogger logger;

        public SIPUserAgentIceRestartTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Either end of a WebRTC call over SIP restarts ICE and sends a re-INVITE with the restart's offer
        /// (SIPUserAgent.SendReInvite): the far end restarts too and answers with new credentials, ICE connects
        /// again on both ends with them, the call stays up, and media gets through.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task IceRestartByReInviteReconnects(bool callerRestarts)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var calleeTransport = new SIPTransport();
            var calleeChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            calleeTransport.AddSIPChannel(calleeChannel);
            var callerTransport = new SIPTransport();
            callerTransport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));

            var callee = new SIPUserAgent(calleeTransport, null);
            var caller = new SIPUserAgent(callerTransport, null);
            var calleePc = NewPeer();
            var callerPc = NewPeer();

            try
            {
                var calleeConnected = Connected(calleePc);
                var callerConnected = Connected(callerPc);

                calleeTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
                {
                    // The call's INVITE: the re-INVITE in it is the user agent's.
                    if (req.Method == SIPMethodsEnum.INVITE && req.Header.To.ToTag == null)
                    {
                        var uas = callee.AcceptCall(req);
                        await callee.Answer(uas, calleePc);
                    }
                };

                var dst = calleeChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));
                Assert.True(await caller.Call(dst.ToString(), null, null, callerPc), "The call wasn't answered.");
                await WithinAsync(Task.WhenAll(calleeConnected, callerConnected), "The call's media didn't connect.");

                var (restarter, restarterUa) = callerRestarts ? (callerPc, caller) : (calleePc, callee);
                var other = callerRestarts ? calleePc : callerPc;
                string otherUser = IceChannel(other).LocalIceUser;

                restarter.restartIce();
                string restartUser = IceChannel(restarter).LocalIceUser;
                var restarterAgain = IceConnected(restarter);
                var otherAgain = IceConnected(other);

                Assert.True(restarterUa.SendReInvite());
                await WithinAsync(Task.WhenAll(restarterAgain, otherAgain), "ICE didn't connect again after the restart.");

                // The far end's checks can connect the restarter before the answer with its credentials gets there.
                for (int i = 0; i < 100 && IceChannel(restarter).RemoteIceUser != IceChannel(other).LocalIceUser; i++)
                {
                    await Task.Delay(50);
                }

                // Both ends have the restart's credentials.
                Assert.Equal(restartUser, IceChannel(other).RemoteIceUser);
                Assert.NotEqual(otherUser, IceChannel(other).LocalIceUser);
                Assert.Equal(IceChannel(other).LocalIceUser, IceChannel(restarter).RemoteIceUser);

                Assert.Equal(RTCPeerConnectionState.connected, callerPc.connectionState);
                Assert.Equal(RTCPeerConnectionState.connected, calleePc.connectionState);
                Assert.True(caller.IsCallActive);
                Assert.True(callee.IsCallActive);

                // Media gets through, both ways.
                await MediaArrivesAsync(callerPc, calleePc);
                await MediaArrivesAsync(calleePc, callerPc);
            }
            finally
            {
                caller.Hangup();
                callerPc.close();
                calleePc.close();
                callerTransport.Shutdown();
                calleeTransport.Shutdown();
            }
        }

        private static RTCPeerConnection NewPeer()
        {
            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            return pc;
        }

        private static Task Connected(RTCPeerConnection pc)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.onconnectionstatechange += state =>
            {
                if (state == RTCPeerConnectionState.connected) tcs.TrySetResult(true);
            };
            return tcs.Task;
        }

        private static Task IceConnected(RTCPeerConnection pc)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.oniceconnectionstatechange += state =>
            {
                if (state == RTCIceConnectionState.connected) tcs.TrySetResult(true);
            };
            return tcs.Task;
        }

        private static async Task MediaArrivesAsync(RTCPeerConnection from, RTCPeerConnection to)
        {
            var arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<IPEndPoint, SDPMediaTypesEnum, RTPPacket> onPacket = (ep, kind, packet) =>
            {
                if (kind == SDPMediaTypesEnum.audio) arrived.TrySetResult(true);
            };
            to.OnRtpPacketReceived += onPacket;
            try
            {
                for (int i = 0; i < 50 && !arrived.Task.IsCompleted; i++)
                {
                    from.SendAudio(160, new byte[160]);
                    await Task.WhenAny(arrived.Task, Task.Delay(100));
                }
                Assert.True(arrived.Task.IsCompleted, "No audio arrived after the restart.");
            }
            finally
            {
                to.OnRtpPacketReceived -= onPacket;
            }
        }

        private static async Task WithinAsync(Task task, string message)
        {
            Assert.True(await Task.WhenAny(task, Task.Delay(Wait)) == task, message);
            await task;
        }

        private static RtpIceChannel IceChannel(RTCPeerConnection pc) =>
            (RtpIceChannel)typeof(RTCPeerConnection)
                .GetField("_rtpIceChannel", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(pc);
    }
}
