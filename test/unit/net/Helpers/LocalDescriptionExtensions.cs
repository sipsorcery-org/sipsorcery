//-----------------------------------------------------------------------------
// Filename: LocalDescriptionExtensions.cs
//
// Description: Creates an offer or answer and sets it as the session's own, as
// SIPUserAgent does before it sends one: IMediaSession's CreateOffer and
// CreateAnswer change nothing until the SDP is set with SetLocalDescription.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Net;
using SIPSorcery.SIP.App;
using Xunit;

namespace SIPSorcery.Net.UnitTests.Helpers
{
    public static class LocalDescriptionExtensions
    {
        /// <summary>
        /// Creates an offer and sets it as the session's own, as it is before it's sent.
        /// </summary>
        /// <returns>The offer, or null if the session has nothing to offer.</returns>
        public static SDP CreateAndSetOffer(this IMediaSession session, IPAddress connectionAddress = null)
        {
            var offer = session.CreateOffer(connectionAddress);

            if (offer != null)
            {
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, offer));
            }

            return offer;
        }

        /// <summary>
        /// Creates an answer to the remote offer and sets it as the session's own, as it is before it's sent.
        /// </summary>
        /// <returns>The answer.</returns>
        public static SDP CreateAndSetAnswer(this IMediaSession session, IPAddress connectionAddress = null)
        {
            var answer = session.CreateAnswer(connectionAddress);

            if (answer != null)
            {
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.answer, answer));
            }

            return answer;
        }
    }
}
