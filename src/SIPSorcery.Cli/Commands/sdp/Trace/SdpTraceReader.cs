//-----------------------------------------------------------------------------
// Filename: SdpTraceReader.cs
//
// Description: Reads an SDP trace (SdpTraceWriter has the format) and checks
// it: the header first, of a version this reader knows, then one JSON object
// per line, each with its event. Events it doesn't know are kept, for a later
// writer's. A trace that isn't one says which line, and why.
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

using System.Text.Json;
using System.Text.Json.Nodes;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpTraceException : Exception
{
    public SdpTraceException(string message) : base(message)
    { }
}

/// <summary>
/// A trace as read: its header and its events, in order.
/// </summary>
internal sealed class SdpTrace
{
    public SdpTrace(JsonObject header, IReadOnlyList<JsonObject> events)
    {
        Header = header;
        Events = events;
    }

    public JsonObject Header { get; }

    public IReadOnlyList<JsonObject> Events { get; }

    /// <summary>Whether the trace says it was redacted.</summary>
    public bool IsRedacted => Header["redacted"]?.GetValue<bool>() == true;

    /// <summary>The events of one kind.</summary>
    public IEnumerable<JsonObject> Of(string kind) => Events.Where(x => x["event"]?.GetValue<string>() == kind);
}

internal static class SdpTraceReader
{
    /// <param name="text">The trace's text.</param>
    /// <param name="name">What to call it in an error: its file's name.</param>
    public static SdpTrace Read(string text, string name)
    {
        JsonObject? header = null;
        var events = new List<JsonObject>();
        var lines = text.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();

            if (line.Length == 0)
            {
                continue;
            }

            JsonObject e;

            try
            {
                e = JsonNode.Parse(line) as JsonObject ?? throw new SdpTraceException($"{name} line {i + 1} isn't a JSON object.");
            }
            catch (JsonException excp)
            {
                throw new SdpTraceException($"{name} line {i + 1} isn't JSON: {excp.Message}");
            }

            var kind = e["event"] is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;

            if (kind == null)
            {
                throw new SdpTraceException($"{name} line {i + 1} has no event.");
            }

            if (header == null)
            {
                header = kind == "header" ? e : throw new SdpTraceException($"{name} doesn't start with a header: it isn't an SDP trace.");
                CheckHeader(header, name);
            }
            else
            {
                events.Add(e);
            }
        }

        return new SdpTrace(header ?? throw new SdpTraceException($"{name} is empty."), events);
    }

    private static void CheckHeader(JsonObject header, string name)
    {
        var format = header["format"] is JsonValue f && f.TryGetValue<string>(out var s) ? s : null;

        if (format != SdpTraceFormat.NAME)
        {
            throw new SdpTraceException($"{name} is a {format ?? "trace of no format"}, not a {SdpTraceFormat.NAME}.");
        }

        int version = header["version"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;

        if (version < 1 || version > SdpTraceFormat.VERSION)
        {
            throw new SdpTraceException($"{name} is version {version} of the trace format, and this sipsorcery reads up to " +
                $"version {SdpTraceFormat.VERSION}: a later sipsorcery will read it.");
        }
    }
}
