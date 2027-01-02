# ICE and TURN refactor – plan

How to take the TURN client and the other jobs `RtpIceChannel` has picked up out of it, into
classes of their own, so that no class in the ICE code is much over 1,000 lines. It was written
on 20 December 2026 from master at `131012011`, for the task in
[issue 1226](https://github.com/sipsorcery-org/sipsorcery/issues/1226): "Refactor for ICE & TURN
logic. Currently TURN logic is interspersed with the ICE negotiation logic." Line numbers are as
of that commit; PR #2094 (ICE passwords from a cryptographic random generator), merged after it,
moves `RtpIceChannel.cs` from line 126 on down by five. Where something was found by reading the
code and not by running it, it says so.

**Where it's got to** (2 January 2027): step 0 (PR #2122) fixed I1, I2, B1 and B2 in place.
Step 1 (PR #2125) added the golden transcripts and the clock, and the transcripts found I5, I6
and B6; I5 and B6 were then fixed in place (PR #2127). PR #2098, merged, fixed I4. Step 2 moved the
TCP and TLS connections into `IceServerConnections` (PR #2204), and B3 was then fixed in it. Running
that fix on Linux found B7, since fixed (PR #2213). Step 3 made one sender for the requests to the
servers. Step 4, `TurnClientAllocation`, is done, with a fix for B8. Step 5 made one receive path
for relayed packets. I6 was then fixed in place. Step 6 moved
gathering into `IceGatherer`, and step 7 the remote candidates into
`IceRemoteCandidates`. Step 8 split the checklist, the checks and the nomination into classes of their
own, and fixed B4. Step 9 put `TurnClient` on `TurnClientAllocation`, the last of the steps. I3 was fixed
after it. What's left is in the [open questions](#6-open-questions).

## Summary

- **Why.** `RtpIceChannel` is 4,500 lines. In June it was 2,530; nearly all of the growth came
  after late November (ICE restart, TURN over TCP queueing, channel bindings, gathering from every
  server at once). About 1,400 of those lines are a TURN client: the TCP and TLS connections to
  the servers, the allocations, permissions and channel bindings, and the framing of relayed
  data. The TURN client's state is spread over four classes (`RtpIceChannel`, `IceServer`,
  `ChecklistEntry`, `RTPChannel`), and a second TURN client, `TurnClient`, used for SIP calls,
  has its own copy of the requests ([section 1.3](#13-the-turn-client-is-written-three-times)).
- **The rule.** As for the SDP refactor: where today's behaviour conflicts with the STUN, TURN or
  ICE standards, the standard wins, even where something may depend on the old behaviour.
  [Section 1.5](#15-where-todays-behaviour-breaks-the-standards) lists four conflicts, with the
  clause and the step that fixes each, and [section 1.6](#16-bugs-found-by-reading) five bugs
  found on the way.
- **What.** Seven internal classes, with `RtpIceChannel` kept as the public face:
  1. `IceServerConnections`: the TCP and TLS connections to STUN and TURN servers;
  2. `TurnClientAllocation`: one per TURN server, everything TURN: the allocation, permissions
     per peer address, channel bindings, framing both ways, refreshes;
  3. `IceGatherer`: host candidates and the STUN/TURN server state machine;
  4. `IceRemoteCandidates`: the remote candidates, their ICE generations, end-of-candidates,
     the source address filter, DNS and mDNS;
  5. `IceChecklist`: the candidate pairs and their lock;
  6. `IceConnectivityChecks`: checks, binding requests and responses, role conflicts;
  7. `IceNomination`: which pair to nominate, and which of the remote peer's nominations to use;

  and `TurnClient` rebuilt on `TurnClientAllocation`.

  ICE sees a relay as a narrow internal interface: send to a peer through it, ask whether a peer
  can be reached through it yet, keep the peer in use alive
  ([section 2.2](#22-the-seam-between-ice-and-turn)).
- **What stays.** The public and protected surface: every public member of `RtpIceChannel`,
  `IceServer`, `ChecklistEntry`, `IceCandidatePairStats`, `RTCIceCandidate` and `TurnClient`, and
  the protected TCP members a subclass could use. Members whose work moves keep forwarding to it.
  Package validation diffs the API against the NuGet baseline, so removing any of them is a
  decision for the release, not for this plan.
- **Order.** Fix the transaction ID and clock bugs in place; pin today's STUN and TURN traffic
  with golden transcripts; then move the TCP/TLS connections, one sender for server requests, the
  TURN allocation (the issue's actual ask), the receive path, the gatherer, the remote
  candidates, and the checklist and checks, each in its own PR
  ([section 3](#3-steps)). After the TURN steps (2 to 5) `RtpIceChannel` is about 3,100 lines;
  after all of them, about 1,000.

## 1. Where things are now

### 1.1 The code

`RtpIceChannel.cs`, by job:

| Job | Where (RtpIceChannel.cs) | ~Lines |
|---|---|---|
| TCP and TLS connections to STUN/TURN servers: sockets, `IceTcpReceiver` wiring, the TLS stream and its read loop, send queues | 180–257, 426–458, 572–576, 645–691, 708–789, 878–969, 3596–3608, 3979–4347 | 690 |
| TURN: allocation and permission requests, channel bindings, relayed send and receive, `RefreshTurn` | 170–178, 212–233, 259–270, 1624–1669, 2505–2523, 3460–3594, 3610–3977, 4349–4426, 4472–4498 | 720 |
| Gathering from STUN/TURN servers: the per-server state machine, restart | 1301–1392, 1671–1927, 3386–3458 | 420 |
| Host candidates | 1507–1622 | 120 |
| Remote candidates, ICE generations, end-of-candidates, the source address filter, mDNS/DNS | 1046–1262, 1438–1505, 4428–4470 | 330 |
| Building and scheduling the checklist | 1929–2359 | 430 |
| Connectivity checks: sending, binding requests, responses | 2473–2775, 3090–3384 | 580 |
| Nomination and renomination | 2361–2471, 2957–3088 | 240 |
| Role conflicts | 2777–2955 | 180 |
| Core: fields, state, credentials, restart, timers, events | the rest | 800 |

About 1,350 of the 4,500 lines are comments and 500 are blank. Around it:

| File | Lines | TURN in it |
|---|---|---|
| `ICE/IceServer.cs` | 698 | The allocation's state (`RelayEndPoint`, `TurnTimeToExpiry`, `ConfirmingAllocation`) and the Allocate and Refresh responses (422–617) |
| `ICE/IceChecklistEntry.cs` | 619 | Permission state per pair (229–239, 295–298), CreatePermission responses (551–610), a Refresh branch (493–506) |
| `RTP/RTPChannel.cs` | 553 | Unwraps Data indications (427–488); `SendRelay` builds Send indications (355–376) for SIP calls |
| `TURN/TurnClient.cs` | 596 | The SIP-call TURN client: Allocate, Refresh, CreatePermission, authentication (407–572) |
| `ICE/TurnTcpSendQueue.cs`, `ICE/IceTcpReceiver.cs` | 502, 328 | Already separate (PR #1699 took the receiver out in June) |

The other ICE files are under 700 lines. `TURN/TurnServer.cs` (1,471) is the server and isn't
part of this.

### 1.2 How TURN is mixed into ICE

1. **Permissions live on the candidate pair.** `ChecklistEntry` has `TurnPermissionsRequestSent`,
   `TurnPermissionsResponseAt` and `TurnPermissionError`. For a relay pair whose permission isn't
   granted, `SendConnectivityCheck` (2508–2523) sends a CreatePermission instead of the check,
   with the pair's new check transaction ID, so the response is matched like a check's and handled
   in `ChecklistEntry.GotStunResponse` (551–610), which puts the pair back to Waiting. Each
   retransmission is another "check" with a new transaction ID, over TCP as well as UDP; 25
   without an answer, or the pair's 16 s timeout, fail the pair. A relayed binding request that
   makes a peer reflexive pair marks its permission granted by hand (3207–3212, 3236–3240).
2. **`IceServer` is a STUN server's state and the TURN allocation at once.** It parses
   Allocate and Refresh responses, keeps the relay address and lifetime, and confirms the
   allocation an ICE restart keeps (`StartConfirmingAllocation`, `ForgetAllocation`).
3. **`RefreshTurn` (1624–1669) runs from `NominatedEntry`.** It refreshes the allocation, the
   permission and the channel of the nominated pair only. The permission refresh reuses the pair's
   last check transaction ID (1660; I1).
4. **`ProcessStunMessage` (2686–2775) tries three handlers in turn:** ChannelBind responses, then
   a transaction ID of an ICE server's (Allocate, Refresh, and Binding to a STUN server), then the
   checklist (checks, and CreatePermission responses).
5. **The receive path is split.** `RTPChannel` unwraps Data indications;
   `RtpIceChannel.OnRTPPacketReceived` (3879–3903) unwraps ChannelData. Which TURN server relayed
   a packet is carried through the base class's `OnStunMessageReceived` event and back into
   `ProcessStunMessage` by a `[ThreadStatic]` field, `t_relayingServer` (396–397, 624–628).
6. **The `Send` override (4482–4498) checks `NominatedEntry` on every packet** to decide whether
   to wrap it for the relay (B2).
7. **`GotStunBindingRequest` special-cases relayed requests:** the relay candidate of the
   server that relayed it, answering through it, and the permission marked done.
8. **The TCP and TLS connections are made on the first send.** The constructor makes one socket
   per TCP or TLS server URI (645–691); `SendOverTCP` (3990–4164) connects, does the TLS handshake,
   and starts the read loop when something is first sent, from whichever thread sends it (B3).

### 1.3 The TURN client is written three times

- **Five request builders in `RtpIceChannel`** (Binding to a STUN server 3423, Allocate 3465,
  Refresh 3511, CreatePermission 3562, ChannelBind 3750) each repeat the same 20 or so lines: add the
  long-term credentials if there's a nonce, choose the RTP socket or the TCP/TLS connection, log a
  failed send, raise `OnStunMessageSent`.
- **`TurnClient`** (SIP calls, `examples/SIPExamples/UserAgentClient` and others) has its own
  Allocate, Refresh, CreatePermission and `GetAuthenticatedStunRequest`, and handles their
  responses itself, without channel bindings or TCP.
- **`RTPChannel.SendRelay`** builds Send indications a third time, for `MediaStream`
  (MediaStream.cs:1162).

### 1.4 Locks and threads

Eight things are locked: `_checklistLock`, `_serverCandidatesLock`, `_timersLock`,
`_remoteCandidatesSnapshotLock`, the `_iceServerResolver` monitor, `_channelBindings` and each
`TurnChannelBinding`, `_tcpSendQueues`, and a semaphore per TLS stream. Three timers (checks every
`Ta` = 50 ms, then every 3 s once connected; ICE servers every 50 ms; TURN refresh every 2 s) and
the receive threads all run into them. From reading:

- `ProcessChecklist` holds `_checklistLock` while it sends checks, and a check on a relay pair
  can go out over TCP or TLS. `CheckIceServers` holds the `_iceServerResolver` monitor while it
  sends to every server, and the first send to a TCP or TLS server connects and does the TLS
  handshake synchronously (B3).
- `RestartIceServers` takes `_serverCandidatesLock` inside the `_iceServerResolver` monitor.
- `ProcessChecklist` is `async void`, run by the 50 ms timer with nothing to stop two runs
  overlapping, and it awaits `UpdateChecklist` for relay pairs, which can wait on the remote
  candidate's mDNS lookup (B4).

The split has to give each class its own lock and not call out of a class while holding it.

### 1.5 Where today's behaviour breaks the standards

The rule (from the SDP refactor, 10 December 2026): where existing behaviour conflicts with the
standards, the standard wins, even where an application or a peer may have come to depend on the
old behaviour. Each change is named in its PR and the release notes, with the clause.

The clauses were checked against the RFC text, except where marked.

| # | Today | The standard | Step |
|---|---|---|---|
| I1 | `RefreshTurn` sends the nominated pair's CreatePermission refresh with the pair's current transaction ID (1660): the one an answered check leaves ready for the next check (IceChecklistEntry.cs:523), or the last unanswered check's. The next check for consent goes out with it, so a CreatePermission to the TURN server and a Binding request to the peer share one ID. | RFC 8489 §5: "the client MUST choose a new transaction ID for new transactions unless the new request is bit-wise identical to the previous request and sent from the same transport address to the same IP address". | 0 |
| I2 | A check on the connected pair that isn't answered is sent again 3 s later with the same transaction ID, and so on until one is answered: `SendCheckOnConnectedPair` makes a new ID only if there's none (2653), and only an answer leaves a new one ready (IceChecklistEntry.cs:523). | RFC 7675 §5.1: "Each STUN binding request for consent MUST use a new STUN transaction identifier"; "Each STUN binding request for consent is transmitted once only." | 0 |
| I3 | The connected pair is checked every 3 s exactly (`CONNECTED_CHECK_PERIOD`, 125). | RFC 7675 §5.1: "Implementations MUST NOT set the period between checks to less than 4 seconds"; "each interval MUST be randomized from between 0.8 and 1.2 times the basic period"; a default of 5 s "SHOULD" be used. | in place, after step 9 ([open question 3](#6-open-questions)) |
| I4 | A TURNS or STUNS server's certificate is accepted whatever it is: the `SslStream` is made with `(sender, cert, chain, errors) => true` (4061–4062), since PR #1635 in May. | RFC 8489 §6.2.3: "the client MUST verify the certificate"; "The client MUST verify the identity of the server". RFC 8656 §3.1 refers TURN to it. | PR #2098 (merged) |
| I5 | The allocation's Refresh goes out with the transaction ID of the Allocate that made it, and every later Refresh with it too: an ICE server's ID is renewed after an error or an alternate server, not after a success (`IceServer.GotStunResponse`). Found by step 1's `AllocationRefreshed` transcript. | RFC 8489 §5, as I1. | in place, after step 1 |
| I6 | A request to a STUN or TURN server that isn't answered is sent again on every tick of the ICE servers timer, every 50 ms (`Ta`), with the same ID, 25 times in all (`IceServer.MAX_REQUESTS`), so a server is given up on after 1.25 s; over TCP and TLS as well as UDP (`CheckIceServer`). | RFC 8489 §6.2.1: "A client SHOULD retransmit a STUN request message starting with an interval of RTO", "doubling after each retransmission"; "the initial value for RTO SHOULD be greater than or equal to 500 ms"; "Rc SHOULD be configurable and SHOULD have a default of 7". §6.2.2: over TCP and TLS "there are no retransmissions at the STUN protocol level". | in place, after step 5 |

Not a conflict, but the model the standard has and the code doesn't: RFC 8656 keeps a
permission per allocation and peer IP address, "(but not the port)" (§2, *Permission*), lasting
5 minutes unless refreshed (§3.3). Here it's per candidate pair, so two pairs to one address on
one relay each send their own CreatePermission and can disagree about whether the address is
permitted. Step 4 keeps permissions on the allocation, per address.

### 1.6 Bugs found by reading

None of these had been reproduced when they were listed; B6, B7 and B8 have been.

| # | What | Where | Step |
|---|---|---|---|
| B1 | **Every ICE and TURN timer uses local time.** `DateTime.Now` is used 32 times in `RtpIceChannel`, 6 in `ChecklistEntry`, 4 in `IceServer`, 3 in `IceServerResolver` and 11 in `TurnClient`; only the channel bindings use `UtcNow`. When the clocks go back an hour, whatever is due waits an hour more. A relayed call loses its allocation: the Refresh due when a minute of its lifetime is left (1643) is put off by an hour, and the server drops the allocation when the lifetime runs out, within 10 minutes. A path that dies just after the change isn't noticed for an hour. When the clocks go forward, the connected pair's last answer and the peer's last check both look an hour old at the next 3 s tick, and ICE goes to failed unless one of them came in after the change; a peer that checks often usually saves the call. Servers on UTC are safe; softphones aren't. | `RefreshTurn` 1643, `SendCheckOnConnectedPair` 2608–2622, and every elapsed time in the files listed | 0 |
| B2 | `Send` reads `NominatedEntry` five times. A renomination between the reads can throw a `NullReferenceException` on the media thread (a host pair has no `IceServer`) or send to the old relay. `RefreshTurn` takes a copy, then goes on reading the property. | 4484–4492, 1637–1663 | 0 |
| B3 | A connect or TLS handshake to a server can run synchronously under the `_iceServerResolver` monitor (holding up the other servers and `Restart`) or under `_checklistLock` (holding up every check, and the receive threads that take the lock), when the connection is first made or made again after its read loop ended. | 4055–4067, 4121–4131, 1696, 2215 | 2 (moved), then fixed in `IceServerConnections` |
| B4 | `ProcessChecklist` runs can overlap: it's `async void`, started every 50 ms, and awaits an mDNS lookup for each relay pair of a remote candidate with a `.local` name. | 2183–2209 | 8 |
| B5 | The DNS client for remote candidates with host names is a static field, replaced by every channel's constructor. | 137, 698–705 | 7 |
| B6 | Once a server has answered anything, a request to it that isn't answered is sent every 50 ms for good: the 25-request timeout applies only to a server that has never answered (`CheckIceServer` tests `LastResponseReceivedAt == DateTime.MinValue`), and the 401 that asks for credentials is an answer. A TURN server that challenges and then goes quiet keeps gathering from completing until ICE connects or fails. Seen by running it (step 1). | `CheckIceServer` | in place, after step 1 |
| B7 | A server reached over TCP or TLS that couldn't be connected to can't be tried again by an ICE restart except on Windows. The channel has one socket per server for its life, and elsewhere .NET refuses to connect a socket again after a failed attempt. A connection that was made and lost can't be made again on any platform. Seen by running it on Linux (the B3 fix). Each attempt needs a socket, and a receiver, of its own. | `IceServerConnections` | fixed in place, after B3 |
| B8 | A restart that finds a server has lost the allocation (a 437) allocates again, but keeps the channels bound on the old one. If the new pair has the same peer, its data goes in ChannelData on a channel the new allocation doesn't have, which the server discards, until the channel is next refreshed. Reproduced in step 4: the pair in use before the restart, which goes on being used until another is nominated, loses its media the same way. | `IceServer.ForgetAllocation`, `GetUsableChannelBinding` | 4 |

Dead code, to go in the step that moves it: the Refresh branch in `ChecklistEntry.GotStunResponse`
(493–506; a Refresh carries its server's transaction ID, so `IceServer` gets the response
first), the commented-out code in `ProcessNominateLogicAsController` (3071–3087), and
`EndSendToTCP` (4325–4347, kept for subclasses: it stays, see 2.5).

## 2. The target design

### 2.1 Pieces

```
                 RtpIceChannel  (public API unchanged; still an RTPChannel)
          state, credentials, restart, timers, events, Send, receive demux
    ┌───────────────┬──────────────────┬───────────────┬──────────────────────┐
    ▼               ▼                  ▼               ▼                      │
IceGatherer   IceRemoteCandidates  IceChecklist ◄── IceConnectivityChecks     │
    │                                                  │  (relay pairs)       │
    │ TURN servers                                     ▼                      │
    └──────────────────────────────►  TurnClientAllocation (one per server) ◄─┘
                                               │                  ▲
                                               ▼                  │ also TurnClient (step 9)
                                      IceServerConnections (TCP, TLS)   or the RTP socket (UDP)
```

| Class (internal) | What it owns | Takes over | ~Lines |
|---|---|---|---|
| `RtpIceChannel` | The public API; ICE state, credentials, generations, restart orchestration; the timers; events; `Send` and the receive demux | what's left | 1,000 |
| `IceServerConnections` | Per TCP or TLS server URI: the socket, `IceTcpReceiver`, the TLS stream and read loop, the send queue, socket options; connecting | 1.1 row 1 | 650 |
| `TurnClientAllocation` | Per TURN server: Allocate, Refresh, confirming after a restart, permissions per peer address, channel bindings, Send indication and ChannelData out, Data indication and ChannelData in, its own transactions and retransmissions | 1.1 row 2, `IceServer`'s TURN half, `ChecklistEntry`'s permission handling, `TurnClient`'s requests | 800 |
| `IceGatherer` | Host candidates; each server's state machine (DNS, Binding to a STUN server, the allocation for a TURN server); gathering state; gathering again on restart | 1.1 rows 3–4 | 550 |
| `IceRemoteCandidates` | The remote candidates, which ICE generation each is from, end-of-candidates, the known end point snapshot, DNS and mDNS resolution | 1.1 row 5, the resolution half of `UpdateChecklist` | 400 |
| `IceChecklist` | The pairs and `_checklistLock`; adding, sorting, pruning; finding a pair for a response or a request; timeouts and failure; `IsAuthenticatedRemoteEndPoint`; the snapshot | 1.1 row 6 | 450 |
| `IceConnectivityChecks` | Sending checks, binding requests and responses, role conflicts, the connection state | 1.1 rows 7–9 | 1,000 |
| `IceNomination` | Choosing the pair: controlling, the relayed-pair wait, renomination. It sends nothing | 1.1 rows 7–9 | 200 |

`TurnAllocation` is taken: the server's public class (TurnServer.cs:112), in the same namespace.
Hence `TurnClientAllocation`. `IceServer` keeps what any server has: the URI, credentials, end
point and DNS state, error counts, nonce and realm, the server reflexive address. Its TURN members
that are public (`TurnTimeToExpiry`) forward to the allocation.

### 2.2 The seam between ICE and TURN

What ICE needs from a relay:

```csharp
internal interface IIceRelay
{
    /// The relay candidate of this ICE generation, or null before it's gathered.
    RTCIceCandidate Candidate { get; }

    /// Whether data to this peer can go through the relay yet: Ready, Pending, Refused (with the
    /// error), or Unknown. Unknown asks for it: a CreatePermission for the peer's address, unless
    /// one is held or being asked for.
    RelayPeerState Reach(IPEndPoint peer);

    /// Sends to the peer: ChannelData if a channel is bound, else a Send indication.
    SocketError SendTo(IPEndPoint peer, byte[] data, bool isMedia);

    /// For the pair in use: refresh the allocation, the peer's permission and its channel.
    void KeepAlive(IPEndPoint peer);

    /// Raised when a peer's permission is granted or refused.
    event Action<IPAddress, RelayPeerState> PeerStateChanged;
}
```

On the way in, the channel's one demux finds the allocation a packet came through (by the
socket and the source: `FindRelayingServer`, 1369–1392), lets it unwrap the packet, and passes
the peer, the data and the allocation on: a STUN message to `ProcessStunMessage(message, peer,
relayedBy)`, anything else to the base class's dispatch. No thread-static.

How today's behaviour maps onto it:

| Today | After |
|---|---|
| A relay pair's check is a CreatePermission until one is answered; the answer puts the pair back to Waiting | The check asks `Reach(peer)`. Pending: the pair waits, as today. `PeerStateChanged` Ready puts every pair to that address on that relay back to Waiting; Refused fails them, with the error the pair's `TurnPermissionError` shows now |
| Each permission retransmission is a new check with a new transaction ID, over TCP too; 25 without an answer, or the pair's timeout, fail the pair | The allocation retransmits a CreatePermission over UDP with the same transaction ID (RFC 8489 §5: "Resends of the same request reuse the same transaction ID"), and sends it once over TCP or TLS, where "there are no retransmissions at the STUN protocol level" (§6.2.2). The pair's timeout still applies; `TurnPermissionsRequestSent` shows the requests sent |
| A relayed binding request marks the peer reflexive pair's permission granted | Relayed data from an address is proof the server holds a permission for it: the allocation marks it Ready |
| `RefreshTurn` (allocation, permission, channel) for `NominatedEntry` | `KeepAlive(peer)` on the nominated pair's relay, from the same timer |
| `SendRelay` and the `Send` override | `SendTo` on the nominated pair's relay, read once |
| CreatePermission and ChannelBind responses matched by a random ID | Still matched by a random ID, to the allocation's outstanding request. This was to be by the server's prefix, as for Allocate and Refresh, but RFC 8489 §5 has a transaction ID "uniformly and randomly chosen", and the message type already says that the response is an allocation's |

`ChecklistEntry`'s public permission properties stay, set from the allocation's state for the
pair's address, so `IceCandidatePairStats` and the diagnostics read the same values.

### 2.3 Dispatch of a STUN message

Today (1.2 item 4): ChannelBind, then ICE server, then checklist. After:

1. A CreatePermission or ChannelBind response goes to the allocation whose request it answers.
2. A response whose transaction ID is that of a server's request goes to that server: a Binding response
   to the gatherer, an Allocate or Refresh response to the server's allocation.
3. A binding request (from a peer, directly or through a relay) or a response to a check goes to
   `IceConnectivityChecks`.

### 2.4 Clocks

Every elapsed time uses `DateTime.UtcNow` from step 0 (B1). Step 1 added an internal clock to the
channel, `RtpIceChannel.Clock`, a `Func<DateTime>` that tests can set; its ICE servers, its
resolver and its candidate pairs read it through the channel, so they follow a clock set after
they're made. The golden tests stop it, so nothing is sent again because time went by, and move
it on to the refreshes (allocation after 9 minutes, permission after 4, channel after 5) without
waiting. Each new class takes the channel's clock.

### 2.5 The public surface that stays

| Member | After |
|---|---|
| `RtpIceChannel`: everything public now, including `ProcessStunMessage`, `OnStunMessageSent`, `TurnTcpMediaPacketsDropped`, `TurnTcpMediaBytesDropped`, `RtpTcpSocketByUri`, and the static settings (`TURN_TCP_*`, `REFRESH_PERMISSION_PERIOD`, `ALLOCATION_TIME_TO_EXPIRY_VALUE`, the timeouts) | Unchanged; forward where the work moved |
| `RtpIceChannel` protected: `m_rtpTcpReceiverByUri`, `StartTcpRtpReceiver`, both `CloseTcp`, `SendOverTCP` (virtual), `EndSendToTCP` (virtual), the `OnRTPPacketReceived` override | Kept. The field holds the dictionary `IceServerConnections` uses. The virtual `SendOverTCP(IceServer, byte[])` was called for the Binding, Allocate, Refresh and CreatePermission requests, not for ChannelBind or relayed data; since step 3 the one sender calls it for every request to a server over TCP or TLS, ChannelBind included, and relayed data still doesn't go through it |
| `IceServer`, `IceServerResolver` (public classes) | Members unchanged; `TurnTimeToExpiry` forwards |
| `ChecklistEntry` (public class): `TurnPermissionsRequestSent`, `TurnPermissionsResponseAt`, `TurnPermissionError` | Kept, set from the allocation |
| `IceCandidatePairStats`, `RTCIceCandidate.IceServer` | Unchanged |
| `TurnClient`, `RTPChannel.SendRelay`, `RTPChannel.OnStunMessageReceived` | Members unchanged; the first two send through the allocation since step 9. `RtpIceChannel` still raises `OnStunMessageReceived` for every STUN message, relayed or not |

`RtpIceChannel` isn't sealed, so an application may subclass it. Nothing in this repository
does. An override of `SendOverTCP` or `OnRTPPacketReceived` sees the same calls, from different
places.

## 3. Steps

Each step is one PR, and only the ones marked change behaviour. The last column is an estimate
of `RtpIceChannel`'s lines after the step.

| Step | What | Size | Behaviour change | After |
|---|---|---|---|---|
| 0 | Fix I1, I2, B1, B2 in place | S | yes: transaction IDs; times in the public diagnostics are UTC | 4,500 |
| 1 | Golden STUN/TURN transcripts; the clock | M | no | 4,500 |
| – | Fix I5 and B6 in place | S | yes: the Refresh's transaction ID; giving up on a server that goes quiet | 4,500 |
| 2 | `IceServerConnections` | M | no | 3,900 |
| 3 | One sender for requests to STUN/TURN servers | S | no | 3,750 |
| 4 | `TurnClientAllocation` and the relay seam | L | yes: permissions per address, their retransmissions (2.2) | 3,150 |
| 5 | One receive path for relayed packets | S | yes: Data indications only from a TURN server | 3,100 |
| 6 | `IceGatherer` | M | no | 2,650 |
| 7 | `IceRemoteCandidates` | S | B5 | 2,300 |
| 8 | `IceChecklist` and `IceConnectivityChecks` | L | B4: one checklist run at a time | 1,000 |
| 9 | `TurnClient` and `RTPChannel.SendRelay` on `TurnClientAllocation` | M | open question 4 | — |

**Step 0 – fixes in place.** I1: the permission refresh gets a transaction ID of its own. I2:
each check on the connected pair gets a new one. B1: `DateTime.Now` becomes `DateTime.UtcNow`
in the ICE files and `TurnClient`. The public `DateTime` values that come from these
(`ChecklistEntry`'s times, `IceServer.TurnTimeToExpiry`, `IceCandidatePairStats`) become UTC: say
so in the release notes. B2: `Send` and `RefreshTurn` read `NominatedEntry` once. An answer
on the nominated pair no longer leaves a transaction ID ready for the next check, which was what
the permission refresh took. Tests (`RtpIceChannelTransactionIdUnitTest`): a renomination racing
`Send`; unanswered consent checks each with an ID of their own; a late answer to an earlier one
still counting; the permission refresh's ID on no check. The existing tests that compare times
with `DateTime.Now` (IceServerUnitTest.cs:298, 457; ChecklistEntryUnitTest.cs:433) change to UTC.
B1 is checked by review, with no `DateTime.Now` left in these files: a test can't change the
machine's time zone, and once the code reads UTC a change of local time can't reach it.

**Step 1 – pin today's traffic.** About 230 ICE tests exist (section 4), but none records the
whole conversation with a TURN server, and the TURN steps change who sends what and when. So a
golden transcript per scenario (`test/unit/net/ICE/Golden`): every STUN message the channel sends
and receives, with its type, who it went to or came from (a named server, a peer directly, a peer
through a relay, and how it was carried there: Send or Data indication, ChannelData), the
attributes that matter (ERROR-CODE, LIFETIME, REQUESTED-TRANSPORT, REQUESTED-ADDRESS-FAMILY,
CHANNEL-NUMBER, the XOR addresses by name, the role attribute, USE-CANDIDATE, long-term
credentials), and transaction IDs renamed t1, t2… in order of first appearance, so that a reused
ID shows. Written from the code with `SIPSORCERY_UPDATE_ICE_GOLDEN=1`, like the SDP corpus's.

They're recorded on the wire, not by the channel, so that moving its code doesn't move the
recording: each server is the library's `TurnServer` behind a recording proxy (UDP, TCP, or TLS,
where the proxy is the TLS end, so TURNS is covered), which unwraps what's relayed, and the
peer's sockets are `FakeIcePeer`s, which report what they send and get. The same code gives the
same text each run:

- the channel's clock stands still unless the test moves it (2.4), so no check is sent again
  because time went by;
- each counterpart's messages are listed on their own, a transaction at a time (a request, then
  its answer), as different counterparts interleave differently from run to run;
- a request sent again with the same ID shows once, as how often depends on the 50 ms timer
  (I6), and the proxy passes one answer per transaction;
- a phase can show chosen counterparts only, while the connected pair's consent checks go on at
  times the test doesn't choose.

The scenarios (17): host candidates only; a server reflexive candidate; a relay over UDP, over
TCP and over TLS; both UDP and TCP, the UDP one preferred while its permission is held back; the
TCP one used when the UDP server doesn't answer; refused credentials; a peer reflexive check
through the relay; the permission refreshed, the channel refreshed and the allocation refreshed,
by moving the clock on; a CreatePermission lost; an ICE restart that keeps the allocation; a 437
on the restart's Refresh; a relayed check before the restart's relay candidate; `Close`. The
relay ones use the relay policy, so the host pair doesn't win on loopback. Ten runs in a row
gave the same transcripts.

What they found: the Refresh's transaction ID (I5), the retransmission every 50 ms (I6), and,
looking at that, B6.

**Fixes in place: I5 and B6**, a PR of their own like step 0, so that the transcripts show what
changes. I5: `IceServer.GotStunResponse` gives the server a new transaction ID after a success, as
it already did after the errors that change the request (a 401 or 438, another server), so the
Refresh is a transaction of its own. A request sent again unchanged after any other error keeps
its ID, as RFC 8489 §5 allows. `AllocationRefreshed` changes: its Refresh was t2, the Allocate's,
and is now t7. B6: `CheckIceServer` gives up after `MAX_REQUESTS` requests since the server's last
answer, whether or not it has answered before; the counter was already reset by each answer. A
new transcript, `TurnServerQuietAfterTheChallenge` (a TURN server that asks for credentials and
then drops the Allocate that has them), never completed gathering before the fix and completes it
now, with the server timed out. I6 was fixed after step 5.

**Step 2 – `IceServerConnections`.** Moves the sockets per URI from the constructor, the socket
options (`ConfigureTurnTcpSocket`, `TrySetNotSentLowWaterMark`), starting and closing the
receivers, the TCP and TLS halves of `SendOverTCP`, the send queues and `TlsStreamTarget`, and
`StartTlsReadLoop`. Received packets come back through a callback into the channel's
`OnRTPPacketReceived`, as now. The protected members forward (2.5). After PR #2098. `RtpIceChannel`
went from 4,662 lines (it had grown since this plan) to 4,070, and the new class has 724. No
transcript changed. The class has its own log category, so what it logs is no longer under
`RtpIceChannel`'s. `StartTlsReadLoop`, `ConfigureTurnTcpSocket` and the certificate check moved
with it, and the tests call them there; `IceServerConnectionsUnitTest` tests it alone.

**B3, fixed in `IceServerConnections`**, a PR of its own. The first send to a server queues its
message and returns; the connection's own thread, the send queue's writer, connects, does the TLS
handshake, then writes what's queued. As only that thread writes to a TLS stream, the semaphore per
stream is gone. Behaviour:

- While a server is being connected to, `CheckIceServer` sends it nothing more. Its requests would
  otherwise use up the 25 it has, at one every 50 ms (I6), so a connect of over 1.25 s would fail.
- A server that hasn't accepted the connection and completed the handshake in 10 s
  (`CONNECT_TIMEOUT_SECONDS`) is given up on. Before, a connect had the operating system's limit
  and a handshake had none.
- An attempt that fails is reported by the next check of the server, not by the send. An ICE restart
  tries again.
  That could only succeed on Windows, as before (B7, fixed next).
- A connection that was made and is lost is reported as `NotConnected` from then on. The code tried to
  connect the socket again, or do a second handshake on it, which can't work: Windows and Linux both
  refuse to connect a socket that has been connected, after a reset too.

No transcript changed.

**B7, fixed in `IceServerConnections`**, a PR of its own. Each attempt to connect after a server's
first has a new socket and, for TCP, a new receiver. Behaviour:

- An ICE restart keeps a server's connection only if it keeps the server: a TURN server that hasn't
  failed, and whose connection hasn't been lost. Any other is started afresh, on a new connection. A
  lost connection's allocation isn't kept either, as it belongs to that connection's 5-tuple.
- What's still sent through a server the restart replaced, as on the pair in use before it, is
  refused with `NotConnected`. It can't go to the new connection, which has another allocation.
- An attempt still going, such as a hung handshake, is ended when the restart replaces its server.
- `RtpTcpSocketByUri` and `m_rtpTcpReceiverByUri` hold the latest socket and receiver for a server.
- A lost connection still isn't made again without a restart.
- A connection that has died with nothing to show it, as when a network goes without a reset, is
  only given up on when the restart's Refresh isn't answered. The restart after that replaces it.

No transcript changed.

**Step 3 – one sender.** `SendToServer(IceServer, STUNMessage)`: long-term credentials if
there's a nonce, the RTP socket or the connection, the log, `OnStunMessageSent`. The five
builders keep only what makes their message different. `GetAuthenticatedStunRequest` moves to
`IceServer`, and `TurnClient` uses it.

Done, as `RtpIceChannel.SendToServer` and `IceServer.GetAuthenticatedStunRequest`. `TurnClient` has a
small `SendToServer` of its own, as it sends from another channel and raises its own event, until
step 9 rebuilds it. `RtpIceChannel` is 3,988 lines. Two things differ from before:

- An override of `SendOverTCP` is given ChannelBind requests too (2.5).
- A request that can't be sent is logged with one wording, which names the request's type, and
  without the count of unanswered requests.

No transcript changed.

**Step 4 – `TurnClientAllocation`.** The issue's ask. Moves `IceServer`'s Allocate and Refresh
handling and allocation state, `ChecklistEntry`'s CreatePermission handling, the channel
bindings (`TurnChannelBinding`, `MaintainChannelBinding`, `GotChannelBindResponse`),
`RefreshTurn`'s work, `SendRelay` and `GotChannelData` into the allocation, behind `IIceRelay`
(2.2). The checks ask the relay instead of counting permissions, and `ProcessStunMessage`
dispatches by prefix (2.3). The dead Refresh branch in `ChecklistEntry` goes. Behaviour: one
CreatePermission per peer address per allocation, retransmitted with the same ID over UDP and
not at all over TCP or TLS; step 1's transcripts show exactly what changes, and the PR reviews
each changed line of them.

Done, as `TurnClientAllocation` (1,053 lines) and `IIceRelay`. `RtpIceChannel` is 3,646 lines, not
the 3,150 estimated; `IceServer` is 600 and `ChecklistEntry`'s file 551. What came out differently:

- The allocation reaches the channel through an interface, `ITurnAllocationHost`, instead of
  raising an event. `IIceRelay` has no `Candidate`; it has `GotDataFrom`, for relayed data as proof
  of a permission. `Reach` never returns Unknown, as it asks.
- `ProcessStunMessage` routes CreatePermission and ChannelBind responses by type and transaction,
  not by prefix (2.2).
- `GotChannelData` stays in the channel, which checks where the data came from. The allocation gives
  the peer. Step 5 takes the rest.
- I6 for Allocate and Refresh isn't fixed here, but after step 5.

What changed for a relayed pair:

- A peer address is asked for once per allocation, and every pair to it moves on together.
- A CreatePermission is sent again after 500 ms, then twice as long each time, 7 times in all, with
  the same transaction ID. Over TCP and TLS it's sent once. An unanswered one is logged as a warning
  after 39.5 s, and a new one is sent if the peer is still wanted.
- A 401 or 438 is answered at once with a new request, and the third in a row refuses the peer.
- A permission that has run out (5 minutes, RFC 8656 §9) has to be granted again before a check.
- A restart that keeps the allocation keeps its permissions, and asks again for refused peers.
- A 437 forgets the permissions and channels with the allocation, which fixes B8.

Two transcripts changed. `PermissionRequestLost`: the second CreatePermission has the first's
transaction ID. `RestartKeepsTheAllocation`: no CreatePermission for peer2, which is at the address
already permitted. The rest of both diffs is later transactions renumbered.

**Step 5 – one receive path.** `OnRTPPacketReceived` unwraps Data indications too, through the
allocation, and calls `ProcessStunMessage` with it. `t_relayingServer`, `FindRelayingServer`'s
place in the channel and the constructor's subscription to `OnStunMessageReceived` go (2.5 keeps
the event raised). `RTPChannel`'s own Data indication unwrap stays for `TurnClient` until
step 9.

Done. `RtpIceChannel` is 3,632 lines. ChannelData and Data indications both find their server,
are unwrapped, and go to the base class's dispatch with it; the dispatch calls an internal virtual,
`GotStunMessage`, which `RtpIceChannel` overrides to process the message for ICE before the event is
raised. `t_relayingServer` and the constructor's subscription are gone. The parsing is one method,
`RTPChannel.TryUnwrapDataIndication`, for both classes. `FindRelayingServer` stays in the channel, which
has the sockets, and ChannelData uses the same check of where it came from. Two things changed:

- A Data indication that isn't from a TURN server of the channel's is dropped, as ChannelData already
  was. It names the peer its data is from, so anybody who could reach the RTP socket could pass data
  off as a relayed peer's (the data still had to get past DTLS and SRTP, or ICE's credentials).
- One without an XOR-PEER-ADDRESS is dropped (RFC 8656 §11.4), in `RTPChannel` too. It was passed on
  with no remote end point.

No transcript changed.

**I6, fixed in place**, a PR of its own. `IceServer` says when its request (Binding, Allocate or
Refresh) is due to be sent again and when it has gone unanswered for too long:

- Over UDP it's sent again after 500 ms, then twice as long each time, with the same ID. Over TCP and
  TLS it's sent once. An answer that isn't a success, such as a 401, is still acted on at once.
- Gathering gives up on a server 5 s after the request was first sent (`GATHERING_TIMEOUT_MILLISECONDS`),
  by when it has been sent 4 times over UDP. It was 1.25 s, so an application that waits for gathering to
  complete waits up to 3.75 s longer for a server that's down. Over TCP and TLS the 5 s start once the
  connection is made.
- The Refresh of the allocation in use is given the full 39.5 s, and then another is started, with a new
  ID. It was sent every 2 s.
- An ICE restart that goes on with an unanswered Allocate gives it its 5 s over again.
- A server that closes its TCP or TLS connection while gathering is given up on at the next check. The
  next send used to find that out.
- The IDs are random throughout (RFC 8489 §5): `ICE_SERVER_TXID_PREFIX` is gone. A response is matched to
  the server's current request, or to the one before, whose second answer is ignored.

No transcript changed. Left as it was, from reading the code: the servers' checks stop when a pair
connects, so a server that hasn't answered by then, nor does later, leaves the gathering state at
gathering. With 5 s in place of 1.25 s that's likelier. Fixed in step 6.

**Step 6 – `IceGatherer`.** Host candidates, the server state machine (`CheckIceServers`,
`CheckIceServer`, `AddCandidatesForIceServer`, `CompleteGatheringIfDone`), `RestartIceServers`,
and the Binding to a STUN server. It raises candidates and gathering state; the channel raises
its events from them. The ICE servers timer stays the channel's.

Done. `RtpIceChannel` is 3,179 lines and `IceGatherer` 625. It has the resolver too, the local candidates,
the relay candidates the checklist pairs, and matching a response to a server. Requests go out through
`ITurnAllocationHost`, as an allocation's do. The channel gives it a callback that pairs a new relay
candidate with the remote ones, which step 7 or 8 can take. The locks are as they were, but private:
the checks' was the resolver object.

One thing changed, found while fixing I6. The servers' checks stopped when a pair connected, so a server
that hadn't answered by then, and never did, left the gathering state at gathering for good (reproduced).
They now go on until gathering is complete, as the W3C's `complete` and RFC 8838's end-of-candidates need:
each server answers or is given up on. So a TURN server slower than the connection now makes its
allocation, where before it could be abandoned between the 401 and the second Allocate; that makes open
question 2, giving back allocations not in use, matter more. Refreshing the allocation in use still starts
when the pair connects, and doesn't wait for the other servers.

No transcript changed.

**Step 7 – `IceRemoteCandidates`.** `AddRemoteCandidate`'s checks and queue, the previous
generations and username fragments, end-of-candidates, `IsKnownRemoteEndPoint` and its
snapshot, the name resolution from `UpdateChecklist`, `ResolveMdnsName`. B5: the DNS client
becomes the instance's (or one shared, made once).

Done. `RtpIceChannel` is 2,858 lines and `IceRemoteCandidates` 489. It has the remote credentials too, as
the generations follow from them. Pairing stays in the channel for step 8: it takes the candidates waiting,
and has their names resolved. The candidates have a lock of their own, where the previous generations used
the checklist's. It's taken inside the checklist's where a pair is added and where a restart clears the
checklist, so the two still can't overlap.

B5 was reproduced: a channel's host names were looked up with the name servers of whichever channel was
made last. Each channel now has its own client, for the `DefaultNameServers` when it was made. It's made on
the first lookup, as most channels never have a host name that isn't mDNS. If a name already resolved
can't be looked up again, for a second pair, the address found before is used, where that pair was lost.

No transcript changed.

**Step 8 – `IceChecklist` and `IceConnectivityChecks`.** The checklist with its lock; then the
checks, binding requests, responses, nomination, renomination and role conflicts. The tests
that read `_checklist`, `_checklistState`, `_localChecklistCandidate` and
`_relayChecklistCandidates` read them through the checklist (section 4). B4: a guard so one
checklist run is in progress at a time. If `IceConnectivityChecks` comes out over 1,000 lines,
nomination (about 250) goes into a class of its own.

Done. `RtpIceChannel` is 1,434 lines, `IceChecklist` 686, `IceConnectivityChecks` 979 and `IceNomination` 210.
The channel is over the estimate by what it keeps: the TURN framing for `Send`, the server lookups, the
restart, and the public members that forward. The checks reach the channel through `IIceChecksHost`, as an
allocation does through `ITurnAllocationHost`.

B4 was reproduced: while five candidates' mDNS lookups were waiting, five runs of the checklist were held,
and each sent a check as the lookups were answered. A guard alone would have made one run wait for the
lookup and hold up every other pair's checks. So a run doesn't wait for anything now: a candidate with a
host name is paired when its lookup is done, and a later run checks the pair. There's one lookup for each
candidate, for all its pairs, where there was one for each pair. Runs don't overlap: one that comes while
another is in progress isn't made, and a restart waits for the one in progress.

The locks changed, as section 1.4 asks. The checklist's lock is private to `IceChecklist`, and no check is
sent, and no event raised, while it's held. A run holds a lock of its own, which only a restart waits for,
and sends under it. The failed event is raised once that's released. Choosing a pair to nominate has a lock
too, so that two checks succeeding at once on two threads don't each nominate one.

No transcript changed. The interop checks by hand (section 4) were done after it was merged, and passed.

**Step 9 – `TurnClient` on the allocation.** The SIP-call TURN client becomes a thin wrapper:
`GetRelayEndPoint`, `CreatePermission` and its timers go through a `TurnClientAllocation` over
the RTP channel. `MediaStream`'s relayed sends use it. `TurnClient`'s public API stays.

Done. `TurnClient` is 440 lines and builds no requests: it runs the timer, and sends for the allocation through
`ITurnAllocationHost`, as `RtpIceChannel` does. An `RTPChannel` knows its `TurnClient`, so that
`RTPChannel.SendRelay`, which `MediaStream` and applications call, goes through the allocation, and ChannelData
received is unwrapped. `SendRelay` still builds a Send indication of its own for an application that makes its
allocation without a `TurnClient`. What changed for a SIP call through a relay:

- Once data has been sent to the peer a channel is bound, and the media goes in ChannelData (open question 4).
  Until then, or if the server refuses it, it goes in Send indications as before. Binding a channel needs a
  permission for the address the media goes to, so one is asked for, as well as for the address the
  application gave.
- A Refresh answered with a 438 is made again with the new nonce. `TurnClient` didn't handle a Refresh error at
  all, so a server whose nonces expire dropped the allocation when its lifetime ran out, 10 minutes into a call.
  After three refusals in a row it stops asking: the remote party has the relay address, so another is no use.
- An Allocate is sent again at RFC 8489's times, not each second, and a CreatePermission, which was sent once, is
  sent again until it's answered.
- The allocation is refreshed in the last minute of its lifetime, not the last 10 seconds, and every peer that
  `CreatePermission` was called for has its permission refreshed, not only the last.
- A client given another RTP channel makes another allocation, as one belongs to the socket it was made from.
- A plain `RTPChannel` takes a Data indication only from its TURN server, as step 5 did for ICE. Anyone could send
  one naming the remote party as its peer.

`TurnClient` has only ever used UDP. It now logs a warning for a `turns:` or `transport=tcp` URI, and still uses
UDP for it. RTCP on a relayed SIP call went straight to the remote party, not through the relay
(`MediaStream.SendRtcpReport`): found here by reading, and fixed after this step. It now goes through RTP's
allocation. The SDP gives only the relay's RTP port, so a relayed stream now asks for rtcp-mux (RFC 5761 section
5.1.1). The remote party's RTCP is still lost if it doesn't agree, and sends it to the port after the relay's.

## 4. Testing

What there is today, in `test/unit/net/ICE` unless marked:

| Area | Files (tests) |
|---|---|
| `RtpIceChannel` | Characterization (10, written in June for this refactor), Restart (13), Renomination (6), RestartRelay (6), GatherAllServers (5), AuthenticatedSource (4), RoleConflict (4), EndOfCandidates (3), IPv6Route (3), TcpCandidate (3), TlsReadLoop (3); integration `RtpIceChannelIntegrationTest` (14, with `MockTurnServer`) |
| TURN end to end | integration `TurnChannelDataTest` (UDP and TCP, through the library's `TurnServer`), `TurnCredentialRejectionTest` (2) |
| The pieces | `ChecklistEntryUnitTest` (19), `IceServerUnitTest` (33), `IceServerResolverUnitTest` (8), `IceTcpReceiverUnitTest` (11), `TurnTcpSendQueueUnitTest` (8), `RTCIceCandidateUnitTest` (47), `MdnsResolverUnitTest` (5), `IPAddressHelperUnitTest` (6) |
| Through the peer connection | `test/unit/net/WebRTC`: IceSourceFilter (10), IceRestart (4); `test/browser/IceTests.cs` (4, in the browsers, one through `TurnServer`) |

Not covered before step 1: TURNS end to end (`TurnServer` has no TLS); `RefreshTurn` and the
channel refresh running on their timers, which take minutes (the responses to them are unit
tested); and `TurnClient` beyond refused credentials. Step 1's transcripts cover the first two;
`TurnClientUnitTest`, in step 9, covers `TurnClient`.

The tests reach into the channel: `_checklist` 17 times, `_remoteCandidates` 12,
`_localChecklistCandidate` 5, `_relayChecklistCandidates` 4, `_checklistState` 3, the timers,
`_iceServerResolver`, `UpdateChecklist`, `ProcessStunMessage`, `StopIceServerChecks`,
`StartTlsReadLoop`, `ConfigureTurnTcpSocket`. Each step moves the ones for what it moves, to
internal members of the new class, and changes the tests with them, not the other way round.

- **Golden transcripts** (step 1), one per scenario, in `test/unit/net/ICE/Golden`. Every later
  step runs them; a changed transcript is a reviewed change, and only the I5 and B6 fixes and
  step 4 should change any.
- **Each new class alone**: `TurnClientAllocation` against `TurnServer` and a fake transport;
  `IceChecklist` with no sockets.
- **Interop by hand** at steps 4 and 8: the browser examples and the softphone against Chrome
  and Firefox, through Cloudflare's TURN over UDP, TCP and TLS, and an ICE restart on a network
  change (Wi-Fi to mobile data).

## 5. Risks

- **Regressions in behaviour fixed this year.** The [appendix](#appendix-behaviours-to-keep) lists
  them; step 1's transcripts and the existing tests need a case for each before step 2.
- **Locks.** Eight today (1.4), some held across sends. Each class gets its own, and nothing
  calls out of a class while holding it; that changes the order things happen in, which is where
  a mistake would show up as a rare race rather than a failed test. Review each step's lock
  changes on their own.
- **Hot paths.** `Send` and `OnRTPPacketReceived` run for every packet. The seam mustn't
  allocate per packet or take a lock; the known end point snapshot stays lock free.
- **Timing-sensitive tests.** Renomination, role conflict and restart tests measure time; the
  renomination one is already flaky on the macOS runners. Moving code can shift their timing; the
  clock in step 1 is the way out.
- **Concurrent work.** 17 commits to these files since November, and PR #2098 is open. Land
  steps 2 to 5 quickly one after another, and rebase ICE fixes onto them rather than
  the other way round.
- **Subclasses outside this repository** (2.5).

## 6. Open questions

1. **The name.** `TurnClientAllocation`, as `TurnAllocation` is the server's. Or rename the
   server's (public, so an API break)? Suggest `TurnClientAllocation`.
2. **Give allocations back.** The allocations of TURN servers not in use are left to expire, and
   `Close` leaves the one in use too, for up to 10 minutes on the server. RFC 8656 §3.2: a client
   done with an allocation "should delete the allocation using a Refresh request with a requested
   lifetime of zero". Suggest yes, as a PR of its own after step 4: a Refresh with LIFETIME 0 for each allocation not
   used once ICE completes, and for all of them on `Close`, after the DTLS close and RTCP BYE that
   `Close` leaves queued (RtpIceChannel.cs:1040–1042).
3. **The consent check timing (I3).** Settled, after step 9. Each check goes 4 to 6 s after the last, at
   random. The state is looked at every second, not only when a check is sent. The timeouts stay at 8 s and
   16 s, but the pair must also have left 2 checks in a row unanswered to be disconnected, and 4 to fail:
   with checks up to 6 s apart, one lost packet could otherwise disconnect a pair whose peer sends no
   checks of its own (ICE lite). So a path that dies is disconnected 9 to 14 s after its last answer and
   failed 17 to 26 s after, where it was about 9 s and 18 s. RFC 7675's consent lasts 30 s, and
   libwebrtc gives up on writing after 15 s. The renomination freshness stays at 3 s, as a constant of its
   own: a pair the peer is nominating is checked on each nomination, not by the checks for consent.
   Left as it was: a check from the peer still counts as a sign of life, where RFC 7675 counts only answers
   to our own. It was: moving to RFC 7675's 4 to 6 s, randomised, moves the
   renomination freshness (`RENOMINATION_FRESH_MS` is the period) and how soon the 8 s
   disconnected and 16 s failed timeouts see a dead path. Suggest a change of its own after
   step 8, with the timeouts checked against browsers'.
4. **Channel bindings for SIP calls.** Settled: yes, in step 9. After step 9 the SIP TURN path could bind channels too,
   as ICE does: 4 bytes of overhead a packet instead of 36. Suggest yes, as the step's behaviour
   change.
5. **`EndSendToTCP`.** Unused since PR #2025 and kept for subclasses. Mark it obsolete now, to
   remove at the next major version? Suggest yes.
6. **Retransmitting requests to servers (I6).** Settled, before step 6: RFC 8489's timing, with 5 s for
   gathering to wait for an answer.

## Appendix: behaviours to keep

Fixed in this code since June 2026. Each needs a test (most have one) or a golden transcript
before the step that moves its code. None conflicts with a standard.

| PR | Behaviour |
|---|---|
| #2065 | A check from before a restart doesn't set the restart's state back to connected |
| #2045 | TURN over TCP to an IPv4 server goes through NAT64 on an IPv6-only network |
| #2039 | A timer callback stops only its own timer, never a restart's |
| #2028 | Every STUN and TURN server is gathered from at once; the controlling agent waits up to `RELAYED_NOMINATION_WAIT_MS` for a UDP relay pair over a TCP one; a relayed check is answered through the relay it came by |
| #2025 | RTP through a TURN server over TCP is dropped after `TURN_TCP_MAX_MEDIA_DELAY` rather than queued; relayed media goes in ChannelData once a channel is bound |
| #2024 | A restart gathers its relay and server reflexive candidates again, keeping the allocation (Refresh to confirm, Allocate again after a 437) |
| #2023 | Role conflicts repaired by tiebreaker; candidates from before a restart aren't paired; the checklist waits for end-of-candidates before failing |
| #1987, #1983 | Remote candidates after end-of-candidates are ignored; new remote credentials restart ICE |
| #1951 | Media is accepted from any end point ICE has authenticated |
| #1947 | Binding requests without USERNAME and MESSAGE-INTEGRITY get a 400, a wrong USERNAME or integrity a 401 |
| #2030 | The checklist snapshot shows each relay pair's permission state |
| #2021 | A public relay refusing a permission for a peer at a private address fails the pair at debug level, not as a warning |
| #1927 | TURNS and STUNS sockets close with the channel |
| #1921 | The checklist snapshot for diagnostics |
| #1900 | A known remote candidate's pair is made when its binding request arrives before `UpdateChecklist` pairs it |
| #1862, #1860 | Remote TCP candidates keep their protocol; active TCP candidates are refused; IPv6 candidates with no route aren't paired |
| #1843 | A controlled agent moves only to a remote-nominated pair its own check has verified |
| #1776, #1771 | A half-closed TCP connection to a server is noticed before sending into it; the receive path tears down cleanly |
| GHSA-6848-qmp4-652w | A relayed packet over TLS that can't be processed is dropped and the read loop goes on |
| #1733 | The source address filter: known remote candidates only (issues 1559 and 1731), compared after IPv4-mapped IPv6 normalisation (issue 1603) |
