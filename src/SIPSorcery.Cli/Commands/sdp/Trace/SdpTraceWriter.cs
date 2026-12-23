//-----------------------------------------------------------------------------
// Filename: SdpTraceWriter.cs
//
// Description: Writes an SDP trace: JSON lines, one event per line, that the
// inspector page shows (docs/sdp-inspector.md, 3.4). The first line is the
// header; then, in the order they happened:
//
//   description  a description set on the session, ours or theirs: the
//                library's SdpDescriptionRecord as System.Text.Json writes
//                it (camelCase, enums by name), less its before and after
//                snapshots, with the step's label, the file it came from,
//                and the standards marks on it.
//   snapshot     the session's streams (MediaSessionSnapshot): at the start,
//                after each description (with its sequence), and, with the
//                cause "change", when sdp lab finds it's different later:
//                ICE and DTLS done, an SSRC received, a direction set.
//   note         anything else worth a line, with an SDP if it's about one.
//   peer         sdp lab's far end, as it is on its own side: in loopback the
//                other session's streams (snapshot), and in a browser what its
//                page reports (browser; page/peerreport.js has its shape).
//   transport    sdp lab: our peer connection's ICE, DTLS and SCTP states, when
//                they change.
//   observed     sdp lab: what our streams' packets show against what the last
//                exchange agreed (SdpPacketWatch.cs), with their counts
//                (RtpStreamCounters): when it changes, and otherwise every
//                ten seconds.
//
// A reader skips events it doesn't know. A trace is redacted
// (SdpTraceRedactor) unless asked not to be.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 3.
// 21 Dec 2026  Aaron Clauson   WriteStep and WritePeer, for sdp lab (step 4).
// 22 Dec 2026  Aaron Clauson   WriteBrowser and WriteTransport, for its browser and WHIP modes (step 5).
// 22 Dec 2026  Aaron Clauson   WriteObserved, for what the packets show (step 6).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

internal static class SdpTraceFormat
{
    /// <summary>The header's format name.</summary>
    public const string NAME = "sipsorcery-sdp-trace";

    /// <summary>The format's version. A reader refuses a later one.</summary>
    public const int VERSION = 1;

    /// <summary>
    /// How the library's types are written: camelCase, enums by name, nulls left out, one line each. Characters
    /// are only escaped where JSON needs it, so the SDP reads as it is.
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>An assembly's version, as its package has it.</summary>
    public static string VersionOf(Assembly assembly)
        => assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
           ?? assembly.GetName().Version?.ToString()
           ?? "unknown";
}

internal sealed partial class SdpTraceWriter
{
    /// <summary>The cause of a snapshot written between descriptions, because the session had changed.</summary>
    public const string CHANGE = "change";

    [GeneratedRegex(@" #\d+$")]
    private static partial Regex SequenceNumberRegex();

    private static readonly Regex _sequenceNumber = SequenceNumberRegex();

    private readonly TextWriter _writer;
    private readonly SdpTraceRedactor? _redactor;

    /// <param name="writer">Where the lines go.</param>
    /// <param name="redact">Whether to redact each event (the default for any trace that's saved or shown).</param>
    public SdpTraceWriter(TextWriter writer, bool redact)
    {
        _writer = writer;
        _redactor = redact ? new SdpTraceRedactor() : null;
    }

    public bool IsRedacted => _redactor != null;

    /// <summary>
    /// The first line: the format, the tool and library that wrote it, when, and each side.
    /// </summary>
    /// <param name="tool">What wrote the trace, such as "sipsorcery sdp explain".</param>
    /// <param name="at">When the trace began.</param>
    /// <param name="ours">Our side: the session type and profile.</param>
    /// <param name="theirs">The far end, as far as it's known.</param>
    public void WriteHeader(string tool, DateTime at, JsonObject ours, JsonObject theirs)
    {
        _redactor?.Redact(ours);
        _redactor?.Redact(theirs);

        WriteLine(new JsonObject
        {
            ["event"] = "header",
            ["format"] = SdpTraceFormat.NAME,
            ["version"] = SdpTraceFormat.VERSION,
            ["tool"] = tool,
            ["library"] = SdpTraceFormat.VersionOf(typeof(RTPSession).Assembly),
            ["at"] = at.ToUniversalTime(),
            ["redacted"] = IsRedacted,
            ["ours"] = ours,
            ["theirs"] = theirs,
        });
    }

    /// <summary>
    /// A description set on the session: its record, less the snapshots, which a snapshot event after it has.
    /// </summary>
    public void WriteDescription(SdpDescriptionRecord record, string? label, string? source, IEnumerable<string> marks)
    {
        var e = new JsonObject { ["event"] = "description", ["label"] = label, ["source"] = source };
        var fields = JsonSerializer.SerializeToNode(record, SdpTraceFormat.JsonOptions)!.AsObject();

        foreach (var name in fields.Select(x => x.Key).ToList())
        {
            var value = fields[name];
            fields.Remove(name);

            if (name != "before" && name != "after")
            {
                e[name] = value;
            }
        }

        e["marks"] = new JsonArray(marks.Select(x => (JsonNode)x!).ToArray());
        Write(e);
    }

    /// <summary>
    /// The session's streams at a moment.
    /// </summary>
    /// <param name="cause">Why: start, description or state; or change, for one between descriptions.</param>
    /// <param name="sequence">For a description's, its sequence.</param>
    public void WriteSnapshot(MediaSessionSnapshot snapshot, DateTime at, string cause, long? sequence = null, string? label = null)
    {
        Write(new JsonObject
        {
            ["event"] = "snapshot",
            ["at"] = at.ToUniversalTime(),
            ["cause"] = cause,
            ["sequence"] = sequence,
            ["label"] = label,
            ["snapshot"] = JsonSerializer.SerializeToNode(snapshot, SdpTraceFormat.JsonOptions),
        });
    }

    /// <summary>
    /// The other session's streams, in loopback, where its own snapshot is the far end's view.
    /// </summary>
    public void WritePeer(MediaSessionSnapshot snapshot, DateTime at, long? sequence = null)
    {
        Write(new JsonObject
        {
            ["event"] = "peer",
            ["at"] = at.ToUniversalTime(),
            ["sequence"] = sequence,
            ["snapshot"] = JsonSerializer.SerializeToNode(snapshot, SdpTraceFormat.JsonOptions),
        });
    }

    /// <summary>
    /// A browser's view of the session, as its page reports it: its transceivers, their parameters and stats
    /// (Commands/sdp/page/peerreport.js has the shape).
    /// </summary>
    public void WriteBrowser(JsonObject report, DateTime at)
    {
        Write(new JsonObject { ["event"] = "peer", ["at"] = at.ToUniversalTime(), ["browser"] = report });
    }

    /// <summary>
    /// A peer connection's ICE, DTLS and SCTP states, when one of them has changed.
    /// </summary>
    public void WriteTransport(PeerConnectionSnapshot pc, DateTime at)
    {
        Write(new JsonObject
        {
            ["event"] = "transport",
            ["at"] = at.ToUniversalTime(),
            ["iceConnectionState"] = pc.IceConnectionState.ToString(),
            ["connectionState"] = pc.ConnectionState.ToString(),
            ["isDtlsClient"] = pc.IsDtlsClient,
            ["isDtlsComplete"] = pc.IsDtlsComplete,
            ["sctpState"] = pc.SctpState?.ToString(),
        });
    }

    /// <summary>
    /// What the packets of our streams show against what was agreed, with their counts.
    /// </summary>
    public void WriteObserved(IReadOnlyList<SdpObservedStream> streams, DateTime at)
    {
        Write(new JsonObject
        {
            ["event"] = "observed",
            ["at"] = at.ToUniversalTime(),
            ["streams"] = JsonSerializer.SerializeToNode(streams, SdpTraceFormat.JsonOptions),
        });
    }

    /// <param name="sdp">An SDP the note is about, such as one edited by hand before it was sent.</param>
    public void WriteNote(DateTime at, string text, IEnumerable<string>? marks = null, string? sdp = null)
    {
        var e = new JsonObject { ["event"] = "note", ["at"] = at.ToUniversalTime(), ["text"] = text, ["sdp"] = sdp };
        var list = marks?.ToList();

        if (list?.Count > 0)
        {
            e["marks"] = new JsonArray(list.Select(x => (JsonNode)x!).ToArray());
        }

        Write(e);
    }

    private void Write(JsonObject e)
    {
        _redactor?.Redact(e);
        WriteLine(e);
    }

    private void WriteLine(JsonObject e)
    {
        // A null property is left out, as the library types' are.
        foreach (var name in e.Where(x => x.Value == null).Select(x => x.Key).ToList())
        {
            e.Remove(name);
        }

        _writer.WriteLine(e.ToJsonString(SdpTraceFormat.JsonOptions));
    }

    /// <summary>
    /// The trace of an sdp explain run: each step's description and the state it left, its marks and notes.
    /// </summary>
    public static string ForExplanation(SdpProfile profile, IReadOnlyList<SdpInput> inputs, SdpExplanation explanation,
        bool redact, DateTime at)
    {
        var text = new StringWriter { NewLine = "\n" };
        var writer = new SdpTraceWriter(text, redact);

        writer.WriteHeader(
            $"sipsorcery sdp explain {SdpTraceFormat.VersionOf(typeof(SdpTraceWriter).Assembly)}",
            at,
            new JsonObject
            {
                ["session"] = explanation.Session,
                ["profile"] = JsonNode.Parse(profile.ToJson()),
            },
            new JsonObject
            {
                // A sequence file's descriptions are "file #1", "file #2": the far end is the file.
                ["name"] = string.Join(", ", inputs.Select(x => _sequenceNumber.Replace(x.Name, "")).Distinct()),
            });

        foreach (var step in explanation.Steps)
        {
            writer.WriteStep(step, at);
        }

        return text.ToString();
    }

    /// <summary>
    /// A step of a session runner: its description and the state it left, its marks and notes.
    /// </summary>
    /// <param name="at">When, for a step with no record of its own.</param>
    public void WriteStep(SdpRunStep step, DateTime at)
    {
        var when = step.Record?.At ?? at;

        if (step.Record != null)
        {
            WriteDescription(step.Record, step.Heading, step.Source, step.Marks);

            if ((step.Record.After ?? step.Snapshot) is MediaSessionSnapshot after)
            {
                WriteSnapshot(after, when, "description", step.Record.Sequence);
            }
        }
        else if (step.Snapshot != null && (step.Action == "start" || step.Action == "state"))
        {
            WriteSnapshot(step.Snapshot, when, step.Action, label: step.Heading);

            if (step.Marks.Count > 0)
            {
                WriteNote(when, step.Heading, step.Marks);
            }
        }
        else if (step.Marks.Count > 0)
        {
            WriteNote(when, step.Heading, step.Marks);
        }

        foreach (var note in step.Notes)
        {
            WriteNote(when, $"{step.Heading}: {note}");
        }
    }
}
