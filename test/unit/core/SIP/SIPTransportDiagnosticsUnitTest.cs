//-----------------------------------------------------------------------------
// Filename: SIPTransportDiagnosticsUnitTest.cs
//
// Description: Unit tests for the trace spans SIPTransport records for sends.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "transport")]
    public class SIPTransportDiagnosticsUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPTransportDiagnosticsUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Records the spans stopped on the SIP transport's source. Other tests running in
        /// parallel send on the same source, so callers filter by Call-ID.
        /// </summary>
        private static ActivityListener ListenForSpans(ConcurrentQueue<Activity> spans)
        {
            var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == SIPTransport.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = spans.Enqueue
            };
            ActivitySource.AddActivityListener(listener);
            return listener;
        }

        private static Activity[] SpansForCall(ConcurrentQueue<Activity> spans, string callID) =>
            spans.Where(x => (x.GetTagItem("sip.call_id") as string) == callID).ToArray();

        /// <summary>
        /// A request sent through the DNS resolving overload gets one span, not one per overload,
        /// with the message details, both end points and the send result.
        /// </summary>
        [Fact]
        public async Task SendRequestRecordsOneSpanWithResult()
        {
            var spans = new ConcurrentQueue<Activity>();
            using var listener = ListenForSpans(spans);
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            int peerPort = ((IPEndPoint)peer.Client.LocalEndPoint).Port;

            var transport = new SIPTransport();
            transport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));

            try
            {
                var options = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, SIPURI.ParseSIPURI($"sip:127.0.0.1:{peerPort}"));

                var result = await transport.SendRequestAsync(options);

                Assert.Equal(SocketError.Success, result);
                Assert.Null(Activity.Current);

                var span = Assert.Single(SpansForCall(spans, options.Header.CallId));
                logger.LogDebug("Span {Name} {Tags}.", span.DisplayName, string.Join(", ", span.TagObjects.Select(x => $"{x.Key}={x.Value}")));

                Assert.Equal("SIP send OPTIONS", span.DisplayName);
                Assert.Equal(ActivityKind.Producer, span.Kind);
                Assert.Equal(ActivityStatusCode.Unset, span.Status);
                Assert.Equal("OPTIONS", span.GetTagItem("sip.cseq_method"));
                Assert.Equal("udp", span.GetTagItem("network.transport"));
                Assert.Equal(peerPort, span.GetTagItem("network.peer.port"));
                Assert.Equal(nameof(SocketError.Success), span.GetTagItem("sip.send_result"));
            }
            finally
            {
                transport.Shutdown();
            }
        }

        /// <summary>
        /// A send that throws still throws to the caller, and its span is marked as an error.
        /// </summary>
        [Fact]
        public async Task FailedSendRecordsErrorSpan()
        {
            var spans = new ConcurrentQueue<Activity>();
            using var listener = ListenForSpans(spans);

            var transport = new SIPTransport();
            transport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));

            try
            {
                var options = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, SIPURI.ParseSIPURI("sip:127.0.0.1:5060"));
                var okResponse = SIPResponse.GetResponse(options, SIPResponseStatusCodesEnum.Ok, null);

                // There is no TCP channel to send the response on.
                var noChannel = new SIPEndPoint(SIPProtocolsEnum.tcp, new IPEndPoint(IPAddress.Loopback, 5060));
                await Assert.ThrowsAsync<ApplicationException>(() => transport.SendResponseAsync(noChannel, okResponse));

                var span = Assert.Single(SpansForCall(spans, options.Header.CallId));

                Assert.Equal("SIP send 200", span.DisplayName);
                Assert.Equal(ActivityStatusCode.Error, span.Status);
                Assert.Equal(200, span.GetTagItem("sip.status_code"));
                Assert.Equal(typeof(ApplicationException).FullName, span.GetTagItem("exception.type"));
            }
            finally
            {
                transport.Shutdown();
            }
        }
    }
}
