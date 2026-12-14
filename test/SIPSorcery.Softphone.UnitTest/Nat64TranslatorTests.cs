using System.Net;
using SIPSorcery.Softphone;
using Xunit;

namespace SIPSorcery.Softphone.UnitTest;

/// <summary>
/// The phone's NAT64 translator: RFC 6052's address layouts, the prefix it learns from the
/// platform's answers, and how it keeps and refreshes them.
/// </summary>
public class Nat64TranslatorTests
{
    private static readonly IPAddress Example = IPAddress.Parse("192.0.2.33");

    /// <summary>RFC 6052 section 2.4's table: 192.0.2.33 under each prefix length.</summary>
    public static TheoryData<string, int, string> Rfc6052Examples => new()
    {
        { "2001:db8::", 32, "2001:db8:c000:221::" },
        { "2001:db8:100::", 40, "2001:db8:1c0:2:21::" },
        { "2001:db8:122::", 48, "2001:db8:122:c000:2:2100::" },
        { "2001:db8:122:300::", 56, "2001:db8:122:3c0:0:221::" },
        { "2001:db8:122:344::", 64, "2001:db8:122:344:c0:2:2100:0" },
        { "2001:db8:122:344::", 96, "2001:db8:122:344::192.0.2.33" },
        { "64:ff9b::", 96, "64:ff9b::192.0.2.33" },
    };

    [Theory]
    [MemberData(nameof(Rfc6052Examples))]
    public void EmbedsAndExtractsAsRfc6052Says(string prefix, int length, string expected)
    {
        byte[] bytes = IPAddress.Parse(prefix).GetAddressBytes();
        Assert.Equal(IPAddress.Parse(expected), Nat64Translator.Embed(bytes, length, Example));
        Assert.Equal(Example, Nat64Translator.TryExtract(IPAddress.Parse(expected), bytes, length));
    }

    [Theory]
    [MemberData(nameof(Rfc6052Examples))]
    public void LearnsEachPrefixLengthFromAnAnswer(string prefix, int length, string expected)
    {
        byte[] bytes = IPAddress.Parse(prefix).GetAddressBytes();
        var translator = new Nat64Translator(v4 => Nat64Translator.Embed(bytes, length, v4));

        Assert.False(translator.OnNat64);
        Assert.Equal(IPAddress.Parse(expected), translator.Synthesize(Example));
        Assert.True(translator.OnNat64);

        // A packet from an address that was never sent to is still from its IPv4 address.
        var other = IPAddress.Parse("198.51.100.200");
        Assert.Equal(other, translator.Extract(Nat64Translator.Embed(bytes, length, other)));
    }

    [Fact]
    public void ExtractsOnlyFromThePrefix()
    {
        var wellKnown = IPAddress.Parse("64:ff9b::").GetAddressBytes();
        var translator = new Nat64Translator(v4 => Nat64Translator.Embed(wellKnown, 96, v4));
        translator.Synthesize(Example);

        Assert.Null(translator.Extract(IPAddress.Parse("2001:db8::1")));
        Assert.Null(translator.Extract(IPAddress.Parse("64:ff9a::c000:221")));
        Assert.Null(translator.Extract(IPAddress.IPv6Loopback));

        // A /64 prefix's u octet and suffix are zero.
        var p64 = IPAddress.Parse("2001:db8:122:344::").GetAddressBytes();
        Assert.Null(Nat64Translator.TryExtract(IPAddress.Parse("2001:db8:122:344:1c0:2:2100:0"), p64, 64));
        Assert.Null(Nat64Translator.TryExtract(IPAddress.Parse("2001:db8:122:344:c0:2:2100:1"), p64, 64));
    }

    [Fact]
    public void OnANetworkWithIPv4NothingIsTranslated()
    {
        int asked = 0;
        // getaddrinfo gives an IPv4 literal back as it is where the network has IPv4.
        var translator = new Nat64Translator(v4 => { asked++; return v4; });

        Assert.Null(translator.Synthesize(Example));
        Assert.Null(translator.Synthesize(Example));
        Assert.Equal(1, asked);
        Assert.False(translator.OnNat64);
        Assert.Null(translator.Extract(IPAddress.Parse("64:ff9b::c000:221")));
    }

    [Fact]
    public void AnOldAnswerIsUsedWhileItsAskedAgain()
    {
        long now = 0;
        int asked = 0;
        using var askedAgain = new ManualResetEventSlim();
        var wellKnown = IPAddress.Parse("64:ff9b::").GetAddressBytes();
        var translator = new Nat64Translator(v4 =>
        {
            if (Interlocked.Increment(ref asked) > 1) askedAgain.Set();
            return Nat64Translator.Embed(wellKnown, 96, v4);
        }, () => now);

        var first = translator.Synthesize(Example);
        now += (long)Nat64Translator.FreshFor.TotalMilliseconds - 1;
        Assert.Equal(first, translator.Synthesize(Example));
        Assert.Equal(1, Volatile.Read(ref asked));

        now += 1;
        Assert.Equal(first, translator.Synthesize(Example));
        Assert.True(askedAgain.Wait(TimeSpan.FromSeconds(5)), "It wasn't asked again.");
    }

    [Fact]
    public void AFailedAskSendsAsItIs()
    {
        var log = new List<string>();
        var translator = new Nat64Translator(_ => throw new InvalidOperationException("no network"));
        translator.Log += log.Add;

        Assert.Null(translator.Synthesize(Example));
        Assert.Contains(log, l => l.Contains("no network"));
    }

    [Fact]
    public void ResetForgetsTheNetwork()
    {
        bool nat64 = true;
        var wellKnown = IPAddress.Parse("64:ff9b::").GetAddressBytes();
        var translator = new Nat64Translator(v4 => nat64 ? Nat64Translator.Embed(wellKnown, 96, v4) : v4);

        Assert.NotNull(translator.Synthesize(Example));
        Assert.True(translator.OnNat64);

        nat64 = false;
        translator.Reset();
        Assert.False(translator.OnNat64);
        Assert.Null(translator.Extract(IPAddress.Parse("64:ff9b::c000:221")));
        Assert.Null(translator.Synthesize(Example));
    }
}
