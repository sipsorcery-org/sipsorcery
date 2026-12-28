//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionStreamOrderUnitTest.cs
//
// Description: Tests that a peer connection's transceivers and track events are
// for its audio and video streams, in the order of their m-lines, with more
// than one stream of a kind and with text, which has no transceiver.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionStreamOrderUnitTest
    {
        // The peer connections have videoAsPrimary, as the primary stream is there from the start, ahead of the rest.
        private static readonly SDPMediaTypesEnum[] _kinds =
        {
            SDPMediaTypesEnum.video, SDPMediaTypesEnum.text, SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video,
        };

        private static readonly SDPMediaTypesEnum[] _kindsWithoutText =
        {
            SDPMediaTypesEnum.video, SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video,
        };

        private static void AddTracks(RTCPeerConnection pc)
        {
            foreach (var kind in _kinds)
            {
                var format = kind == SDPMediaTypesEnum.audio ? new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) :
                    kind == SDPMediaTypesEnum.video ? new SDPAudioVideoMediaFormat(kind, 96, "VP8", 90000) :
                    new SDPAudioVideoMediaFormat(kind, 98, "t140", 1000);
                pc.addTrack(new MediaStreamTrack(kind, false, new List<SDPAudioVideoMediaFormat> { format }));
            }
        }

        [Fact]
        public void TransceiversAreInMLineOrderWithoutText()
        {
            using (var pc = new RTCPeerConnection(null, videoAsPrimary: true))
            {
                AddTracks(pc);

                Assert.Equal(_kindsWithoutText, pc.getTransceivers().Select(x => x.Stream.MediaType));
                Assert.Equal(new[] { 0, 0, 1 }, pc.getTransceivers().Select(x => x.Stream.Index));
            }
        }

        [Fact]
        public void TrackEventsAreInMLineOrderWithoutText()
        {
            using (var offerer = new RTCPeerConnection(null, videoAsPrimary: true))
            using (var answerer = new RTCPeerConnection(null, videoAsPrimary: true))
            {
                AddTracks(offerer);
                var raised = new List<SDPMediaTypesEnum>();
                answerer.ontrack += e => raised.Add(e.track.Kind);

                Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offerer.createOffer()));

                Assert.Equal(_kindsWithoutText, raised);
            }
        }
    }
}
