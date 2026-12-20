//-----------------------------------------------------------------------------
// Filename: DtmfToneDetector.cs
//
// Description: Tells which of the RTP event packets received start a new DTMF tone.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using SIPSorcery.Net;

namespace SIPSorcery.SIP.App
{
    /// <summary>
    /// A tone is sent as a series of RTP event packets, the last one usually three times, and any of them can be lost.
    /// All of them have the RTP timestamp at which the tone started (RFC 4733 section 2.5.1.2), which is what tells one
    /// tone from the next, except that some senders wrongly advance it with every packet.
    /// </summary>
    internal sealed class DtmfToneDetector
    {
        // An older packet this far behind is a late one. Further than that the sender has restarted its numbering.
        private const int MAX_LATE_PACKETS = 100;

        private bool _hasTone;          // Whether the fields below hold a tone.
        private bool _isInProgress;     // Whether no end packet has been received for it yet.
        private uint _ssrc;
        private ushort _sequenceNumber; // Of the last packet received for it, as the timestamp.
        private uint _timestamp;
        private byte _eventID;

        /// <summary>
        /// Records a received event packet.
        /// </summary>
        /// <returns>True if it is the first packet received of a tone, false if it is one more of the last tone.</returns>
        public bool IsNewTone(RTPEvent rtpEvent, RTPHeader header)
        {
            if (_hasTone && header.SyncSource == _ssrc &&
                unchecked((short)(header.SequenceNumber - _sequenceNumber)) is < 0 and >= -MAX_LATE_PACKETS)
            {
                // Of this tone or of one before it.
                return false;
            }

            bool isNew = !_hasTone || header.SyncSource != _ssrc || rtpEvent.EventID != _eventID ||
                (header.Timestamp != _timestamp && StartsAgain(rtpEvent, header));

            _hasTone = true;
            _isInProgress = !rtpEvent.EndOfEvent && (isNew || _isInProgress);
            _ssrc = header.SyncSource;
            _sequenceNumber = header.SequenceNumber;
            _timestamp = header.Timestamp;
            _eventID = rtpEvent.EventID;

            return isNew;
        }

        /// <summary>
        /// Whether a packet with the digit of the last tone but another timestamp is the same digit pressed again,
        /// rather than one more packet from a sender that advances the timestamp.
        /// </summary>
        private bool StartsAgain(RTPEvent rtpEvent, RTPHeader header)
        {
            if (header.MarkerBit == 1)
            {
                return true;
            }

            // After the end of the last tone, anything but a repeat of its end. A repeat follows at once, so its
            // timestamp can't have advanced by the length of a tone, while that of the next tone has.
            return !_isInProgress && (!rtpEvent.EndOfEvent || unchecked(header.Timestamp - _timestamp) >= rtpEvent.Duration);
        }
    }
}
