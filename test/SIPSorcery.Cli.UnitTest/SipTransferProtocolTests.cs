//-----------------------------------------------------------------------------
// Filename: SipTransferProtocolTests.cs
//
// Description: Unit tests for how "sip transfer" chooses its transport from the
// server argument and the --transport option.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 27 Dec 2026	Aaron Clauson	Created, Wexford, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using SIPSorcery.Cli.Commands;
using SIPSorcery.Cli.Common;
using SIPSorcery.SIP;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class SipTransferProtocolTests
{
    [Theory]
    [InlineData("127.0.0.1:5060", null, SIPProtocolsEnum.tcp)]
    [InlineData("sip.example.com", null, SIPProtocolsEnum.tcp)]
    [InlineData("sip:sip.example.com", null, SIPProtocolsEnum.tcp)]
    [InlineData("udp:127.0.0.1:5060", null, SIPProtocolsEnum.udp)]
    [InlineData("UDP:sip.example.com", null, SIPProtocolsEnum.udp)]
    [InlineData("udp:sip.example.com:5060", null, SIPProtocolsEnum.udp)]
    [InlineData("sip:sip.example.com;transport=udp", null, SIPProtocolsEnum.udp)]
    [InlineData("tcp:127.0.0.1:5060", null, SIPProtocolsEnum.tcp)]
    [InlineData("tls:sip.example.com", null, SIPProtocolsEnum.tls)]
    [InlineData("sips:sip.example.com", null, SIPProtocolsEnum.tls)]
    [InlineData("wss:sip.example.com", null, SIPProtocolsEnum.wss)]
    [InlineData("udp:127.0.0.1:5060", "tcp", SIPProtocolsEnum.tcp)]
    [InlineData("127.0.0.1:5060", "udp", SIPProtocolsEnum.udp)]
    public void Chooses_the_transport_asked_for(string server, string? transport, SIPProtocolsEnum expected)
    {
        Assert.True(SipDestination.TryParse(server, out var serverUri, out var parseError), parseError);

        Assert.True(SipTransferCommand.TryResolveProtocol(transport, server, serverUri, out var protocol, out var error), error);
        Assert.Equal(expected, protocol);
    }
}
