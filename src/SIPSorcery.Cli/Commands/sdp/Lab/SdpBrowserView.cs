//-----------------------------------------------------------------------------
// Filename: SdpBrowserView.cs
//
// Description: Holds a browser's own view of a stream, from the report its peer
// page sends (page/peerreport.js has the shape), against what our side of the
// session has agreed: the direction its transceiver came to, the codec it's
// sending, and the header extensions' IDs (docs/sdp-inspector.md, 3.2).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created, for SDP inspector step 6.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

internal static partial class SdpBrowserView
{
    [GeneratedRegex(@"\s*[\d.]+$")]
    private static partial Regex VersionRegex();

    /// <summary>Where a browser's view of a stream differs from ours.</summary>
    /// <param name="report">Its last report.</param>
    /// <param name="stream">The stream as it was agreed.</param>
    /// <param name="takes">Whether it was agreed that they send.</param>
    /// <param name="sends">Whether it was agreed that we do.</param>
    /// <param name="isPayloadTypeChecked">Whether something's been said of what's wrong with their packets already.</param>
    public static IEnumerable<SdpPacketCheck> Check(JsonObject report, MediaStreamSnapshot stream, bool takes, bool sends, bool isPayloadTypeChecked)
    {
        // Between an offer and its answer a browser's parameters can be either's.
        if (stream.Mid == null || Text(report["signalingState"]) != "stable" ||
            (report["transceivers"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => Text(x["mid"]) == stream.Mid) is not JsonObject transceiver)
        {
            yield break;
        }

        var name = VersionRegex().Replace(Text(report["browser"]) ?? "the browser", "");

        if (Text(transceiver["currentDirection"]) is string direction && direction != "stopped")
        {
            if ((direction is "sendrecv" or "sendonly") != takes)
            {
                yield return Odd($"{name} says it {(takes ? "isn’t" : "is")} sending, although it was agreed that it {(takes ? "would" : "wouldn’t")}.");
            }

            if ((direction is "sendrecv" or "recvonly") != sends)
            {
                yield return Odd($"{name} says it {(sends ? "isn’t" : "is")} receiving, although it was agreed that it {(sends ? "would" : "wouldn’t")}.");
            }
        }

        if (!isPayloadTypeChecked)
        {
            var agreed = SdpPacketWatch.PayloadTypes(stream);

            foreach (var rtp in Objects(transceiver["out"]))
            {
                if (rtp["flowing"] is JsonValue flowing && flowing.TryGetValue<bool>(out var isFlowing) && isFlowing &&
                    Number(rtp["payloadType"]) is int type && !agreed.Contains(type))
                {
                    yield return Odd($"{name} says it’s sending payload type {type} ({Text(rtp["rtpmap"])?.Split('/')[0] ?? "no codec"}), which wasn’t agreed.");
                }
            }
        }

        foreach (var (uri, id) in Objects(transceiver["sendExtensions"]).Concat(Objects(transceiver["receiveExtensions"]))
            .Select(x => (Uri: Text(x["uri"]), Id: Number(x["id"]))).Distinct())
        {
            if (uri != null && id != null && stream.HeaderExtensions.FirstOrDefault(x => x.Uri == uri)?.RemoteId is int ours && ours != id)
            {
                yield return Odd($"{name} has {uri} as header extension {id}, and SIPSorcery has it as {ours}.");
            }
        }
    }

    private static SdpPacketCheck Odd(string text) => new(SdpPacketSeverity.Odd, null, text);

    private static IEnumerable<JsonObject> Objects(JsonNode? node) => (node as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();

    // The report is the page's word, so nothing in it is sure to be what it should.
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;
}
