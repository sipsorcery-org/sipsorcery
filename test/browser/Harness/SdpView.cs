//-----------------------------------------------------------------------------
// Filename: SdpView.cs
//
// Description: A plain reading of an SDP's text for the tests' checks.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;

namespace SIPSorcery.BrowserTests
{
    /// <summary>One m= section as its text says it.</summary>
    public sealed record SdpSection(int Index, string Kind, int Port, string Proto, IReadOnlyList<string> Formats,
        string? Mid, string? Direction, string? IceUfrag, string? Setup, IReadOnlyDictionary<string, string> Rtpmaps,
        IReadOnlyList<string> Lines)
    {
        public bool Rejected => Port == 0;

        /// <summary>The payload type the description maps a codec name to (case insensitive), if any.</summary>
        public string? PayloadTypeOf(string codec) =>
            Rtpmaps.FirstOrDefault(kv => kv.Value.StartsWith(codec + "/", StringComparison.OrdinalIgnoreCase)).Key;
    }

    /// <summary>
    /// Reads SDP text line by line, without SIPSorcery's parser: an interop test shouldn't judge the
    /// library's output with the library's own reading of it.
    /// </summary>
    public sealed class SdpView
    {
        public string Text { get; }
        public string? SessionIceUfrag { get; }
        public string? SessionSetup { get; }
        public IReadOnlyList<string> BundleMids { get; }
        public IReadOnlyList<SdpSection> Sections { get; }

        public SdpView(string sdp)
        {
            Text = sdp;
            var lines = sdp.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();

            var session = lines.TakeWhile(l => !l.StartsWith("m=")).ToList();
            SessionIceUfrag = Attribute(session, "ice-ufrag");
            SessionSetup = Attribute(session, "setup");
            var group = Attribute(session, "group");
            BundleMids = group != null && group.StartsWith("BUNDLE")
                ? group.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList()
                : new List<string>();

            var sections = new List<SdpSection>();
            List<string>? current = null;
            foreach (var line in lines.SkipWhile(l => !l.StartsWith("m=")))
            {
                if (line.StartsWith("m="))
                {
                    if (current != null)
                    {
                        sections.Add(Section(sections.Count, current));
                    }
                    current = new List<string>();
                }
                current!.Add(line);
            }
            if (current != null)
            {
                sections.Add(Section(sections.Count, current));
            }
            Sections = sections;
        }

        private SdpSection Section(int index, List<string> lines)
        {
            var m = lines[0].Substring(2).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var rtpmaps = new Dictionary<string, string>();
            foreach (var rtpmap in lines.Where(l => l.StartsWith("a=rtpmap:")))
            {
                var parts = rtpmap.Substring("a=rtpmap:".Length).Split(' ', 2);
                if (parts.Length == 2)
                {
                    rtpmaps[parts[0]] = parts[1];
                }
            }

            string? direction = lines.Select(l => l.Length > 2 ? l.Substring(2) : l)
                .FirstOrDefault(a => a is "sendrecv" or "sendonly" or "recvonly" or "inactive");

            return new SdpSection(index, m[0], int.Parse(m[1]), m[2], m.Skip(3).ToList(),
                Attribute(lines, "mid"), direction,
                Attribute(lines, "ice-ufrag") ?? SessionIceUfrag,
                Attribute(lines, "setup") ?? SessionSetup,
                rtpmaps, lines);
        }

        private static string? Attribute(IEnumerable<string> lines, string name)
        {
            string prefix = $"a={name}:";
            return lines.FirstOrDefault(l => l.StartsWith(prefix))?.Substring(prefix.Length).Trim();
        }

        public IEnumerable<SdpSection> OfKind(string kind) => Sections.Where(s => s.Kind == kind);

        public override string ToString() => Text;
    }
}
