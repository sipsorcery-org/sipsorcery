//-----------------------------------------------------------------------------
// Filename: SdpText.cs
//
// Description: Changes to an SDP's text for the golden tests' re-offers. The
// CLI's tests compile it too, with the corpus.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created, in SdpGolden.cs.
// 21 Dec 2026  Aaron Clauson   A file of its own, for the CLI's tests.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Text.RegularExpressions;

namespace SIPSorcery.Net.UnitTests.Golden
{
    internal static class SdpText
    {
        /// <summary>
        /// Sets the version on the o= line of an SDP, for a re-offer, with its lines ending in LF so a
        /// test can change a line or two with string replacements whatever the checkout's line endings.
        /// </summary>
        public static string WithVersion(string sdp, long version)
            => Regex.Replace(sdp.Replace("\r\n", "\n"), @"^(o=\S+ \S+ )\d+", m => m.Groups[1].Value + version, RegexOptions.Multiline);
    }
}
