//-----------------------------------------------------------------------------
// Filename: MediaStream.Counters.cs
//
// Description: The counts of the RTP packets a media stream has sent and
// received, for diagnostics.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace SIPSorcery.Net
{
    public partial class MediaStream
    {
        /// <summary>
        /// Counts the stream's packets, or null until something asks for the counts: most streams are never asked,
        /// and then a packet costs only the check for null.
        /// </summary>
        private volatile RtpPacketCounter _packetCounter;

        /// <summary>
        /// Takes a copy of the counts of the RTP packets the stream has sent and received, by payload type and header
        /// extension ID, for diagnostics such as the SDP inspector. The counting starts with the first call, which
        /// returns zeros, so call it before the media starts to have all of it.
        /// </summary>
        [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
        public RtpStreamCounters GetCounters()
        {
            if (_packetCounter == null)
            {
#pragma warning disable CS0420 // The compare exchange is itself volatile.
                Interlocked.CompareExchange(ref _packetCounter, new RtpPacketCounter(), null);
#pragma warning restore CS0420
            }

            return _packetCounter.Copy();
        }
    }
}
