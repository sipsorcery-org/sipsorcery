//-----------------------------------------------------------------------------
// Filename: SdpLabCommand.cs
//
// Description: The "sipsorcery sdp lab" verb. Runs a session made from a
// profile against a far end, live, with the inspector page showing the trace
// as it's written and controls to change the session: in loopback, against
// another session in the same process; in SIP, in a call with any SIP
// endpoint, called or calling in. It serves until Ctrl+C.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 4.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.CommandLine;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using SIPSorcery.SIP;

namespace SIPSorcery.Cli.Commands.Sdp;

public sealed class SdpLabCommand : CommandBase
{
    /// <summary>What a lab is given: everything but the page's port.</summary>
    internal sealed class Options
    {
        public bool Loopback { get; init; }

        /// <summary>Whether --sip was given.</summary>
        public bool Sip { get; init; }

        /// <summary>Who to call, or null to wait for a call.</summary>
        public string? Destination { get; init; }

        /// <summary>The SIP port to wait for a call on.</summary>
        public int? Listen { get; init; }

        public string? Profile { get; init; }

        public string? PeerProfile { get; init; }

        public string? Username { get; init; }

        public string? Password { get; init; }

        /// <summary>A file to write the trace to as well.</summary>
        public string? TracePath { get; init; }

        public bool Unredacted { get; init; }
    }

    // It serves until stopped, so the verb has no --timeout.
    public SdpLabCommand() : base(0)
    { }

    public override Command Build()
    {
        var loopbackOption = new Option<bool>("--loopback")
        {
            Description = "Run our session against another in this process, made from --peer-profile, the lab passing the SDP between them."
        };

        var sipOption = new Option<string?>("--sip")
        {
            Description = "Run our session in a SIP call: with a URI, call it; without one, wait for a call on --listen's port.",
            Arity = ArgumentArity.ZeroOrOne
        };

        var listenOption = new Option<int?>("--listen")
        {
            Description = $"The SIP port to wait for a call on, UDP and TCP. Defaults to {SIPConstants.DEFAULT_SIP_PORT}."
        };

        var profileOption = new Option<string?>("--profile", "-p")
        {
            Description = "Our session: a preset (see \"sipsorcery sdp profiles\") or a JSON file of the same shape. Defaults to " +
                          "webrtc-av in loopback and sip-av in SIP."
        };

        var peerProfileOption = new Option<string?>("--peer-profile")
        {
            Description = "In loopback, the other session: a preset or a JSON file, of the same kind of session as ours. Defaults to --profile's."
        };

        var usernameOption = new Option<string?>("--username", "-u")
        {
            Description = "The username, if the far end asks for one."
        };

        var passwordOption = new Option<string?>("--password")
        {
            Description = "The password, if the far end asks for one."
        };

        var traceOption = new Option<string?>("--trace")
        {
            Description = "Also write the trace to this file as it's written: JSON lines, redacted unless --unredacted."
        };

        var unredactedOption = new Option<bool>("--unredacted")
        {
            Description = "Leave the trace, in the page and the file, as it is: by default its addresses, ICE credentials, " +
                          "fingerprints, keys and CNAMEs are replaced, the same way throughout."
        };

        var portOption = SdpViewCommand.CreatePortOption();

        var noOpenOption = new Option<bool>("--no-open")
        {
            Description = "Don't open the page in a browser: just serve it, and say where."
        };

        var command = new Command("lab",
            "Run a session made from a profile against a far end, live, in the inspector page: each exchange as it happens, " +
            "with controls to hold, resume, add and remove tracks, change directions, offer, and (in loopback) hold an offer " +
            "to edit it or cross it with the other side's. Serves until Ctrl+C.");
        command.Options.Add(loopbackOption);
        command.Options.Add(sipOption);
        command.Options.Add(listenOption);
        command.Options.Add(profileOption);
        command.Options.Add(peerProfileOption);
        command.Options.Add(usernameOption);
        command.Options.Add(passwordOption);
        command.Options.Add(traceOption);
        command.Options.Add(unredactedOption);
        command.Options.Add(portOption);
        command.Options.Add(noOpenOption);
        command.Options.Add(VerboseOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            // The trace has what the library's warnings would say.
            using var loggerFactory = InitLogging(parseResult.GetValue(VerboseOption), LogLevel.Error);

            var options = new Options
            {
                Loopback = parseResult.GetValue(loopbackOption),
                Sip = parseResult.GetResult(sipOption) != null,
                Destination = parseResult.GetValue(sipOption),
                Listen = parseResult.GetValue(listenOption),
                Profile = parseResult.GetValue(profileOption),
                PeerProfile = parseResult.GetValue(peerProfileOption),
                Username = parseResult.GetValue(usernameOption),
                Password = parseResult.GetValue(passwordOption),
                TracePath = parseResult.GetValue(traceOption),
                Unredacted = parseResult.GetValue(unredactedOption),
            };

            return await RunAsync(options, parseResult.GetValue(portOption), !parseResult.GetValue(noOpenOption),
                loggerFactory.CreateLogger("sdp lab"), Console.Error, cancellationToken);
        });

        return command;
    }

    /// <summary>
    /// Makes the lab its options describe, or says what's wrong with them.
    /// </summary>
    /// <param name="log">The trace's log, which the lab writes to.</param>
    internal static SdpLab Create(Options options, SdpLabLog log, ILogger logger)
    {
        if (options.Loopback == options.Sip)
        {
            throw new SdpLabException("Say which: --loopback, or --sip with a URI to call or without one to wait for a call.");
        }

        if (options.Loopback)
        {
            if (options.Listen != null || options.Username != null || options.Password != null)
            {
                throw new SdpLabException("--listen, --username and --password are for --sip.");
            }

            var ours = SdpProfile.Load(options.Profile ?? "webrtc-av");
            var theirs = SdpProfile.Load(options.PeerProfile ?? options.Profile ?? "webrtc-av");

            if (!string.Equals(ours.Session, theirs.Session, StringComparison.OrdinalIgnoreCase))
            {
                throw new SdpLabException($"Our profile is a {ours.Session} session and theirs a {theirs.Session} one: in loopback, both are the same kind.");
            }

            return new SdpLoopbackLab(ours, theirs, log, !options.Unredacted, logger);
        }

        if (options.PeerProfile != null)
        {
            throw new SdpLabException("--peer-profile is for --loopback: in SIP, the far end is whatever answers.");
        }

        if (options.Destination != null && options.Listen != null)
        {
            throw new SdpLabException("--sip with a URI calls it, and --listen waits for a call: one or the other.");
        }

        if (options.Destination != null && !SIPURI.TryParse(options.Destination, out _) &&
            !SIPURI.TryParse($"sip:{options.Destination}", out _))
        {
            throw new SdpLabException($"\"{options.Destination}\" isn't a SIP URI.");
        }

        var profile = SdpProfile.Load(options.Profile ?? "sip-av");

        if (!string.Equals(profile.Session, SdpProfile.SIP, StringComparison.OrdinalIgnoreCase))
        {
            throw new SdpLabException($"The profile is a {profile.Session} session: a SIP call needs a sip one (see \"sipsorcery sdp profiles\").");
        }

        var transport = new SIPTransport();

        try
        {
            if (options.Destination == null)
            {
                var port = options.Listen ?? SIPConstants.DEFAULT_SIP_PORT;
                transport.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(IPAddress.Any, port)));
                transport.AddSIPChannel(new SIPTCPChannel(new IPEndPoint(IPAddress.Any, port)));
            }

            var destination = options.Destination == null || options.Destination.Contains(':')
                ? options.Destination
                : $"sip:{options.Destination}";

            return new SdpSipLab(profile, transport, destination, options.Username, options.Password, log, !options.Unredacted, logger);
        }
        catch
        {
            transport.Shutdown();
            throw;
        }
    }

    internal static async Task<int> RunAsync(Options options, int port, bool open, ILogger logger, TextWriter stderr, CancellationToken ct)
    {
        if (port < 1 || port > 65535)
        {
            stderr.WriteLine($"--port {port} isn't a port.");
            return ExitCodes.InvalidArgument;
        }

        TextWriter? file = null;

        if (options.TracePath != null)
        {
            try
            {
                file = new StreamWriter(options.TracePath, false) { NewLine = "\n" };
            }
            catch (Exception excp) when (excp is IOException || excp is UnauthorizedAccessException)
            {
                stderr.WriteLine($"Couldn't write the trace to {options.TracePath}: {excp.Message}");
                return ExitCodes.InvalidArgument;
            }
        }

        using var log = new SdpLabLog(file);
        SdpLab lab;

        try
        {
            lab = Create(options, log, logger);
        }
        catch (Exception excp) when (excp is SdpLabException || excp is SdpProfileException)
        {
            stderr.WriteLine(excp.Message);
            return ExitCodes.InvalidArgument;
        }
        catch (Exception excp) when (excp is SocketException || excp is ApplicationException)
        {
            stderr.WriteLine($"Couldn't listen for SIP on port {options.Listen ?? SIPConstants.DEFAULT_SIP_PORT}: {excp.Message}. Try another with --listen.");
            return ExitCodes.TransportError;
        }

        using (lab)
        {
            var name = options.TracePath != null ? Path.GetFileName(options.TracePath) : "sdp-lab.jsonl";
            using var server = new SdpViewServer(port, lab, name);

            try
            {
                server.Start();
            }
            catch (HttpListenerException excp)
            {
                stderr.WriteLine($"Couldn't serve the page on {server.Url}: {excp.Message}. Is the port in use? Try another with --port.");
                return ExitCodes.TransportError;
            }

            stderr.WriteLine($"The lab is at {server.Url}. Ctrl+C to stop.");

            if (options.Unredacted)
            {
                stderr.WriteLine("The trace isn't redacted: it has the addresses, ICE credentials and keys of the session.");
            }

            if (open && !server.TryOpenBrowser())
            {
                stderr.WriteLine("Couldn't open a browser: open the address above.");
            }

            if (lab is SdpSipLab sip)
            {
                stderr.WriteLine(options.Destination != null
                    ? $"Calling {options.Destination}."
                    : $"Waiting for a call on port {options.Listen ?? SIPConstants.DEFAULT_SIP_PORT}.");
                _ = sip.StartAsync();
            }

            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            { }
        }

        return ExitCodes.Ok;
    }
}
