# SIPSORCERY002

**The SDP inspector's types may still change.**

Three pieces of the SDP inspector planned in [docs/sdp-inspector.md](../sdp-inspector.md) are in
the library, for diagnostics:

- `RTPSession.GetMediaSnapshot()` returns a `MediaSessionSnapshot`: a read-only copy of what the
  offers and answers so far have agreed for a session's media streams, and how they stand.
- `RTPSession.OnDescriptionSet` is raised once for each description set on a session, local or
  remote, whether it succeeded or failed, with an `SdpDescriptionRecord`: the SDP, the result, what
  the negotiation decided for each of a remote description's m-lines, and a snapshot before and
  after. For a peer connection it comes after the signalling state change and the track events,
  which `OnRemoteDescriptionChanged` doesn't.
- `MediaStream.GetCounters()` returns an `RtpStreamCounters`: a copy of the counts of the RTP packets
  the stream has sent and received, by payload type and header extension ID, the SSRCs received and
  the packets dropped. The counting starts with the first call, which returns zeros.

The methods, the event and their types (`MediaSessionSnapshot`, `PeerConnectionSnapshot`,
`DataChannelSnapshot`, `MediaStreamSnapshot`, `FormatSnapshot`, `FecSnapshot`,
`HeaderExtensionSnapshot`, `MediaStreamSecurity`, `SdpDescriptionRecord`, `SdpMediaDecision`,
`SdpMediaOutcome`, `SdpCryptoDecision`, `SdpCryptoOutcome`, `SdpOmittedStream` and
`RtpStreamCounters`) are marked
with [`ExperimentalAttribute`](https://learn.microsoft.com/dotnet/api/system.diagnostics.codeanalysis.experimentalattribute),
so using them is a compile error until this diagnostic is suppressed.

That isn't because they're unsafe. Taking one changes nothing in the session, other than to start
the counting, and they hold only values (strings, numbers, times, enums and lists of those), so keeping one
keeps nothing else alive. A record's `Sdp` is the SDP, though, with whatever it has: ICE
credentials, DTLS fingerprints and SDES keys. Redact it before it's shared. It's because the inspector is new: while it's being built, properties may be
renamed, moved or added in a minor release without a breaking-change note. The mark is meant to
come off once the inspector has settled.

## Suppressing it

For a whole project, in the csproj:

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);SIPSORCERY002</NoWarn>
</PropertyGroup>
```

For a single file or region:

```csharp
#pragma warning disable SIPSORCERY002
```

## Using it

```csharp
#pragma warning disable SIPSORCERY002
var snapshot = peerConnection.GetMediaSnapshot();

foreach (var stream in snapshot.Streams)
{
    Console.WriteLine($"{stream.Kind}[{stream.Index}] mid {stream.Mid}: we {stream.LocalStatus}, they {stream.RemoteStatus}, sending {stream.Sending?.Rtpmap ?? "nothing"}");
}

// It holds only values, so a JSON serialiser writes it as it is.
var json = System.Text.Json.JsonSerializer.Serialize(snapshot);

peerConnection.OnDescriptionSet += record =>
{
    Console.WriteLine($"{record.Sequence}: {(record.IsLocal ? "our" : "their")} {record.Type}, {record.Result} {record.FailureReason}");

    foreach (var media in record.Media)
    {
        Console.WriteLine($"  m-line {media.MLineIndex} {media.Kind}[{media.StreamIndex}]: {media.Outcome}, we {media.LocalStatus}, they {media.RemoteStatus}");
    }
};
```

To see whether the packets are what was agreed, compare the counters with the snapshot:

```csharp
var audio = peerConnection.AudioStream;
audio.GetCounters();        // Start counting.
await Task.Delay(1000);
var counters = audio.GetCounters();

foreach (var (payloadType, packets) in counters.PacketsInByPayloadType)
{
    Console.WriteLine($"received {packets} packets with payload type {payloadType}");
}
Console.WriteLine($"dropped {counters.UnknownPayloadTypeIn} for their payload type");
```

A snapshot taken on another thread while a description is being set may have some streams from
before the description and some from after it.
