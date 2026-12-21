//-----------------------------------------------------------------------------
// Filename: SdpViewCommand.cs
//
// Description: The "sipsorcery sdp view" verb. Opens an SDP trace in the
// inspector page, served on a localhost port: the offers and answers down the
// left, a grid of each stream after each exchange in the middle, and the
// picked cell's state, SDP, decision and header extensions. It shows the
// trace as it is: a redacted trace stays redacted, an unredacted one isn't.
// It serves until Ctrl+C.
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

using System.CommandLine;
using System.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

public sealed class SdpViewCommand : CommandBase
{
    // It serves until stopped, so the verb has no --timeout.
    public SdpViewCommand() : base(0)
    { }

    /// <summary>The --port option, which sdp explain --open has too.</summary>
    internal static Option<int> CreatePortOption() => new("--port")
    {
        Description = $"The localhost port to serve the page on. Defaults to {SdpViewServer.DEFAULT_PORT}.",
        DefaultValueFactory = _ => SdpViewServer.DEFAULT_PORT
    };

    public override Command Build()
    {
        var traceArg = new Argument<string>("trace")
        {
            Description = "The trace: a JSON lines file, as \"sipsorcery sdp explain --trace\" writes."
        };

        var portOption = CreatePortOption();

        var noOpenOption = new Option<bool>("--no-open")
        {
            Description = "Don't open the page in a browser: just serve it, and say where."
        };

        var command = new Command("view",
            "Show an SDP trace in the inspector page, served on localhost until Ctrl+C: each exchange, each stream after it, " +
            "and the picked stream's state, SDP, decision and header extensions.");
        command.Arguments.Add(traceArg);
        command.Options.Add(portOption);
        command.Options.Add(noOpenOption);
        command.Options.Add(VerboseOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            using var loggerFactory = InitLogging(parseResult.GetValue(VerboseOption));

            return await RunAsync(
                parseResult.GetValue(traceArg)!,
                parseResult.GetValue(portOption),
                !parseResult.GetValue(noOpenOption),
                Console.Error,
                cancellationToken);
        });

        return command;
    }

    internal static async Task<int> RunAsync(string path, int port, bool open, TextWriter stderr, CancellationToken ct)
    {
        string text;

        try
        {
            text = File.ReadAllText(path);
            var trace = SdpTraceReader.Read(text, Path.GetFileName(path));

            if (!trace.IsRedacted)
            {
                stderr.WriteLine($"{Path.GetFileName(path)} isn't redacted: it has the addresses, ICE credentials and keys it was written with.");
            }
        }
        catch (Exception excp) when (excp is IOException || excp is UnauthorizedAccessException)
        {
            stderr.WriteLine($"Couldn't read the trace: {excp.Message}");
            return ExitCodes.InvalidArgument;
        }
        catch (SdpTraceException excp)
        {
            stderr.WriteLine(excp.Message);
            return ExitCodes.InvalidArgument;
        }

        return await ServeAsync(text, Path.GetFileName(path), port, open, stderr, ct);
    }

    /// <summary>
    /// Serves a trace in the page until cancelled, opening it in a browser if asked to.
    /// </summary>
    internal static async Task<int> ServeAsync(string trace, string name, int port, bool open, TextWriter stderr, CancellationToken ct)
    {
        if (port < 1 || port > 65535)
        {
            stderr.WriteLine($"--port {port} isn't a port.");
            return ExitCodes.InvalidArgument;
        }

        using var server = new SdpViewServer(port, trace, name);

        try
        {
            server.Start();
        }
        catch (HttpListenerException excp)
        {
            stderr.WriteLine($"Couldn't serve the page on {server.Url}: {excp.Message}. Is the port in use? Try another with --port.");
            return ExitCodes.TransportError;
        }

        stderr.WriteLine($"The inspector page is at {server.Url}. Ctrl+C to stop.");

        if (open && !server.TryOpenBrowser())
        {
            stderr.WriteLine("Couldn't open a browser: open the address above.");
        }

        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        { }

        return ExitCodes.Ok;
    }
}
