//-----------------------------------------------------------------------------
// Filename: DataChannelReliabilityTests.cs
//
// Description: Partially reliable data channels (maxRetransmits, maxPacketLifeTime,
// ordered: false) between a browser and SIPSorcery: the settings reach the other
// side, and a message lost on a channel that doesn't retransmit stays lost
// without holding up the ones after it (PR-SCTP, RFC 3758).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026	Claude Code - Opus 5.5	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SIPSorcery.Net;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    public class DataChannelReliabilityTests : BrowserTestBase
    {
        private const string LABEL = "lossy";

        private const int MESSAGE_COUNT = 100;

        /// <summary>
        /// About one message to a packet. SIPSorcery sends each in a packet of its own; Chrome fills packets,
        /// splitting a message across two, so a packet it sends can hold the end of one message and the start
        /// of the next. The filter records every message with a chunk in a packet it drops.
        /// </summary>
        private const int MESSAGE_SIZE = 1000;

        /// <summary>
        /// How long to go on waiting once every message expected has arrived, for a retransmission of a
        /// dropped one that shouldn't come: longer than SCTP's one second minimum RTO (RFC 9260 section 16).
        /// </summary>
        private const int SETTLE_MILLISECONDS = 3000;

        /// <summary>The messages the filter drops the first packet of: 3, 13, 23 and so on, ten in all.</summary>
        private static bool Chosen(int number) => number % 10 == 3;

        private static readonly int[] AllChosen = Enumerable.Range(0, MESSAGE_COUNT).Where(Chosen).ToArray();

        public DataChannelReliabilityTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        public sealed record ChannelSettings(string Label, bool Ordered, int? MaxRetransmits, int? MaxPacketLifeTime)
        {
            public override string ToString() =>
                $"{Label} (ordered {Ordered}, maxRetransmits {MaxRetransmits?.ToString() ?? "null"}, maxPacketLifeTime {MaxPacketLifeTime?.ToString() ?? "null"})";
        }

        /// <summary>
        /// Channels opened with each kind of reliability arrive at the other side with the same settings: the
        /// DCEP OPEN carries the channel type and reliability parameter (RFC 8832 section 5.1). The browser and
        /// SIPSorcery agree on partial reliability when the association is set up (RFC 3758 section 3.3.1).
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task SettingsReachThePeer(Side opener)
        {
            var channels = new[]
            {
                new ChannelSettings("rexmit-unordered", false, 0, null),
                new ChannelSettings("rexmit-ordered", true, 3, null),
                new ChannelSettings("timed-unordered", false, null, 500),
                new ChannelSettings("timed-ordered", true, null, 1500),
                new ChannelSettings("reliable-unordered", false, null, null),
                new ChannelSettings("reliable", true, null, null)
            };

            var (sip, signalling) = Connect();
            foreach (var settings in channels)
            {
                await CreateChannelAsync(sip, opener, settings);
            }

            await signalling.NegotiateAsync(opener);
            await signalling.WaitConnectedAsync();

            foreach (var settings in channels)
            {
                await WaitOpenAsync(sip, signalling, settings.Label);
            }

            Assert.True(sip.Pc.sctp.RTCSctpAssociation.SupportsPartialReliability,
                "The browser and SIPSorcery didn't agree on partial reliability (Forward-TSN-Supported, RFC 3758 section 3.3.1).");

            foreach (var settings in channels)
            {
                var browser = Browser.ChannelInfo(settings.Label);
                var channel = sip.Channel(settings.Label)!;
                Output.WriteLine($"{settings}: browser ordered {browser.Ordered}, maxRetransmits {browser.MaxRetransmits}, maxPacketLifeTime {browser.MaxPacketLifeTime}; " +
                    $"SIPSorcery ordered {channel.ordered}, maxRetransmits {channel.maxRetransmits}, maxPacketLifeTime {channel.maxPacketLifeTime}.");

                Assert.True(settings == new ChannelSettings(settings.Label, browser.Ordered, browser.MaxRetransmits, browser.MaxPacketLifeTime),
                    $"The browser has {settings.Label} ordered {browser.Ordered}, maxRetransmits {browser.MaxRetransmits}, maxPacketLifeTime {browser.MaxPacketLifeTime}; opened as {settings}.");
                Assert.True(settings == new ChannelSettings(settings.Label, channel.ordered, channel.maxRetransmits, channel.maxPacketLifeTime),
                    $"SIPSorcery has {settings.Label} ordered {channel.ordered}, maxRetransmits {channel.maxRetransmits}, maxPacketLifeTime {channel.maxPacketLifeTime}; opened as {settings}.");
                Assert.Equal(channel.id, (ushort?)browser.Id);
            }
        }

        /// <summary>
        /// A channel that never retransmits (maxRetransmits 0), ordered or not. The first packet of every tenth
        /// message is dropped under SIPSorcery's SCTP: on the way out when SIPSorcery sends, testing its sender
        /// against the browser's receiver, and on the way in when the browser sends, testing the browser's
        /// sender against SIPSorcery's receiver. The sender gives each dropped message up instead of
        /// retransmitting it and tells the receiver with a FORWARD TSN (RFC 3758 section 3.5). Exactly the
        /// dropped messages are missing, and every other one arrives, in order on an ordered channel: there the
        /// receiver holds the messages after a gap until the FORWARD TSN says to skip it (section 3.6).
        /// </summary>
        [Theory]
        [InlineData(Side.Sipsorcery, false)]
        [InlineData(Side.Sipsorcery, true)]
        [InlineData(Side.Browser, false)]
        [InlineData(Side.Browser, true)]
        public async Task LostMessagesStayLost(Side sender, bool ordered)
        {
            var (sip, signalling) = Connect();
            var filter = await OpenLossyChannelAsync(sip, signalling, sender, new ChannelSettings(LABEL, ordered, 0, null));

            Send(sip, sender);

            var received = await ReceiveAsync(sip, signalling, sender, filter,
                () => AllChosen.All(filter.DroppedMessages.Contains) ? Enumerable.Range(0, MESSAGE_COUNT).Except(filter.DroppedMessages) : null);

            var dropped = filter.DroppedMessages;
            var expected = Enumerable.Range(0, MESSAGE_COUNT).Except(dropped).ToList();
            var retransmitted = received.Intersect(dropped).ToList();

            Assert.True(retransmitted.Count == 0,
                $"The {sender} retransmitted messages on a channel with maxRetransmits 0: [{string.Join(", ", retransmitted)}] arrived after their first packet was dropped.");
            AssertReceived(expected, received, ordered);
            if (sender == Side.Sipsorcery)
            {
                Assert.True(filter.ForwardTsnOut > 0, "SIPSorcery sent no FORWARD TSN for the messages it gave up.");
            }
            else
            {
                Assert.True(filter.ForwardTsnIn > 0, "The browser sent no FORWARD TSN for the messages it gave up.");
            }
            Assert.Equal(0, filter.IForwardTsnIn);
            AssertOpen(sip);
        }

        /// <summary>
        /// The control for <see cref="LostMessagesStayLost"/>: on a reliable, ordered channel with the same
        /// packets dropped, the sender retransmits every dropped message and all of them arrive, in order. No
        /// FORWARD TSN is needed.
        /// </summary>
        [Theory]
        [InlineData(Side.Sipsorcery)]
        [InlineData(Side.Browser)]
        public async Task ReliableChannelRecoversDroppedMessages(Side sender)
        {
            var (sip, signalling) = Connect();
            var filter = await OpenLossyChannelAsync(sip, signalling, sender, new ChannelSettings(LABEL, true, null, null));

            Send(sip, sender);

            var all = Enumerable.Range(0, MESSAGE_COUNT).ToList();
            var received = await ReceiveAsync(sip, signalling, sender, filter, () => all);

            Assert.Subset(filter.DroppedMessages.ToHashSet(), AllChosen.ToHashSet());
            AssertReceived(all, received, ordered: true);
            Assert.Equal(0, filter.ForwardTsnOut);
            Assert.Equal(0, filter.ForwardTsnIn);
            AssertOpen(sip);
        }

        private async Task CreateChannelAsync(SipPeer sip, Side opener, ChannelSettings settings)
        {
            if (opener == Side.Browser)
            {
                Browser.CreateDataChannel(settings.Label, settings.Ordered, settings.MaxRetransmits, settings.MaxPacketLifeTime);
            }
            else
            {
                await sip.CreateDataChannelAsync(settings.Label, new RTCDataChannelInit
                {
                    ordered = settings.Ordered,
                    maxRetransmits = (ushort?)settings.MaxRetransmits,
                    maxPacketLifeTime = (ushort?)settings.MaxPacketLifeTime
                });
            }
        }

        private async Task WaitOpenAsync(SipPeer sip, Signalling signalling, string label)
        {
            Browser.WaitForChannel(label);
            await signalling.UntilAsync(() => sip.Channel(label)?.readyState == RTCDataChannelState.open,
                () => $"SIPSorcery's data channel {label} is {sip.Channel(label)?.readyState.ToString() ?? "not announced"}.");
        }

        /// <summary>
        /// Connects with a data channel opened by the side that will send on it, and puts a packet filter under
        /// SIPSorcery's SCTP that drops in that direction. The filter starts dropping once the receive loop
        /// reads through it, so that every packet the test sends passes through it.
        /// </summary>
        private async Task<SctpPacketFilter> OpenLossyChannelAsync(SipPeer sip, Signalling signalling, Side sender, ChannelSettings settings)
        {
            await CreateChannelAsync(sip, sender, settings);
            await signalling.NegotiateAsync(sender);
            await signalling.WaitConnectedAsync();
            await WaitOpenAsync(sip, signalling, settings.Label);

            Assert.True(sip.Pc.sctp.RTCSctpAssociation.SupportsPartialReliability,
                "The browser and SIPSorcery didn't agree on partial reliability (Forward-TSN-Supported, RFC 3758 section 3.3.1).");

            var filter = SctpPacketFilter.Install(sip.Pc, dropOutgoing: sender == Side.Sipsorcery);
            await signalling.UntilAsync(() => filter.Receiving, () => "SIPSorcery's SCTP receive loop isn't reading through the filter.", 3000);
            filter.DropMessage = Chosen;
            Output.WriteLine($"Channel {settings}, sent by {sender}; dropping the first packet of messages {string.Join(", ", AllChosen)}.");
            return filter;
        }

        private void Send(SipPeer sip, Side sender)
        {
            if (sender == Side.Browser)
            {
                Browser.SendNumbered(LABEL, MESSAGE_COUNT, MESSAGE_SIZE);
            }
            else
            {
                var channel = sip.Channel(LABEL)!;
                for (int i = 0; i < MESSAGE_COUNT; i++)
                {
                    channel.send(SctpPacketFilter.Format(i, MESSAGE_SIZE));
                }
            }
        }

        /// <summary>The numbers of the messages the receiving side has had, in the order they arrived.</summary>
        private List<int> Received(SipPeer sip, Side sender)
        {
            var messages = sender == Side.Browser ? sip.Messages(LABEL) : Browser.Messages(LABEL);
            return messages.Select(m => SctpPacketFilter.Parse(m) ?? -1).ToList();
        }

        /// <summary>
        /// Waits until every message <paramref name="expected"/> gives has arrived (it gives null while that
        /// isn't known yet), then for <see cref="SETTLE_MILLISECONDS"/> more, for anything that shouldn't come.
        /// </summary>
        private async Task<List<int>> ReceiveAsync(SipPeer sip, Signalling signalling, Side sender, SctpPacketFilter filter, Func<IEnumerable<int>?> expected)
        {
            await signalling.UntilAsync(
                () => expected() is IEnumerable<int> wanted && !wanted.Except(Received(sip, sender)).Any(),
                () =>
                {
                    var received = Received(sip, sender);
                    var missing = (expected() ?? Enumerable.Range(0, MESSAGE_COUNT)).Except(received).ToList();
                    return $"The {Signalling.Other(sender)} received {received.Count} of {MESSAGE_COUNT} messages; missing [{string.Join(", ", missing)}]. " +
                        $"Dropped [{string.Join(", ", filter.DroppedMessages)}]; FORWARD TSN out {filter.ForwardTsnOut}, in {filter.ForwardTsnIn}.";
                },
                30000);

            await signalling.RunAsync(SETTLE_MILLISECONDS);

            var result = Received(sip, sender);
            Output.WriteLine("Packets dropped:\n  " + string.Join("\n  ", filter.DropLog));
            Output.WriteLine($"Dropped [{string.Join(", ", filter.DroppedMessages)}]. The {Signalling.Other(sender)} received {result.Count} messages: [{string.Join(", ", result)}]. " +
                $"FORWARD TSN out {filter.ForwardTsnOut}, in {filter.ForwardTsnIn}, I-FORWARD-TSN in {filter.IForwardTsnIn}.");
            return result;
        }

        private static void AssertReceived(IReadOnlyList<int> expected, IReadOnlyList<int> received, bool ordered)
        {
            var duplicates = received.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.True(duplicates.Count == 0, $"Messages arrived more than once: [{string.Join(", ", duplicates)}].");
            Assert.Equal(expected.OrderBy(n => n), received.OrderBy(n => n));
            if (ordered)
            {
                Assert.True(received.SequenceEqual(received.OrderBy(n => n)),
                    $"An ordered channel delivered messages out of order: [{string.Join(", ", received)}].");
            }
        }

        private void AssertOpen(SipPeer sip)
        {
            Assert.Equal("open", Browser.ChannelInfo(LABEL).ReadyState);
            Assert.Equal(RTCDataChannelState.open, sip.Channel(LABEL)!.readyState);
        }
    }
}
