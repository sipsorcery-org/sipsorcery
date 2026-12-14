using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using SIPSorcery.Sys;

namespace SIPSorcery.Softphone;

/// <summary>
/// The library's NAT64 translator (<see cref="Nat64"/>) for an app on a network that may have no
/// IPv4 of its own, such as an iPhone on App Review's network (PLAN.md section 4, IPv6-only
/// networks). The platform says what an IPv4 address is reached by: on iOS the system's
/// <c>getaddrinfo</c>, which gives the synthesised IPv6 address on an IPv6-only network with
/// NAT64 and the IPv4 address itself on any other (<c>ios/Nat64.cs</c>).
/// <list type="bullet">
/// <item>The library asks for every packet, so answers are kept. One older than
/// <see cref="FreshFor"/> is still used, while the platform is asked again in the background:
/// asking can take a moment, and the asker may be the audio's send thread.</item>
/// <item>Each answer shows the NAT64's prefix (RFC 6052, which allows prefixes of 32, 40, 48, 56,
/// 64 and 96 bits), so a packet from any IPv4 address through the gateway, not only one sent to
/// first, is reported as from that address: a far end's media can arrive before ours goes out.</item>
/// <item><see cref="Reset"/> forgets everything, for when the phone changes network.</item>
/// </list>
/// </summary>
public sealed class Nat64Translator : INat64Translator
{
    /// <summary>How long an answer is used before the platform is asked again.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(30);

    /// <summary>The prefix lengths RFC 6052 allows, longest first: the well-known prefix is /96.</summary>
    private static readonly int[] PrefixLengths = [96, 64, 56, 48, 40, 32];

    private sealed class Answer(IPAddress? synthesised, long at)
    {
        public readonly IPAddress? Synthesised = synthesised;
        public readonly long At = at;
        public int Refreshing;
    }

    /// <summary>A NAT64 prefix seen in an answer: its first bytes and its length in bits.</summary>
    private sealed record Prefix(byte[] Bytes, int Length);

    private readonly Func<IPAddress, IPAddress?> _ask;
    private readonly Func<long> _nowMs;
    private readonly ConcurrentDictionary<IPAddress, Answer> _answers = new();
    private readonly ConcurrentDictionary<IPAddress, IPAddress> _sources = new();
    private volatile Prefix[] _prefixes = [];

    /// <summary>Says what the translator found, for the app's log: a new NAT64 prefix, a failure.</summary>
    public event Action<string>? Log;

    /// <param name="ask">The platform's answer for an IPv4 address: the IPv6 address that reaches it
    /// (on an IPv6-only network), or null or the IPv4 address itself to send to it as it is.</param>
    /// <param name="nowMs">A clock in milliseconds, for tests; <see cref="Environment.TickCount64"/> otherwise.</param>
    public Nat64Translator(Func<IPAddress, IPAddress?> ask, Func<long>? nowMs = null)
    {
        _ask = ask;
        _nowMs = nowMs ?? (() => Environment.TickCount64);
    }

    /// <summary>True once an answer has shown a NAT64 prefix since the last <see cref="Reset"/>.</summary>
    public bool OnNat64 => _prefixes.Length > 0;

    /// <summary>Forgets every answer and prefix: the phone has moved to another network.</summary>
    public void Reset()
    {
        _answers.Clear();
        _sources.Clear();
        _prefixes = [];
    }

    /// <summary>The address to send to for an IPv4 address: see <see cref="INat64Translator.Synthesize"/>.</summary>
    public IPAddress? Synthesize(IPAddress ipv4Address)
    {
        long now = _nowMs();
        if (_answers.TryGetValue(ipv4Address, out var answer))
        {
            if (now - answer.At >= FreshFor.TotalMilliseconds && Interlocked.Exchange(ref answer.Refreshing, 1) == 0)
            {
                ThreadPool.UnsafeQueueUserWorkItem(_ => AskAndKeep(ipv4Address), null);
            }
            return answer.Synthesised;
        }
        return AskAndKeep(ipv4Address);
    }

    /// <summary>The IPv4 address an address from the NAT64's prefix stands for: see <see cref="INat64Translator.Extract"/>.</summary>
    public IPAddress? Extract(IPAddress ipv6Address)
    {
        if (_sources.TryGetValue(ipv6Address, out var ipv4)) return ipv4;
        foreach (var prefix in _prefixes)
        {
            if (TryExtract(ipv6Address, prefix.Bytes, prefix.Length) is { } extracted) return extracted;
        }
        return null;
    }

    private IPAddress? AskAndKeep(IPAddress ipv4Address)
    {
        IPAddress? synthesised = null;
        try
        {
            var answer = _ask(ipv4Address);
            if (answer is { AddressFamily: AddressFamily.InterNetworkV6 } && !answer.IsIPv4MappedToIPv6) synthesised = answer;
        }
        catch (Exception ex)
        {
            // Asked again in FreshFor; until then the address is used as it is.
            Log?.Invoke($"nat64: couldn't ask what reaches {ipv4Address}: {ex.GetType().Name}: {ex.Message}");
        }

        _answers[ipv4Address] = new Answer(synthesised, _nowMs());
        if (synthesised != null)
        {
            _sources[synthesised] = ipv4Address;
            Learn(ipv4Address, synthesised);
        }
        return synthesised;
    }

    /// <summary>Keeps the prefix an answer shows, if it's a new one.</summary>
    private void Learn(IPAddress ipv4Address, IPAddress synthesised)
    {
        byte[] v6 = synthesised.GetAddressBytes();
        foreach (int length in PrefixLengths)
        {
            byte[] bytes = v6[..(length / 8)];
            if (!Embed(bytes, length, ipv4Address).Equals(synthesised)) continue;
            var known = _prefixes;
            if (known.Any(p => p.Length == length && p.Bytes.AsSpan().SequenceEqual(bytes))) return;
            _prefixes = [.. known, new Prefix(bytes, length)];
            Log?.Invoke($"nat64: this network reaches IPv4 through a NAT64 gateway, prefix {Embed(bytes, length, IPAddress.Any)}/{length}");
            return;
        }
        Log?.Invoke($"nat64: {synthesised} for {ipv4Address} isn't an RFC 6052 address; only it is reported as from {ipv4Address}");
    }

    /// <summary>Where the IPv4 address's four bytes go for each prefix length (RFC 6052 section 2.2): byte 8 is always zero.</summary>
    private static int[] Positions(int length) => length switch
    {
        32 => [4, 5, 6, 7],
        40 => [5, 6, 7, 9],
        48 => [6, 7, 9, 10],
        56 => [7, 9, 10, 11],
        64 => [9, 10, 11, 12],
        96 => [12, 13, 14, 15],
        _ => throw new ArgumentOutOfRangeException(nameof(length), length, "RFC 6052 prefixes are 32, 40, 48, 56, 64 or 96 bits."),
    };

    /// <summary>The IPv4-embedded IPv6 address for a prefix and an IPv4 address (RFC 6052 section 2.2).</summary>
    public static IPAddress Embed(byte[] prefix, int length, IPAddress ipv4Address)
    {
        byte[] v6 = new byte[16];
        prefix.AsSpan(0, length / 8).CopyTo(v6);
        byte[] v4 = ipv4Address.GetAddressBytes();
        int[] positions = Positions(length);
        for (int i = 0; i < 4; i++) v6[positions[i]] = v4[i];
        return new IPAddress(v6);
    }

    /// <summary>
    /// The IPv4 address embedded in an IPv6 address with a prefix (RFC 6052 section 2.3), or null if
    /// the address isn't from the prefix, or has anything but zeros in the bits that should be.
    /// </summary>
    public static IPAddress? TryExtract(IPAddress ipv6Address, byte[] prefix, int length)
    {
        if (ipv6Address.AddressFamily != AddressFamily.InterNetworkV6) return null;
        byte[] v6 = ipv6Address.GetAddressBytes();
        int prefixBytes = length / 8;
        if (!v6.AsSpan(0, prefixBytes).SequenceEqual(prefix.AsSpan(0, prefixBytes))) return null;
        int[] positions = Positions(length);
        byte[] v4 = new byte[4];
        for (int i = prefixBytes; i < 16; i++)
        {
            int at = Array.IndexOf(positions, i);
            if (at >= 0) v4[at] = v6[i];
            else if (v6[i] != 0) return null;   // the u octet (byte 8) and the suffix are zero
        }
        return new IPAddress(v4);
    }
}
