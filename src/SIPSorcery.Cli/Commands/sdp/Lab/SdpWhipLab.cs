//-----------------------------------------------------------------------------
// Filename: SdpWhipLab.cs
//
// Description: sdp lab's WHIP mode: a WHIP client (RFC 9725), OBS, ffmpeg,
// GStreamer or anything else that has one, posts its offer to the lab, and our
// RTCPeerConnection's answer is the response. WHIP has the one exchange, from
// the client, so what can be changed is our session before the offer comes.
// The client ends it with a DELETE; the next offer gets a new session
// (SdpLabHost).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created, for SDP inspector step 5.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpWhipLab : SdpLab
{
    /// <summary>The WHIP endpoint's path on the lab's server. A session's is the ID after it.</summary>
    public const string PATH = "/whip";

    private readonly RTCPeerConnection _pc;
    private readonly SdpLabSide _side;
    private string _whip = "waiting";
    private string? _client;

    public SdpWhipLab(SdpProfile profile, SdpLabLog log, bool redact, ILogger logger)
        : base("whip", profile, profile.CreateSession(bindToLoopback: false), log, redact, new JsonObject { ["name"] = "a WHIP client" }, logger)
    {
        _pc = (RTCPeerConnection)Ours;
        _side = new SdpLabSide(SdpLabSide.OURS, Ours, profile, x => Note(x));
        _pc.onconnectionstatechange += _ => Log.Changed();
    }

    /// <summary>The session's path, for the response's Location and the client's DELETE.</summary>
    public string Resource { get; } = $"{PATH}/{Guid.NewGuid():N}";

    /// <summary>
    /// Whether this session is done: the client deleted it, its offer was refused, or the client's been lost.
    /// </summary>
    public override bool IsOver => _whip == "ended" || _whip == "refused" || IsLost;

    /// <summary>
    /// Whether an answered client has gone without its DELETE. A connection that's only disconnected can come back,
    /// but a client that posts another offer needn't wait for that one to fail.
    /// </summary>
    private bool IsLost => _whip == "answered" &&
        _pc.connectionState is RTCPeerConnectionState.disconnected or RTCPeerConnectionState.failed or RTCPeerConnectionState.closed;

    /// <summary>
    /// Takes a client's offer: our answer, or null if it's refused, which the trace says why. Throws if the
    /// session's already another client's.
    /// </summary>
    public async Task<string?> OfferAsync(string sdp, string? userAgent)
    {
        string? answer = null;
        bool isTaken = false;

        await RunAsync("their offer", async () =>
        {
            if (_whip != "waiting")
            {
                isTaken = true;
                return;
            }

            _whip = "refused";
            _client = string.IsNullOrWhiteSpace(userAgent) ? null : userAgent.Length > 200 ? userAgent[..200] : userAgent;
            Note($"A WHIP client posted an offer{(_client != null ? $": {_client}" : "")}.");

            StateBefore = _pc.signalingState;
            var result = _pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });

            if (result != SetDescriptionResultEnum.OK)
            {
                Note($"Our side refused their offer: {result}.");
                return;
            }

            // One response, so it has all our candidates.
            var init = _pc.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = true });
            StateBefore = _pc.signalingState;
            result = await _pc.setLocalDescription(init).ConfigureAwait(false);

            if (result != SetDescriptionResultEnum.OK)
            {
                throw new SdpLabException($"Our answer couldn't be set: {result}.");
            }

            answer = init.sdp;
            _whip = "answered";
        }, clearsError: true).ConfigureAwait(false);

        return isTaken ? throw new SdpLabException("The lab has a session with another client: one at a time.") : answer;
    }

    /// <summary>The client's DELETE: closes our session.</summary>
    public async Task EndAsync()
    {
        await RunAsync("their DELETE", () =>
        {
            if (_whip == "answered")
            {
                _whip = "ended";
                Note("The client deleted the session. The next offer has a new one, with a trace of its own.");
                _pc.close();
            }

            return Task.CompletedTask;
        }, clearsError: true).ConfigureAwait(false);
    }

    protected override (string Heading, string? Source) Describe(SdpDescriptionRecord record)
        => record.IsLocal ? ($"our {record.Type}", "201 Created") : ($"their {record.Type}", "WHIP POST");

    protected override async Task ActCoreAsync(string action, JsonObject request)
    {
        if (_whip != "waiting")
        {
            throw new SdpLabException("WHIP has the one exchange, and it's been.");
        }

        if (!SdpLabSide.IsAction(action))
        {
            throw new SdpLabException($"\"{action}\" isn't something the WHIP mode does.");
        }

        await _side.ActAsync(action, request).ConfigureAwait(false);
    }

    protected override void AddState(JsonObject state)
    {
        state["whip"] = new JsonObject { ["path"] = PATH.TrimStart('/'), ["state"] = IsLost ? "lost" : _whip, ["client"] = _client };
        state["sides"] = new JsonObject
        {
            [SdpLabSide.OURS] = new JsonObject { ["profile"] = Profile.Name, ["signalingState"] = _pc.signalingState.ToString() },
        };
    }

    protected override IEnumerable<SdpLabAction> Actions()
        => _whip == "waiting" ? _side.Actions(isOneExchange: true) : Enumerable.Empty<SdpLabAction>();
}
