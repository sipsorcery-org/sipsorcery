//-----------------------------------------------------------------------------
// Filename: SdpExplainCommand.cs
//
// Description: The "sipsorcery sdp explain" verb. Offline: takes the far end's
// SDP (an offer, or a sequence of them), sets it on a real session made from
// a profile, as the SDP negotiation golden tests do, and prints what came of
// it in the golden transcripts' form: the result and each m-line's decision,
// our answer, the state each stream is left in, and the standards checks on
// both sides' SDPs. Nothing is sent. With --json, the same as values.
//
// It's the triage tool for an issue: paste the SDP from the report, pick the
// profile nearest the reporter's code, and see what SIPSorcery does with it.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 2.
// 21 Dec 2026  Aaron Clauson   The trace: --trace, and --open for the page (step 3).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.CommandLine;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using System.Text.Json.Serialization;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Cli.Commands.Sdp;

/// <summary>
/// One description from the far end, and where it came from.
/// </summary>
internal sealed record SdpInput(string Name, string Sdp);

/// <summary>
/// Where sdp explain's trace goes: a file, the page, or both.
/// </summary>
internal sealed class SdpTraceOptions
{
    /// <summary>The file to write the trace to, or null for none.</summary>
    public string? Path { get; init; }

    /// <summary>Whether to show the trace in the inspector page, served until cancelled.</summary>
    public bool Open { get; init; }

    /// <summary>The page's localhost port.</summary>
    public int Port { get; init; } = SdpViewServer.DEFAULT_PORT;

    /// <summary>Whether to leave the trace as it is, addresses, ICE credentials and keys included.</summary>
    public bool Unredacted { get; init; }
}

/// <summary>
/// What sdp explain made of a sequence. With --json, all but the transcript is written.
/// </summary>
internal sealed class SdpExplanation
{
    /// <summary>The profile's name.</summary>
    public string Profile { get; init; } = string.Empty;

    /// <summary>RTPSession or RTCPeerConnection.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Whether every description was set, theirs and ours.</summary>
    public bool Accepted { get; init; }

    /// <summary>The number of standards marks, on either side.</summary>
    public int Conflicts { get; init; }

    public IReadOnlyList<SdpRunStep> Steps { get; init; } = Array.Empty<SdpRunStep>();

    [JsonIgnore]
    public string Transcript { get; init; } = string.Empty;

    [JsonIgnore]
    public int ExitCode => Accepted && Conflicts == 0 ? ExitCodes.Ok : ExitCodes.Failed;
}

public sealed class SdpExplainCommand : CommandBase
{
    /// <summary>
    /// The standard result settings, with enums by name: the transcript's words for a result, a type or a direction.
    /// </summary>
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    // Nothing waits, so the verb has no --timeout.
    public SdpExplainCommand() : base(0)
    { }

    public override Command Build()
    {
        var sdpArg = new Argument<string[]>("sdp")
        {
            Description = "Files with the far end's SDP, in order: an offer, then any re-offers. A file can hold more " +
                          "than one, each starting with its v=0 line, and anything before the first (a SIP message's " +
                          "headers, say) is left out. Without a file, or with -, it's read from stdin.",
            Arity = ArgumentArity.ZeroOrMore
        };

        var profileOption = new Option<string?>("--profile", "-p")
        {
            Description = "The session that answers: a preset (see \"sipsorcery sdp profiles\") or a JSON file of the " +
                          "same shape. Without it, webrtc-av for an SDP with DTLS and sip-av for one without."
        };

        var weOfferOption = new Option<bool>("--we-offer")
        {
            Description = "Make the first offer: the first SDP is their answer to it, and any after are their re-offers."
        };

        var traceOption = new Option<string?>("--trace")
        {
            Description = "Also write the trace to this file, for \"sipsorcery sdp view\" or an issue: JSON lines, redacted " +
                          "unless --unredacted."
        };

        var openOption = new Option<bool>("--open")
        {
            Description = "Also show the trace in the inspector page, served on localhost until Ctrl+C."
        };

        var portOption = SdpViewCommand.CreatePortOption();

        var unredactedOption = new Option<bool>("--unredacted")
        {
            Description = "Leave the trace as it is: by default its addresses, ICE credentials, fingerprints, keys and " +
                          "CNAMEs are replaced, the same way throughout."
        };

        var command = new Command("explain",
            "Set the far end's SDP on a session made from a profile and show what SIPSorcery makes of it: each m-line's " +
            "decision, our answer, each stream's state and the standards checks. Offline: nothing is sent. Exits 0 when " +
            "every description is accepted with no standards conflict, 1 when one is refused or a conflict is found.");
        command.Arguments.Add(sdpArg);
        command.Options.Add(profileOption);
        command.Options.Add(weOfferOption);
        command.Options.Add(traceOption);
        command.Options.Add(openOption);
        command.Options.Add(portOption);
        command.Options.Add(unredactedOption);
        command.Options.Add(JsonOption);
        command.Options.Add(VerboseOption);

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            // The transcript says what the library's warnings would (a missing fingerprint, a refused offer), and
            // closing a SIP session sends an RTCP BYE that a loopback socket can't, so only errors are logged.
            using var loggerFactory = InitLogging(parseResult.GetValue(VerboseOption), LogLevel.Error);

            var trace = new SdpTraceOptions
            {
                Path = parseResult.GetValue(traceOption),
                Open = parseResult.GetValue(openOption),
                Port = parseResult.GetValue(portOption),
                Unredacted = parseResult.GetValue(unredactedOption),
            };

            return await RunAsync(
                parseResult.GetValue(sdpArg) ?? Array.Empty<string>(),
                parseResult.GetValue(profileOption),
                parseResult.GetValue(weOfferOption),
                parseResult.GetValue(JsonOption),
                trace,
                Console.IsInputRedirected ? Console.In : null,
                Console.Out,
                Console.Error,
                cancellationToken);
        });

        return command;
    }

    /// <summary>
    /// The verb: reads the SDPs, builds the session and writes what came of it.
    /// </summary>
    /// <param name="paths">The files, or - for stdin. None reads stdin.</param>
    /// <param name="profileName">A preset, a JSON file, or null to pick from the first SDP.</param>
    /// <param name="weOffer">Whether we make the first offer.</param>
    /// <param name="asJson">JSON rather than the transcript.</param>
    /// <param name="stdin">The piped input, or null if there's none.</param>
    /// <param name="stdout">Where the result goes.</param>
    /// <param name="stderr">Where notes and errors go.</param>
    internal static int Run(IReadOnlyList<string> paths, string? profileName, bool weOffer, bool asJson,
        TextReader? stdin, TextWriter stdout, TextWriter stderr)
        => RunAsync(paths, profileName, weOffer, asJson, null, stdin, stdout, stderr, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>
    /// The verb, with its trace: written to a file, shown in the page, or both. Showing it serves the page until
    /// <paramref name="ct"/> is cancelled.
    /// </summary>
    internal static async Task<int> RunAsync(IReadOnlyList<string> paths, string? profileName, bool weOffer, bool asJson,
        SdpTraceOptions? trace, TextReader? stdin, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        List<SdpInput> inputs;

        try
        {
            inputs = ReadInputs(paths, stdin, stderr);
        }
        catch (Exception excp) when (excp is IOException || excp is UnauthorizedAccessException)
        {
            stderr.WriteLine($"Couldn't read the SDP: {excp.Message}");
            return ExitCodes.InvalidArgument;
        }

        if (inputs.Count == 0)
        {
            stderr.WriteLine("No SDP: give a file, or pipe one in.");
            return ExitCodes.InvalidArgument;
        }

        SdpProfile profile;

        try
        {
            if (profileName == null)
            {
                profile = SdpProfile.ForSdp(inputs[0].Sdp, out var reason);
                stderr.WriteLine($"No --profile: using {profile.Name}, as {reason}.");
            }
            else
            {
                profile = SdpProfile.Load(profileName);
            }
        }
        catch (SdpProfileException excp)
        {
            stderr.WriteLine(excp.Message);
            return ExitCodes.InvalidArgument;
        }

        var explanation = Explain(profile, inputs, weOffer);

        if (asJson)
        {
            stdout.WriteLine(JsonSerializer.Serialize(explanation, _jsonOptions));
        }
        else
        {
            stdout.Write(explanation.Transcript);
        }

        if (trace != null && (trace.Path != null || trace.Open))
        {
            var text = SdpTraceWriter.ForExplanation(profile, inputs, explanation, !trace.Unredacted, DateTime.UtcNow);

            if (trace.Path != null)
            {
                try
                {
                    File.WriteAllText(trace.Path, text);
                    stderr.WriteLine($"Wrote the trace{(trace.Unredacted ? ", unredacted," : string.Empty)} to {trace.Path}.");
                }
                catch (Exception excp) when (excp is IOException || excp is UnauthorizedAccessException)
                {
                    stderr.WriteLine($"Couldn't write the trace: {excp.Message}");
                    return ExitCodes.InvalidArgument;
                }
            }

            if (trace.Open)
            {
                var name = trace.Path != null ? Path.GetFileName(trace.Path) : "sdp-explain.jsonl";
                int served = await SdpViewCommand.ServeAsync(text, name, trace.Port, true, stderr, ct);

                if (served != ExitCodes.Ok)
                {
                    return served;
                }
            }
        }

        return explanation.ExitCode;
    }

    /// <summary>
    /// Takes a session made from the profile through the far end's descriptions: an offer and our answer to it, for
    /// each, or with <paramref name="weOffer"/>, our offer and their answer first.
    /// </summary>
    internal static SdpExplanation Explain(SdpProfile profile, IReadOnlyList<SdpInput> inputs, bool weOffer)
    {
        using var runner = new SdpSessionRunner($"sdp explain, profile {profile.Name}", profile.CreateSession());
        bool accepted = true;

        if (weOffer)
        {
            runner.Offer();
            accepted &= LastStepWorked(runner);
        }

        for (int i = 0; i < inputs.Count; i++)
        {
            bool isAnswer = weOffer && i == 0;
            var heading = isAnswer ? "their answer" : i == 0 ? "their offer" : "their re-offer";

            if (inputs.Count > 1)
            {
                heading += $" ({inputs[i].Name})";
            }

            var result = runner.Remote(heading, isAnswer ? SdpType.answer : SdpType.offer, inputs[i].Sdp);
            runner.Steps[runner.Steps.Count - 1].Source = inputs[i].Name;

            if (result != SetDescriptionResultEnum.OK)
            {
                accepted = false;
            }
            else if (!isAnswer)
            {
                runner.Answer();
                accepted &= LastStepWorked(runner);
            }
        }

        return new SdpExplanation
        {
            Profile = profile.Name ?? string.Empty,
            Session = runner.Session is RTCPeerConnection ? nameof(RTCPeerConnection) : nameof(RTPSession),
            Accepted = accepted,
            Conflicts = runner.Steps.Sum(x => x.Marks.Count),
            Steps = runner.Steps.ToList(),
            Transcript = runner.Transcript,
        };
    }

    /// <summary>
    /// Whether our last offer or answer was made and set as our own.
    /// </summary>
    private static bool LastStepWorked(SdpSessionRunner runner)
    {
        var step = runner.Steps[runner.Steps.Count - 1];
        return step.Sdp != null && step.Result == SetDescriptionResultEnum.OK;
    }

    /// <summary>
    /// The descriptions in the files, in order: stdin for none or for -.
    /// </summary>
    internal static List<SdpInput> ReadInputs(IReadOnlyList<string> paths, TextReader? stdin, TextWriter stderr)
    {
        var inputs = new List<SdpInput>();

        foreach (var path in paths.Count == 0 ? new[] { "-" } : paths)
        {
            string name;
            string text;

            if (path == "-")
            {
                if (stdin == null)
                {
                    continue;
                }

                name = "stdin";
                text = stdin.ReadToEnd();
            }
            else
            {
                name = Path.GetFileName(path);
                text = File.ReadAllText(path);
            }

            var sdps = SplitSdps(text, out var leftOut);

            if (leftOut > 0)
            {
                stderr.WriteLine($"Left out {leftOut} line{(leftOut == 1 ? string.Empty : "s")} before the first v=0 in {name}.");
            }

            for (int i = 0; i < sdps.Count; i++)
            {
                inputs.Add(new SdpInput(sdps.Count > 1 ? $"{name} #{i + 1}" : name, sdps[i]));
            }
        }

        return inputs;
    }

    /// <summary>
    /// The SDPs in a text: each starts at a line that's v=0, so one file or paste can hold a sequence, and runs to
    /// the next, less any blank lines at its end. Lines before the first are left out (a SIP message's headers, say).
    /// A text with no v=0 line is taken whole, for the session to say what it makes of it; an empty one is none.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="leftOut">How many lines that aren't blank were left out before the first v=0.</param>
    internal static List<string> SplitSdps(string text, out int leftOut)
    {
        var lines = text.Split('\n');
        var starts = Enumerable.Range(0, lines.Length).Where(i => lines[i].Trim() == "v=0").ToList();
        var sdps = new List<string>();
        leftOut = 0;

        if (starts.Count == 0)
        {
            if (text.Trim().Length > 0)
            {
                sdps.Add(text.Trim());
            }

            return sdps;
        }

        leftOut = lines.Take(starts[0]).Count(x => x.Trim().Length > 0);

        for (int s = 0; s < starts.Count; s++)
        {
            int end = s + 1 < starts.Count ? starts[s + 1] : lines.Length;

            while (end > starts[s] + 1 && lines[end - 1].Trim().Length == 0)
            {
                end--;
            }

            // Lines keep any \r, so an SDP keeps its line endings, but not the last line's.
            sdps.Add(string.Join("\n", lines.Skip(starts[s]).Take(end - starts[s])).TrimEnd('\r'));
        }

        return sdps;
    }
}
