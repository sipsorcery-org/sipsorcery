//-----------------------------------------------------------------------------
// Filename: SdpProfilesCommand.cs
//
// Description: The "sipsorcery sdp profiles" verb. Lists the sessions sdp
// explain can answer with, or prints one as the JSON of a profile file, to
// save and change for a session of your own.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 2.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.CommandLine;

namespace SIPSorcery.Cli.Commands.Sdp;

public sealed class SdpProfilesCommand : CommandBase
{
    // Nothing waits, so the verb has no --timeout.
    public SdpProfilesCommand() : base(0)
    { }

    public override Command Build()
    {
        var nameArg = new Argument<string?>("name")
        {
            Description = "A preset to print as a profile file's JSON. Without it, the presets are listed.",
            Arity = ArgumentArity.ZeroOrOne
        };

        var command = new Command("profiles",
            "List the sessions sdp explain answers with, or print one as JSON to save, change and pass to --profile.");
        command.Arguments.Add(nameArg);
        command.Options.Add(JsonOption);

        command.SetAction((parseResult, cancellationToken) =>
            Task.FromResult(Run(parseResult.GetValue(nameArg), parseResult.GetValue(JsonOption), Console.Out, Console.Error)));

        return command;
    }

    internal static int Run(string? name, bool asJson, TextWriter stdout, TextWriter stderr)
    {
        if (name != null)
        {
            if (!SdpProfile.Presets.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                stderr.WriteLine($"No preset \"{name}\": it's one of {string.Join(", ", SdpProfile.Presets.Select(x => x.Name))}.");
                return ExitCodes.InvalidArgument;
            }

            stdout.WriteLine(SdpProfile.Load(name).ToJson());
            return ExitCodes.Ok;
        }

        if (asJson)
        {
            stdout.WriteLine(SdpProfile.ToJson(SdpProfile.Presets));
            return ExitCodes.Ok;
        }

        int width = SdpProfile.Presets.Max(x => x.Name!.Length);
        foreach (var preset in SdpProfile.Presets)
        {
            stdout.WriteLine($"{preset.Name!.PadRight(width)}  {preset.Description}");
        }

        return ExitCodes.Ok;
    }
}
