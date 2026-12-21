//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: Entry point for the "sipsorcery" CLI. Wires up the command tree:
// the protocol nouns (sip, sdp, stun, ice, turn, webrtc) carrying the probe, test
// and benchmark verbs, and the top level route verb for the stream router.
// Each verb lives in its own class under Commands.
//
// Design rules for every verb:
//  - Human readable output to stdout by default, a single JSON object to stdout
//    with --json. Logs and diagnostics always go to stderr so JSON stays pipeable.
//  - Meaningful exit codes, see ExitCodes.
//  - No hidden interactivity and a timeout on anything that waits.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 18 Jun 2026	Aaron Clauson	Created, Wexford, Ireland.
// 24 Oct 2026	Aaron Clauson	Merged in the SIPSorcery.Diagnostics (sipsorcery-diags) verbs.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.CommandLine;
using System.CommandLine.Help;
using SIPSorcery.Cli.Commands;
using SIPSorcery.Cli.Commands.Sdp;

// A plain Command is used as the root rather than RootCommand so the name shown in help is the
// installed tool command, "sipsorcery", instead of the entry assembly name (SIPSorcery.Cli, which
// cannot be "sipsorcery" because of the SIPSorcery.dll collision, see the csproj). The help and
// version options RootCommand would normally contribute are added explicitly.
var rootCommand = new Command("sipsorcery",
    "SIP and WebRTC from the command line, built on the SIPSorcery library: probe, test and benchmark " +
    "SIP, STUN, TURN, ICE and WebRTC, and route live media between them, one-way or both ways.");
rootCommand.Options.Add(new HelpOption());
rootCommand.Options.Add(new VersionOption());

var sipCommand = new Command("sip", "SIP operations: send requests, make test calls, registrations.");
sipCommand.Subcommands.Add(new SipOptionsCommand().Build());
sipCommand.Subcommands.Add(new SipCallCommand().Build());
sipCommand.Subcommands.Add(new SipRegisterCommand().Build());
sipCommand.Subcommands.Add(new SipLoadCommand().Build());
sipCommand.Subcommands.Add(new SipDigestCommand().Build());
sipCommand.Subcommands.Add(new SipTransferCommand().Build());
rootCommand.Subcommands.Add(sipCommand);

var sdpCommand = new Command("sdp", "SDP offer/answer: what SIPSorcery makes of an offer or answer, and why.");
sdpCommand.Subcommands.Add(new SdpExplainCommand().Build());
sdpCommand.Subcommands.Add(new SdpProfilesCommand().Build());
sdpCommand.Subcommands.Add(new SdpViewCommand().Build());
sdpCommand.Subcommands.Add(new SdpLabCommand().Build());
rootCommand.Subcommands.Add(sdpCommand);

var stunCommand = new Command("stun", "STUN operations: public address lookups, NAT diagnostics.");
stunCommand.Subcommands.Add(new StunLookupCommand().Build());
rootCommand.Subcommands.Add(stunCommand);

var iceCommand = new Command("ice", "ICE operations: candidate gathering, STUN/TURN connectivity probes.");
iceCommand.Subcommands.Add(new IceGatherCommand().Build());
rootCommand.Subcommands.Add(iceCommand);

var turnCommand = new Command("turn", "TURN operations: relay allocation checks.");
turnCommand.Subcommands.Add(new TurnAllocateCommand().Build());
rootCommand.Subcommands.Add(turnCommand);

var webrtcCommand = new Command("webrtc", "WebRTC operations: full connection probes with ICE, DTLS and media.");
webrtcCommand.Subcommands.Add(new WebRtcWhepCommand().Build());
webrtcCommand.Subcommands.Add(new WebRtcWhipCommand().Build());
webrtcCommand.Subcommands.Add(new WebRtcWhipServerCommand().Build());
webrtcCommand.Subcommands.Add(new WebRtcLoopbackCommand().Build());
webrtcCommand.Subcommands.Add(new WebRtcEchoCommand().Build());
webrtcCommand.Subcommands.Add(new WebRtcEchoServerCommand().Build());
webrtcCommand.Subcommands.Add(new WebRtcVideoBenchCommand().Build());
webrtcCommand.Subcommands.Add(new WebRtcBrowserTestCommand().Build());
rootCommand.Subcommands.Add(webrtcCommand);

// Every realtime fabric (Cloudflare, LiveKit, OpenAI) is reached through a route edge
// (cloudflare/livekit:<room> sinks and sources, route --from web --to openai), not a standalone noun.

// route is a top-level verb (not a noun/verb pair): it wires a source edge to one or more sink edges
// over a stream graph, or two endpoints both ways (--duplex, implied with an agent at either end, e.g.
// talk to a voice agent in a browser with "route --from web --to agent"). It is the seed of the
// stream-routing flagship.
rootCommand.Subcommands.Add(new RouteCommand().Build());

return await rootCommand.Parse(args).InvokeAsync();
