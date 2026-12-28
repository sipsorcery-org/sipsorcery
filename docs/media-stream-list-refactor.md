# One media stream list – plan

How to move `RTPSession` from three lists of media streams (audio, video and text) to one. It was
written on 27 December 2026 from master at `a62480e0d`, and line numbers are as of that commit.
Where something was found by reading the code and not by running it, it says so.

**Where it's got to** (28 December 2026): all five steps are done, and `RTPSession` has gone from
4,192 lines to 3,742. Step by step: step 0 done (PR #2192): B1 is fixed, and
`RTPSessionStreamOrderUnitTest` pins the search order. Step 1 done (PR #2193):
`MediaStreamCollection` has every stream, and the SDP is built from it. Step 2 done (PR #2194): the
plain loops go through the collection. Step 3 done (PR #2195): so does
adding and removing tracks, which fixes B3. Step 4 done (PR #2196): so
does the receive path, which fixes B2. Step 5 done: `MediaStreams` is public, and the callers use it.
The [open questions](#5-open-questions) are what's left.

## Summary

- **Why.** The same logic is written out three times, once per kind, in about 700 of
  `RTPSession`'s 4,192 lines. Each copy can drift from the others, and a fourth kind would need a
  fourth copy. The order across the lists has to be put back by sorting, and the lists are read by
  the receive threads with nothing guarding them against a track being added.
- **What.** An internal class, `MediaStreamCollection`, owns the streams: one list, in the order
  they were added. `RTPSession` asks it for streams instead of looping over three lists.
- **What stays.** Every public and protected member, including `AudioStreamList`,
  `VideoStreamList` and `TextStreamList`, and the `AudioStream`, `VideoStream` and `TextStream`
  classes. What's sent, and the SDP, don't change.
- **The main trap.** Today's searches go through audio, then video, then text. One list in the
  order added gives a different first match in a session that added video first
  ([section 2.2](#22-two-orders)). The steps keep today's order everywhere.
- **Order.** Fix one bug in place and pin the search order with tests, add the collection, then
  collapse the copies in three PRs, then move the callers outside `RTPSession`
  ([section 3](#3-steps)). Any step can be the last: each leaves the code working and simpler.

## 1. Where things are now

### 1.1 The copies

All in `src/SIPSorcery/net/RTP/RTPSession.cs`:

| Lines | What | Differs by kind? |
|---|---|---|
| 490-503 | `AcceptRtpFromAny` setter | No |
| 1664-1713 | `GetOrCreate{Audio,Video,Text}Stream` | Only the class made |
| 1963-1976 | Formats negotiated events | Yes: a method per class |
| 2045-2073 | `GetMediaStream(kind, index)`, `GetOrCreateMediaStream` | No |
| 2219-2269 | `RemoveLocalTrack` | No |
| 2294-2375 | `RemoveRemoteTrack` | No |
| 2541-2578 | `SetGlobalDestination`, `SetGlobalSecurityContext` | No |
| 2593-2741 | `GetNext{Audio,Video,Text}StreamBy{Local,Remote}Track`, six methods | No |
| 2747-2765 | First relay and server reflexive end points | No |
| 2863-2922 | `GetSdpLocalAddress`, the stream's destination | No |
| 3082-3128 | `Start` | Only the `Is…Started` flag |
| 3284-3306 | `Close` | No |
| 3763-3782 | `GetMediaStreamFromMid` | Leaves text out ([1.4](#14-found-on-the-way)) |
| 3820-3930 | Lookups by payload type, port and SSRC | No |

### 1.2 The order is kept separately

Each stream has a `MediaInsertionOrder`, set from a counter when it's made. Four places join the
lists and sort by it to get back the order one list would have had: `GetMediaStreamsForSdp`
(line 3038), `RTCPeerConnection.ProcessRemoteTracks` and `getTransceivers` (lines 1585 and 2862),
and `MediaSessionSnapshotBuilder` (line 44).

It's the order the streams were **added**, not always the order of the m-lines. A session that
added audio then video and is offered video then audio keeps the streams in the first order, and
`SdpBuilder` places the m-lines from the remote description. One list doesn't change that.

### 1.3 Callers outside `RTPSession`

- **Library:** `RTCPeerConnection` (eight uses in four places), `MediaSessionSnapshotBuilder`, and
  `SdpNegotiationSnapshot.TakeSnapshot`, which has a parameter per kind.
- **Tools:** the CLI's SDP lab and the softphone's `Phone.cs`. Most of their uses join the lists.
- **Tests:** eight files, mostly `VideoStreamList[n]` and `AudioStreamList[n]`.

Nothing in the repo adds to or removes from the lists other than `GetOrCreate…Stream`, and nothing
overrides the protected virtual `GetOrCreate…Stream` or `GetNext…StreamByLocalTrack`. Applications
outside the repo could do both.

### 1.4 Found on the way

- **B1. A stream made by a remote offer ignored `AcceptRtpFromAny`** (confirmed by running it;
  fixed in step 0).
  With `AcceptRtpFromAny` set and only an audio track, an offer of audio and video gave a video
  stream with it false, and it was still false after `addTrack` put a video track on that stream, so
  video from an address the SDP didn't give wasn't followed. Only the `GetNext…` methods copied the
  setting, and only to streams they made themselves; `ApplyNegotiation` makes streams with
  `GetOrCreateMediaStream`, and didn't.
- **B2. The lists aren't safe to read while a track is added** (confirmed by a test in step 4;
  fixed there). The receive path went through each `List<T>` for every packet, with no lock.
  `addTrack`, or an offer with a new m-line, on another thread during a call could make the
  enumerator throw `InvalidOperationException`. For a packet from a UDP socket that's caught and
  logged as an error, and the packet is lost; it doesn't end the call.
- **B3. The first text stream added to a connected peer connection got no SRTP keys**, nor did the
  first audio stream where video is the primary (found in step 3, confirmed by a test on `RTPSession`;
  fixed there). The six `GetNext…` methods weren't quite copies: the video ones always gave a new
  stream the primary stream's keys and destination, the others only from the second stream of the
  kind on. `RTCPeerConnection` hands its keys to every stream once, when DTLS completes, so a stream
  added after that without them stayed without them.
- **Only the first stream of each kind is checked for SRTP keys** (by reading) in
  `IsSecureContextReady` and `IsAwaitingSecureContext`. With DTLS all the streams get their keys
  together. With SDES each has its own, so a second audio stream could still be waiting. Whether
  that loses packets isn't known. Not changed here: see [section 5](#5-open-questions).
- **Text has no MID routing.** `GetMediaStreamFromMid` leaves text out, and `SdesMidExtension` is
  declared for audio and video only, so an `extmap` for it on a text m-line is ignored. We never
  agree it for text, so a far end shouldn't send it. One list alone wouldn't add it, and this plan
  doesn't.

## 2. The target design

### 2.1 `MediaStreamCollection`

Internal, in `src/SIPSorcery/net/RTP/Streams`, with no knowledge of sockets, SDP or the session:

```csharp
internal sealed class MediaStreamCollection
{
    // In the order added. A new array replaces it on each add, so a reader never sees a change.
    public MediaStream[] All { get; }

    // Audio, then video, then text; each in the order added. Today's search order.
    public MediaStream[] ByKind { get; }

    public MediaStream[] OfKind(SDPMediaTypesEnum kind);
    public void Add(MediaStream stream);          // sets MediaInsertionOrder

    // Step 4.
    public MediaStream FindBySsrc(uint ssrc);
    public MediaStream FindByPayloadType(int payloadType);
    public MediaStream FindByRtpPort(int port);
}
```

They're arrays rather than `IReadOnlyList`, so that going through one for every packet doesn't
allocate an enumerator.

- **Threads.** `Add` takes a lock, builds new arrays and publishes them together. Readers take no
  lock, and the receive path allocates nothing per packet. This fixes B2 for the library's own reads.
- **Nothing is removed.** Streams stay for the life of the session today, since an m-line is never
  removed (RFC 3264 section 8), and that stays so.
- **`Index` stays**, as the position within the kind. The public `…ByIndex` events carry it, and
  the negotiator matches m-lines to streams by it.

### 2.2 Two orders

`ByKind` exists because the first match is visible to applications. In a session that added video
first, searching `All` instead would change:

- which stream gets a packet matched by payload type, when both kinds use the same number;
- which stream gets a packet matched by port, when they share one;
- which stream's destination picks the address in the SDP's `c=` line;
- the order of the formats negotiated events, and of the RTCP BYEs on closing.

So every search and loop moved in steps 2 to 4 uses `ByKind`. `All` is for the four places that
sort by `MediaInsertionOrder` now.

### 2.3 The public surface

- **The three lists** stay as `List<T>` properties holding the same objects, and
  `GetOrCreate…Stream` appends to the matching one. They become a copy for applications, which the library doesn't read. B2 stays
  for an application that enumerates one while a track is added.
- **An application that adds to a list itself** is no longer noticed by the session. That's the one
  behaviour this plan gives up ([section 5](#5-open-questions)).
- **The protected virtual methods** are still called, so overrides still work. An override of
  `GetOrCreateAudioStream` or `GetNextAudioStreamByLocalTrack` can only have added its stream to the
  public list, so the session adds the stream it gets back to the collection if it isn't there.
- **New:** `public IReadOnlyList<MediaStream> MediaStreams`, for the callers that joined the three
  lists. It's `All` in a read-only wrapper, so an application can't change the session's own array.

Package validation compares the API with the NuGet baseline on `dotnet pack`. Adding a property
passes; removing or retyping the lists wouldn't.

## 3. Steps

Each is a PR of its own.

**Step 0: fix B1 and pin the order.** *Done.* `ApplyNegotiation` gives a stream it makes the
session's `AcceptRtpFromAny`, and leaves one that's there already alone, since an application can set
a stream's own. `RTPSessionStreamOrderUnitTest` has sessions that add video before audio, for the
payload type and port matches, the `c=` address, and the order of the events and of closing. Each of
those tests fails if the code goes through video first.

**Step 1: the collection.** *Done.* `GetOrCreate…Stream` adds to `MediaStreamCollection`, which
takes over `m_nextMediaInsertionOrder`. `ByKind` replaces `GetAllMediaStreams`, `GetMediaStream` by
kind and index uses `OfKind`, and `GetMediaStreamsForSdp` uses `All` without the sort. From here a
stream an application adds to a public list itself isn't in the SDP (open question 1).

**Step 2: the plain loops.** *Done.* `AcceptRtpFromAny`, `SetGlobalDestination`,
`SetGlobalSecurityContext`, the relay and reflexive end points, `GetSdpLocalAddress`, `Start` and
`Close` each have one loop. For the formats negotiated events, an internal virtual
`CheckFormatsNegotiation` on `MediaStream` calls each class's public method.

- `Start` keeps its three flags and what they do: once a stream of a kind has started, calling it
  again starts no others of that kind.
- `GetSdpLocalAddress` changes in one case. If the machine has no route to a stream's destination it
  tries the next stream, where before it went on to the next kind.
- `ApplyCreatedDescription` still raises the events for audio and video itself. They're for codecs
  chosen by codec preferences, which text doesn't have.

**Step 3: adding and removing tracks.** *Done.* `RemoveLocalTrack` and `RemoveRemoteTrack` each
look for the track once. One method, `GetNextStream`, replaces the six `GetNext…` ones: it's given
what makes a stream free for the track, local or remote. The three protected virtual ones call it. A
new stream always gets the primary stream's keys and destination, which fixes B3; a session with no
primary stream (anything but a peer connection) has none to give. `RTPSessionTrackUnitTest` covers
which stream a track goes on, for each kind, local and remote.

**Step 4: the receive path.** *Done.* The SSRC, payload type and port lookups are `FindBySsrc`,
`FindByPayloadType` and `FindByRtpPort` on the collection, and the MID lookup reads from it. This
fixes B2: the test that receives packets while tracks are added failed every time on step 3's code.
Packets per second are the same or slightly up (300 ns a packet for one audio and one video stream,
before and after; 332 ns before and 317 after for eight audio and one video), with no more
allocated per packet.

**Step 5: the callers.** *Done.* `MediaStreams` is public. `SdpNegotiationSnapshot.TakeSnapshot` takes one
list and splits it by kind itself. `RTCPeerConnection`, `MediaSessionSnapshotBuilder`, the CLI and
the softphone read `MediaStreams` instead of joining lists. The peer connection's three places leave
text out through one property, `AudioAndVideoStreams`, and `RTCPeerConnectionStreamOrderUnitTest`
covers that and the order. The SDP lab's lines on the packets of each stream are now in m-line order,
where they had audio first.

### Not in this plan

- **Matching m-lines to streams by MID or m-line position** rather than by kind and count. One list
  makes it possible, but it changes negotiation, so it needs its own plan.
- Reusing a stopped m-line for a new stream.
- The per-kind properties (`AudioLocalTrack`, `VideoDestinationEndPoint` and so on) and `Send…`
  methods. They're thin, and most applications have one stream of each kind.

## 4. Testing

- **The SDP golden tests** (`test/unit/net/SDP/Golden`) must pass with no change to the expected
  files, at every step. They record the SDP and each stream's state.
- **The unit tests** for renegotiation, `CreateAnswer`, FEC, MID routing and secure context
  buffering cover most of steps 2 to 4.
- **New:** the order tests from step 0; the collection's own tests; and, for step 4, a test that
  sends packets on one thread while another adds streams. Run that one against step 3's code first,
  to see whether B2 can be made to happen.
- **The browser interop tests** for steps 3 and 5.

## 5. Open questions

1. **Can the session stop noticing streams an application adds to the public lists?** I'd say yes:
   nothing in the repo does it, and such a stream already lacks a `MediaInsertionOrder` unless the
   application sets one. It belongs in the release notes.
2. **Should the three lists be marked obsolete** once `MediaStreams` exists? I'd wait a release:
   they're a convenient way to reach the second stream of a kind.
3. **Should the SRTP key checks cover every stream?** Try it with SDES and two audio streams first.
   If packets are lost, it's a fix of its own, before or after this.
4. **Should text get MID routing?** Only if a WebRTC peer that sends RTP text turns up.
