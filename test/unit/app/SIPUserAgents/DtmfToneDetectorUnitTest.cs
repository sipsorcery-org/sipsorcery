//-----------------------------------------------------------------------------
// Filename: DtmfToneDetectorUnitTest.cs
//
// Description: Unit tests for telling one DTMF tone from the next.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using SIPSorcery.Net;
using Xunit;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class DtmfToneDetectorUnitTest
    {
        // One packet per entry: the digit, the RTP timestamp it has, M for the marker bit, E for the end of the tone and L for
        // a packet that arrives late, having been sent before the one it follows here.
        [Theory]
        [InlineData("5@100M 5@100 5@100 5@100E 5@100E 5@100E", "5")]                        // As RFC 4733 says.
        [InlineData("5@100M 5@100E 5@100E 5@100E 5@9000M 5@9000E", "55")]                   // The same digit twice.
        [InlineData("5@100M 5@100 6@9000M 6@9000E", "56")]                                  // The end packets lost.
        [InlineData("5@100M 5@100 5@9000M 5@9000E", "55")]                                  // The same, with one digit.
        [InlineData("5@100M 5@100E 5@9000 5@9000E", "55")]                                  // The first packet lost.
        [InlineData("5@100M 5@100E 5@9000E 5@9000E", "55")]                                 // All but the end packets lost.
        [InlineData("5@100ME", "5")]                                                        // A single packet.
        [InlineData("5@100M 5@260 5@420 5@580E 5@740E 5@900E", "5")]                        // The timestamp advances.
        [InlineData("5@100M 5@260 5@420E 5@420E 5@9000M 5@9160 5@9320E", "55")]
        [InlineData("5@4294967000M 5@4294967000E 5@4294967000E 5@9000M 5@9000E", "55")]     // The timestamp wraps.
        [InlineData("5@100M 5@100E 5@100E 6@9000M 5@100EL 6@9000 6@9000E", "56")]           // The end packet late.
        [InlineData("5@100M 5@100E 5@100E 5@9000M 5@100EL 5@9000 5@9000E", "55")]
        [InlineData("5@100M 5@260 5@580E 5@420EL 5@740E", "5")]
        public void IsNewTone_IsTrueOncePerTone(string packets, string expected)
        {
            foreach (uint ssrc in new uint[] { 0x1234, 0 }) // Zero is a valid SSRC.
            {
                var detector = new DtmfToneDetector();
                Assert.Equal(expected, string.Concat(Parse(packets, ssrc).Where(x => detector.IsNewTone(x.Event, x.Header)).Select(x => x.Event.EventID)));
            }
        }

        /// <summary>
        /// The same through a user agent on a call: one OnDtmfTone for each key pressed.
        /// </summary>
        [Theory]
        [InlineData("5@100M 5@100 5@100 5@100E 5@100E 5@100E", "5")]
        [InlineData("5@100M 5@100 6@9000M 6@9000E", "56")]                                  // The end packets lost.
        [InlineData("5@100M 5@100E 5@100E 6@9000M 5@100EL 6@9000 6@9000E", "56")]           // The end packet late.
        public async Task OnDtmfTone_IsRaisedOncePerTone(string packets, string expected)
        {
            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6094);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            string tones = string.Empty;
            agent.OnDtmfTone += (key, duration) => tones += key;

            try
            {
                var (_, mediaSession) = await SIPUserAgentSingleCallUnitTest.EstablishDialogAsync(agent, channel, channelEndPoint);

                foreach (var (rtpEvent, header) in Parse(packets, ssrc: 0x1234))
                {
                    mediaSession.RaiseRtpEvent(rtpEvent, header);
                }

                Assert.Equal(expected, tones);
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        private static IEnumerable<(RTPEvent Event, RTPHeader Header)> Parse(string packets, uint ssrc)
        {
            ushort sequenceNumber = 65530; // Wraps on the way.

            foreach (string packet in packets.Split(' '))
            {
                string timestamp = packet.Substring(2).TrimEnd('M', 'E', 'L');
                string flags = packet.Substring(2 + timestamp.Length);
                sequenceNumber += 2;
                yield return (
                    new RTPEvent((byte)(packet[0] - '0'), flags.Contains("E"), RTPEvent.DEFAULT_VOLUME, 1200, 101) { Duration = 1200 },
                    new RTPHeader((ushort)(flags.Contains("L") ? sequenceNumber - 3 : sequenceNumber), uint.Parse(timestamp), ssrc)
                    {
                        MarkerBit = flags.Contains("M") ? 1 : 0
                    });
            }
        }

        [Fact]
        public void IsNewTone_AnotherSource_IsANewTone()
        {
            var detector = new DtmfToneDetector();
            var rtpEvent = new RTPEvent(5, false, RTPEvent.DEFAULT_VOLUME, 1200, 101);

            Assert.True(detector.IsNewTone(rtpEvent, new RTPHeader(1, 100, 1)));
            Assert.True(detector.IsNewTone(rtpEvent, new RTPHeader(1, 100, 2)));
        }
    }
}
