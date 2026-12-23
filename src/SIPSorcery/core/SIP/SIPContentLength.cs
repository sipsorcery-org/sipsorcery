//-----------------------------------------------------------------------------
// Filename: SIPContentLength.cs
//
// Description: Reads the Content-Length from a SIP message's header lines.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SIPSorcery.SIP
{
    /// <summary>
    /// The only place a Content-Length is read. It decides where a message ends on a stream and is what the parsed
    /// header shows. If those two were to differ a message's body could be processed as another message, see
    /// GHSA-8925-rw59-xv73.
    /// </summary>
    internal static class SIPContentLength
    {
        /// <summary>
        /// The transport refuses any message longer than this, so a larger Content-Length can only describe a
        /// message that would never be delivered.
        /// </summary>
        private const int MAX_VALUE = SIPConstants.SIP_MAXIMUM_RECEIVE_LENGTH;

        private static readonly char[] m_lineEndChars = { '\r', '\n' };

        /// <summary>
        /// The lines are split on CRLF, so any CR or LF left in one is by itself. That doesn't end a header, but other
        /// software may think it does and see a Content-Length that isn't one here.
        /// </summary>
        private static readonly Regex m_hiddenHeader = new Regex(
            $@"[\r\n][ \t]*({SIPHeaders.SIP_HEADER_CONTENTLENGTH}|{SIPHeaders.SIP_COMPACTHEADER_CONTENTLENGTH})[ \t]*:",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Gets the Content-Length.
        /// </summary>
        /// <param name="headerLines">The header lines, as returned by <see cref="SIPHeader.SplitHeaders"/>.</param>
        /// <param name="contentLength">The value, or 0 if there is no Content-Length.</param>
        /// <param name="error">If the result is false, the reason.</param>
        /// <returns>False if the length can't be relied on: it's not a number, it's too large, or there is more than
        /// one and they differ.</returns>
        internal static bool TryGet(IReadOnlyList<string> headerLines, out int contentLength, out string error)
        {
            contentLength = 0;
            error = null;

            bool isFound = false;
            string name = null;
            int firstLine = 0;
            int delimiterIndex = -1;

            // One more pass than there are lines, as a header is complete only when the next one starts.
            for (int i = 0; i <= headerLines.Count; i++)
            {
                string line = (i < headerLines.Count) ? headerLines[i] : null;

                if (line != null)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    if (line.IndexOfAny(m_lineEndChars) != -1 && m_hiddenHeader.IsMatch(line))
                    {
                        error = "The Content-Length header follows a CR or LF that is not a line end.";
                        contentLength = 0;
                        return false;
                    }

                    if (line[0] == ' ' && name != null)
                    {
                        // A continuation line that SplitHeaders hasn't joined to the one before.
                        continue;
                    }
                }

                if (name != null && IsContentLength(name))
                {
                    string header = string.Concat(headerLines.Skip(firstLine).Take(i - firstLine));

                    if (!TryParseValue(header.Substring(delimiterIndex + 1), out int parsed))
                    {
                        error = $"The Content-Length header is not a number from 0 to {MAX_VALUE}.";
                    }
                    else if (isFound && parsed != contentLength)
                    {
                        error = "There is more than one Content-Length header and their values differ.";
                    }

                    if (error != null)
                    {
                        contentLength = 0;
                        return false;
                    }

                    isFound = true;
                    contentLength = parsed;
                }

                firstLine = i;
                delimiterIndex = (line != null) ? line.IndexOf(SIPConstants.HEADER_DELIMITER_CHAR) : -1;
                name = (delimiterIndex != -1) ? line.Substring(0, delimiterIndex).Trim() : null;
            }

            return true;
        }

        private static bool IsContentLength(string name) =>
            string.Equals(name, SIPHeaders.SIP_HEADER_CONTENTLENGTH, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, SIPHeaders.SIP_COMPACTHEADER_CONTENTLENGTH, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Parses the value, which RFC 3261 section 25.1 says is digits only.
        /// </summary>
        private static bool TryParseValue(string value, out int result)
        {
            result = 0;
            value = value.Trim();

            foreach (char c in value)
            {
                if (c < '0' || c > '9')
                {
                    return false;
                }

                // Checked for every digit, so that no number of them can overflow. See GHSA-j5j8-rhcm-7fp9.
                result = result * 10 + (c - '0');
                if (result > MAX_VALUE)
                {
                    return false;
                }
            }

            return value.Length > 0;
        }
    }
}
