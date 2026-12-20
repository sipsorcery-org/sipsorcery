//-----------------------------------------------------------------------------
// Filename: DtmfSendUnitTest.cs
//
// Description: Unit tests for the RTP event packets sent for a DTMF tone.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class DtmfSendUnitTest
    {
        private const uint START_TIMESTAMP = 5000;
        private const ushort TOTAL_DURATION = 1200;

        /// <summary>
        /// A tone has one timestamp whatever happens to the track's, and it always ends, also when it's cut short.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SendDtmfEvent_HasOneTimestampAndAnEnd(bool cancel)
        {
            using var channel = new RTPChannel(false, IPAddress.Loopback);
            using var cts = new CancellationTokenSource();
            var sent = new List<(RTPHeader Header, RTPEvent Event)>();

            var stream = new AudioStream(new RtpSessionConfig(), 0);
            var formats = new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA),
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 101, SDP.TELEPHONE_EVENT_ATTRIBUTE, 8000)
            };
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, formats, MediaStreamStatusEnum.SendRecv) { Timestamp = START_TIMESTAMP };
            stream.RemoteTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, true, formats, MediaStreamStatusEnum.SendRecv);
            stream.DestinationEndPoint = channel.RTPLocalEndPoint;
            stream.AddRtpChannel(channel);
            stream.SetSecurityContext(Capture, Capture, Capture, Capture);

            await stream.SendDtmfEvent(new RTPEvent(5, false, RTPEvent.DEFAULT_VOLUME, TOTAL_DURATION, 101), cts.Token, samplePeriod: 20);

            Assert.All(sent, x => Assert.Equal(START_TIMESTAMP, x.Header.Timestamp));
            Assert.Equal(1, sent[0].Header.MarkerBit);
            Assert.All(sent.Skip(1), x => Assert.Equal(0, x.Header.MarkerBit));

            var end = sent.Skip(sent.Count - RTPEvent.DUPLICATE_COUNT).ToList();
            Assert.All(end, x => Assert.True(x.Event.EndOfEvent));
            Assert.All(sent.Take(sent.Count - end.Count), x => Assert.False(x.Event.EndOfEvent));
            Assert.Single(end.Select(x => x.Event.Duration).Distinct());
            Assert.Equal(cancel, end[0].Event.Duration < TOTAL_DURATION);

            int Capture(byte[] payload, int length, out int outLength)
            {
                outLength = length;
                var header = new RTPHeader(payload);
                sent.Add((header, new RTPEvent(payload.Skip(header.Length).Take(RTPEvent.DTMF_PACKET_LENGTH).ToArray())));
                stream.LocalTrack.Timestamp++;  // As if something else moved it on.

                if (cancel && sent.Count == RTPEvent.DUPLICATE_COUNT + 1)
                {
                    cts.Cancel();
                }
                return 0;
            }
        }
    }
}
