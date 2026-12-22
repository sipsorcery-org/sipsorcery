//-----------------------------------------------------------------------------
// Filename: SdpExplanation.cs
//
// Description: What "sipsorcery sdp explain" takes and makes: the far end's
// descriptions, and what came of them. Apart from the command, so the trace
// writer has no need of the CLI's: test/browser compiles it and the lab in.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 2, in SdpExplainCommand.cs.
// 22 Dec 2026  Aaron Clauson   Moved here (step 5).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Text.Json.Serialization;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

/// <summary>
/// One description from the far end, and where it came from.
/// </summary>
internal sealed record SdpInput(string Name, string Sdp);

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
