# SIPSORCERY002

**The media snapshot's shape may still change.**

`RTPSession.GetMediaSnapshot()` returns a `MediaSessionSnapshot`: a read-only copy of what the
offers and answers so far have agreed for a session's media streams, and how they stand. It's
for diagnostics, and it's the first piece of the SDP inspector planned in
[docs/sdp-inspector.md](../sdp-inspector.md). The method and the snapshot's types
(`MediaSessionSnapshot`, `PeerConnectionSnapshot`, `DataChannelSnapshot`, `MediaStreamSnapshot`,
`FormatSnapshot`, `FecSnapshot`, `HeaderExtensionSnapshot` and `MediaStreamSecurity`) are marked
with [`ExperimentalAttribute`](https://learn.microsoft.com/dotnet/api/system.diagnostics.codeanalysis.experimentalattribute),
so using them is a compile error until this diagnostic is suppressed.

That isn't because they're unsafe. Taking a snapshot changes nothing in the session, and a
snapshot holds only values (strings, numbers, enums and lists of those), so keeping one keeps
nothing else alive. It's because the inspector is new: while it's being built, properties may be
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
```

A snapshot taken on another thread while a description is being set may have some streams from
before the description and some from after it.
