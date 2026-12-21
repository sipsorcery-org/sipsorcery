//-----------------------------------------------------------------------------
// Filename: SdpTraceRedactor.cs
//
// Description: Takes what identifies people and their networks out of an SDP
// trace, so it can go into a public issue: IP addresses, ICE credentials,
// DTLS fingerprints, SDES keys, CNAMEs, the user in an o= line or a SIP URI,
// and e=, p= and u= lines. Each value is replaced the same way everywhere in
// the trace, so what changed between two descriptions still shows (an ICE
// restart's new credentials, a new address), and the replacements keep the
// SDP well formed: addresses come from the documentation ranges (RFC 5737,
// RFC 3849), a fingerprint keeps its algorithm and length, a key its length.
// 0.0.0.0, ::, and the loopback addresses mean something and are kept.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 3.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed partial class SdpTraceRedactor
{
    /// <summary>The IPv4 documentation ranges (RFC 5737) addresses are mapped into, in turn.</summary>
    private static readonly string[] _ipv4Ranges = { "192.0.2.", "198.51.100.", "203.0.113." };

    private readonly Dictionary<string, string> _addresses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _ufrags = new();
    private readonly Dictionary<string, string> _passwords = new();
    private readonly Dictionary<string, string> _fingerprints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _keys = new();
    private readonly Dictionary<string, string> _cnames = new();
    private readonly Dictionary<string, string> _users = new();
    private int _ipv4Count;
    private int _ipv6Count;

    /// <summary>
    /// Redacts every string in a trace event, in place. A property named cname holds a bare CNAME; one named at
    /// holds a time, and is left as it is.
    /// </summary>
    public void Redact(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(x => x.Key).ToList())
                {
                    if (obj[name] is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        obj[name] = name switch
                        {
                            "at" => text,
                            "cname" => Map(_cnames, text, n => $"cname{n}"),
                            _ => Redact(text),
                        };
                    }
                    else
                    {
                        Redact(obj[name]);
                    }
                }
                break;

            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        array[i] = Redact(text);
                    }
                    else
                    {
                        Redact(array[i]);
                    }
                }
                break;
        }
    }

    /// <summary>
    /// Redacts a text: an SDP, a failure reason, a note. Each line is read as an SDP line, and addresses and SIP
    /// URIs are redacted wherever they are.
    /// </summary>
    public string Redact(string text)
    {
        var lines = text.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            bool cr = lines[i].EndsWith('\r');
            var line = RedactLine(cr ? lines[i][..^1] : lines[i]);
            line = SipUserRegex().Replace(line, x => x.Groups["scheme"].Value + ":");
            line = TelRegex().Replace(line, "tel:redacted");
            line = Ipv6Regex().Replace(line, x => Address(x.Value));
            line = Ipv4Regex().Replace(line, x => Address(x.Value));
            lines[i] = cr ? line + "\r" : line;
        }

        return string.Join('\n', lines);
    }

    private string RedactLine(string line)
    {
        if (line.StartsWith("a=ice-ufrag:", StringComparison.Ordinal))
        {
            return "a=ice-ufrag:" + Ufrag(line["a=ice-ufrag:".Length..].Trim());
        }
        else if (line.StartsWith("a=ice-pwd:", StringComparison.Ordinal))
        {
            return "a=ice-pwd:" + Map(_passwords, line["a=ice-pwd:".Length..].Trim(), n => $"redactedpassword{n:D8}");
        }
        else if (line.StartsWith("a=fingerprint:", StringComparison.Ordinal))
        {
            var parts = line["a=fingerprint:".Length..].Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2 ? $"a=fingerprint:{parts[0]} {Fingerprint(parts[1])}" : line;
        }
        else if (line.StartsWith("a=crypto:", StringComparison.Ordinal))
        {
            return InlineKeyRegex().Replace(line, x => "inline:" + Key(x.Groups["key"].Value));
        }
        else if (line.StartsWith("a=candidate:", StringComparison.Ordinal))
        {
            return CandidateUfragRegex().Replace(line, x => " ufrag " + Ufrag(x.Groups["ufrag"].Value));
        }
        else if (line.StartsWith("a=ssrc:", StringComparison.Ordinal))
        {
            return CnameRegex().Replace(line, x => "cname:" + Map(_cnames, x.Groups["cname"].Value, n => $"cname{n}"));
        }
        else if (line.StartsWith("o=", StringComparison.Ordinal))
        {
            int space = line.IndexOf(' ');
            var user = space > 2 ? line[2..space] : null;
            return user == null || user == "-" ? line : "o=" + Map(_users, user, n => $"user{n}") + line[space..];
        }
        else if (line.StartsWith("e=", StringComparison.Ordinal) || line.StartsWith("p=", StringComparison.Ordinal) ||
            line.StartsWith("u=", StringComparison.Ordinal) || line.StartsWith("k=", StringComparison.Ordinal))
        {
            return line[..2] + "redacted";
        }

        return line;
    }

    private string Ufrag(string ufrag) => Map(_ufrags, ufrag, n => $"ufrag{n}");

    /// <summary>
    /// An address from the documentation ranges, the same one each time. 0.0.0.0, ::, and loopback addresses are
    /// kept, and so is anything that turns out not to be an address.
    /// </summary>
    private string Address(string text)
    {
        if (!IPAddress.TryParse(text, out var address) ||
            (address.AddressFamily == AddressFamily.InterNetworkV6 && !text.Contains("::") && text.Count(x => x == ':') < 6))
        {
            return text;
        }

        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || IPAddress.IsLoopback(address))
        {
            return text;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return Map(_addresses, address.ToString(), _ =>
            {
                int n = _ipv4Count++;
                int range = Math.Min(n / 254, _ipv4Ranges.Length - 1);
                return _ipv4Ranges[range] + (n - range * 254 + 1);
            });
        }

        return Map(_addresses, address.ToString(), _ => $"2001:db8::{++_ipv6Count:x}");
    }

    /// <summary>A fingerprint of the same algorithm and length, its bytes zero but for a count at the end.</summary>
    private string Fingerprint(string fingerprint) => Map(_fingerprints, fingerprint, n =>
    {
        var bytes = new byte[Math.Max(fingerprint.Split(':').Length, 2)];
        bytes[^2] = (byte)(n >> 8);
        bytes[^1] = (byte)n;
        return string.Join(':', bytes.Select(x => x.ToString("X2")));
    });

    /// <summary>A key and salt of the same length, zero but for a count at the end.</summary>
    private string Key(string key) => Map(_keys, key, n =>
    {
        int length;
        try
        {
            length = Convert.FromBase64String(key).Length;
        }
        catch (FormatException)
        {
            return "redacted";
        }

        var bytes = new byte[Math.Max(length, 2)];
        bytes[^2] = (byte)(n >> 8);
        bytes[^1] = (byte)n;
        return Convert.ToBase64String(bytes);
    });

    private static string Map(Dictionary<string, string> map, string value, Func<int, string> create)
    {
        if (!map.TryGetValue(value, out var replacement))
        {
            replacement = create(map.Count + 1);
            map.Add(value, replacement);
        }

        return replacement;
    }

    [GeneratedRegex(@"(?<![\d.])\d{1,3}(?:\.\d{1,3}){3}(?!\.?\d)")]
    private static partial Regex Ipv4Regex();

    // Anything of hex digits, colons and dots with two colons in it; Address decides whether it's an address.
    [GeneratedRegex(@"(?<![\w:.])(?=[0-9A-Fa-f.]*:[0-9A-Fa-f.]*:)[0-9A-Fa-f:.]+(?![\w:])")]
    private static partial Regex Ipv6Regex();

    [GeneratedRegex(@"\b(?<scheme>sips?):[^@\s;>""<:]+(?::[^@\s;>""<]*)?@")]
    private static partial Regex SipUserRegex();

    [GeneratedRegex(@"\btel:[^\s;>""<]+")]
    private static partial Regex TelRegex();

    [GeneratedRegex(@"inline:(?<key>[A-Za-z0-9+/=]+)")]
    private static partial Regex InlineKeyRegex();

    [GeneratedRegex(@" ufrag (?<ufrag>\S+)")]
    private static partial Regex CandidateUfragRegex();

    [GeneratedRegex(@"cname:(?<cname>\S+)")]
    private static partial Regex CnameRegex();
}
