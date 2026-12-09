//-----------------------------------------------------------------------------
// Filename: SdesMidExtension.cs
//
// Description: The MID RTP header extension, urn:ietf:params:rtp-hdrext:sdes:mid,
// from RFC 9143 Section 15.2. It carries the identification-tag (the a=mid value)
// of the m= section an RTP stream belongs to, so a receiver can match bundled
// streams to m= sections.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 09 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Text;

namespace SIPSorcery.Net
{
    /// <summary>
    /// The MID RTP header extension (RFC 9143 Section 15.2, RFC 7941). Its data is the
    /// identification-tag of the m= section the RTP stream belongs to.
    /// </summary>
    /// <remarks>
    /// Only the one-byte form (RFC 8285 Section 4.2) is written, which carries 1 to 16 bytes
    /// with an ID from 1 to 14. Both forms are read.
    /// </remarks>
    public class SdesMidExtension : RTPHeaderExtension
    {
        public const string RTP_HEADER_EXTENSION_URI = "urn:ietf:params:rtp-hdrext:sdes:mid";

        /// <summary>
        /// The most data bytes a one-byte header extension element can carry.
        /// </summary>
        internal const int MAX_ONE_BYTE_DATA_LENGTH = 16;

        /// <summary>
        /// The largest ID a one-byte header extension element can have.
        /// </summary>
        internal const int MAX_ONE_BYTE_ID = 14;

        /// <summary>
        /// The identification-tag to send. Null if none has been set.
        /// </summary>
        public string Mid { get; private set; }

        /// <param name="id">The negotiated header extension ID.</param>
        public SdesMidExtension(int id)
            : base(id, RTP_HEADER_EXTENSION_URI, 0, RTPHeaderExtensionType.OneByte, SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video)
        { }

        /// <summary>
        /// Sets the identification-tag to send.
        /// </summary>
        /// <param name="value">The identification-tag as a string.</param>
        public override void Set(object value)
        {
            if (value is string mid)
            {
                Mid = mid;
            }
        }

        /// <summary>
        /// The one-byte header extension element for the identification-tag. Null if there is no
        /// identification-tag, or it or the ID don't fit the one-byte form.
        /// </summary>
        public override byte[] Marshal()
        {
            if (!CanMarshal(Id, Mid))
            {
                return null;
            }

            var mid = Encoding.UTF8.GetBytes(Mid);
            var element = new byte[mid.Length + 1];
            element[0] = (byte)((Id << 4) | (mid.Length - 1));
            mid.CopyTo(element, 1);
            return element;
        }

        /// <summary>
        /// Reads the identification-tag from the data of a received header extension element.
        /// </summary>
        /// <returns>The identification-tag, or null if the element was empty.</returns>
        public override object Unmarshal(RTPHeader header, byte[] data)
        {
            return GetMid(data);
        }

        /// <summary>
        /// Whether an element with the given ID and identification-tag can be written in the one-byte form.
        /// </summary>
        internal static bool CanMarshal(int id, string mid)
        {
            if (id < 1 || id > MAX_ONE_BYTE_ID || string.IsNullOrEmpty(mid))
            {
                return false;
            }

            return Encoding.UTF8.GetByteCount(mid) <= MAX_ONE_BYTE_DATA_LENGTH;
        }

        /// <summary>
        /// The identification-tag in a header extension element's data, or null if it's empty.
        /// </summary>
        internal static string GetMid(byte[] data)
        {
            return data == null || data.Length == 0 ? null : Encoding.UTF8.GetString(data);
        }
    }
}
