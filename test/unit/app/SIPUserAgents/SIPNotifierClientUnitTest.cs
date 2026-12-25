//-----------------------------------------------------------------------------
// Filename: SIPNotifierClientUnitTest.cs
//
// Description: Unit tests for how SIPNotifierClient matches NOTIFY requests to its
// subscription. A NOTIFY is for the subscription only if it has the SUBSCRIBE's
// Call-ID and Event and its To tag is the SUBSCRIBE's From tag (RFC 6665 section
// 4.4.1).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPNotifierClientUnitTest
    {
        private const string NOTIFY_BODY = "<dialog-info xmlns=\"urn:ietf:params:xml:ns:dialog-info\" version=\"0\" state=\"full\" entity=\"sip:presence@127.0.0.1\"/>";

        private readonly ILogger logger;

        public SIPNotifierClientUnitTest(ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        private static SIPRequest CreateNotifyRequest(SIPRequest subscribe, string toTag, int cseq, IPEndPoint channelEndPoint)
        {
            var notifierUri = SIPURI.ParseSIPURI("sip:presence@127.0.0.1:6192");
            var toHeader = new SIPToHeader(null, subscribe.Header.From.FromURI, toTag);
            var fromHeader = new SIPFromHeader(null, notifierUri, CallProperties.CreateNewTag());

            var request = new SIPRequest(SIPMethodsEnum.NOTIFY, subscribe.Header.Contact.First().ContactURI);
            var header = new SIPHeader(fromHeader, toHeader, cseq, subscribe.Header.CallId);
            request.Header = header;
            header.CSeqMethod = SIPMethodsEnum.NOTIFY;
            header.Vias.PushViaHeader(new SIPViaHeader(channelEndPoint, CallProperties.CreateBranchId()));
            header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, notifierUri) };
            header.Event = SIPEventPackageType.GetEventHeader(SIPEventPackagesEnum.Dialog);
            header.SubscriptionState = "active;expires=600";
            header.MaxForwards = 70;
            header.ContentType = "application/dialog-info+xml";
            request.Body = NOTIFY_BODY;

            return request;
        }

        private static void InjectMessage(RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, string message)
        {
            var localEP = new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint);
            var remoteEP = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 6192));
            channel.FireMessageReceived(localEP, remoteEP, Encoding.UTF8.GetBytes(message));
        }

        /// <summary>
        /// Waits for the SUBSCRIBE the client sends when it starts.
        /// </summary>
        private static async Task<SIPRequest> WaitForSubscribeAsync(RecordingMockSIPChannel channel)
        {
            for (int i = 0; i < 50; i++)
            {
                var subscribeMessage = channel.AllSentMessages.FirstOrDefault(x => x.StartsWith("SUBSCRIBE"));
                if (subscribeMessage != null)
                {
                    return SIPRequest.ParseSIPRequest(subscribeMessage);
                }

                await Task.Delay(100);
            }

            throw new TimeoutException("The client didn't send a SUBSCRIBE.");
        }

        private static async Task<SIPResponse> WaitForNotifyResponseAsync(RecordingMockSIPChannel channel, int cseq)
        {
            for (int i = 0; i < 50; i++)
            {
                var response = channel.AllSentMessages
                    .Where(x => x.StartsWith("SIP/2.0"))
                    .Select(x => SIPResponse.ParseSIPResponse(x))
                    .FirstOrDefault(x => x.Header.CSeqMethod == SIPMethodsEnum.NOTIFY && x.Header.CSeq == cseq);

                if (response != null)
                {
                    return response;
                }

                await Task.Delay(100);
            }

            return null;
        }

        /// <summary>
        /// A NOTIFY with the subscription's Call-ID and Event but a To tag that isn't the SUBSCRIBE's
        /// From tag gets 481 and doesn't reach the application. One with the right To tag does, even
        /// though it arrives before the SUBSCRIBE has been answered and its From tag is the
        /// notifier's own.
        /// </summary>
        [Fact]
        public async Task NotifyMatchedByToTag()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6191);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var resourceUri = SIPURI.ParseSIPURI("sip:presence@127.0.0.1:6192");
            var client = new SIPNotifierClient(transport, null, SIPEventPackagesEnum.Dialog, resourceUri, "user", "127.0.0.1", null, 600, null);

            var notifications = new List<string>();
            using var notified = new SemaphoreSlim(0);
            client.NotificationReceived += (eventPackage, body) =>
            {
                notifications.Add(body);
                notified.Release();
            };

            SIPRequest subscribe = null;

            try
            {
                client.Start();

                subscribe = await WaitForSubscribeAsync(channel);

                var otherTagNotify = CreateNotifyRequest(subscribe, CallProperties.CreateNewTag(), 1, channelEndPoint);
                InjectMessage(channel, channelEndPoint, otherTagNotify.ToString());

                var otherTagResponse = await WaitForNotifyResponseAsync(channel, 1);

                Assert.NotNull(otherTagResponse);
                Assert.Equal(SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist, otherTagResponse.Status);
                Assert.Empty(notifications);

                var notify = CreateNotifyRequest(subscribe, subscribe.Header.From.FromTag, 2, channelEndPoint);
                InjectMessage(channel, channelEndPoint, notify.ToString());

                var response = await WaitForNotifyResponseAsync(channel, 2);

                Assert.NotNull(response);
                Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
                // The client answers first and then tells the application.
                Assert.True(await notified.WaitAsync(TimeSpan.FromSeconds(5)), "The application wasn't told of the NOTIFY.");
                Assert.Single(notifications);
                Assert.Equal(NOTIFY_BODY, notifications.Single());
            }
            finally
            {
                if (subscribe != null)
                {
                    // Turning the subscription down ends the client's subscribe loop, which is otherwise
                    // left waiting for an answer to the SUBSCRIBE.
                    var forbidden = SIPResponse.GetResponse(subscribe, SIPResponseStatusCodesEnum.Forbidden, null);
                    forbidden.Header.To.ToTag = CallProperties.CreateNewTag();
                    InjectMessage(channel, channelEndPoint, forbidden.ToString());
                    await Task.Delay(200);
                }

                client.Stop();
                transport.Shutdown();
            }
        }
    }
}
