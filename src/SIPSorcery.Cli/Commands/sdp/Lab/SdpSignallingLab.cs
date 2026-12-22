//-----------------------------------------------------------------------------
// Filename: SdpSignallingLab.cs
//
// Description: What sdp lab's loopback and browser modes share: the lab
// itself carries the SDP between the sides, so it can hold an offer or answer
// before it's sent, for editing by hand or for glare, and roll a WebRTC offer
// back. A mode says how a side's description gets to the other
// (DeliverAsync), and hands on what comes back (TakeAsync).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created from SdpLoopbackLab, for SDP inspector step 5.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Cli.Commands.Sdp;

internal abstract class SdpSignallingLab : SdpLab
{
    private bool _holdBeforeSending;
    private string? _nextHeading;

    protected SdpSignallingLab(string mode, SdpProfile profile, RTPSession ours, SdpLabLog log, bool redact, JsonObject theirs, ILogger logger)
        : base(mode, profile, ours, log, redact, theirs, logger)
    {
        OurSide = new SdpLabSide(SdpLabSide.OURS, ours, profile, x => Note(x));
    }

    protected SdpLabSide OurSide { get; }

    /// <summary>The sides whose sessions are in this process.</summary>
    protected abstract IEnumerable<SdpLabSide> Sides { get; }

    /// <summary>The mode, in a sentence.</summary>
    protected virtual string ModeName => Mode;

    /// <summary>The source of a description of ours or theirs, for the trace.</summary>
    protected abstract string Source { get; }

    /// <summary>
    /// Whether an offer or answer has its ICE candidates in it, all of them: there's no trickle in the lab.
    /// </summary>
    protected virtual bool WaitForCandidates => false;

    /// <summary>Gets a side's description to the other side, as <paramref name="sdp"/> has it.</summary>
    protected abstract Task DeliverAsync(SdpLabSide from, SdpLabDescription description, string sdp);

    /// <summary>Throws if a side can't start an exchange now.</summary>
    protected virtual void CheckCanOffer(SdpLabSide side)
    { }

    protected SdpLabSide Side(JsonObject request)
    {
        var side = Arg(request, "side");
        return Sides.FirstOrDefault(x => x.Name == side) ?? throw new SdpLabException($"\"{side}\" isn't a side with a session here.");
    }

    protected override (string Heading, string? Source) Describe(SdpDescriptionRecord record)
    {
        var heading = _nextHeading ?? $"{(record.IsLocal ? "our" : "their")} {record.Type}";
        _nextHeading = null;
        return (heading, Source);
    }

    protected override async Task ActCoreAsync(string action, JsonObject request)
    {
        switch (action)
        {
            case "hold-before-sending":
                _holdBeforeSending = Arg(request, "value") == "on";
                break;

            case "offer":
                await OfferAsync(Side(request), null).ConfigureAwait(false);
                break;

            case "hold":
            case "resume":
                {
                    var side = Side(request);
                    CheckCanOffer(side);
                    side.Hold(action == "hold");
                    await OfferAsync(side, action).ConfigureAwait(false);
                    break;
                }

            case "send":
                await SendAsync(Side(request), request["sdp"]?.GetValue<string>()).ConfigureAwait(false);
                break;

            case "rollback":
                await RollbackAsync(Side(request)).ConfigureAwait(false);
                break;

            default:
                if (!SdpLabSide.IsAction(action))
                {
                    throw new SdpLabException($"\"{action}\" isn't something {ModeName} does.");
                }

                await Side(request).ActAsync(action, request).ConfigureAwait(false);
                break;
        }
    }

    private async Task OfferAsync(SdpLabSide side, string? intent)
    {
        CheckCanOffer(side);

        if (side.Pending != null)
        {
            throw new SdpLabException($"{side.Whose} side has an {side.Pending.Type} waiting to be sent: send it, or roll it back.");
        }

        var sdp = await SetLocalAsync(side, RTCSdpType.offer, intent).ConfigureAwait(false);
        await HandOnAsync(side, new SdpLabDescription(RTCSdpType.offer, sdp, intent)).ConfigureAwait(false);
    }

    /// <summary>Sends a side's description, or keeps it to be sent if the page asked for that.</summary>
    private async Task HandOnAsync(SdpLabSide side, SdpLabDescription description)
    {
        if (_holdBeforeSending)
        {
            side.Pending = description;
            return;
        }

        await DeliverAsync(side, description, description.Sdp).ConfigureAwait(false);
    }

    private async Task SendAsync(SdpLabSide side, string? edited)
    {
        var description = side.Pending ?? throw new SdpLabException($"{side.Whose} side has nothing waiting to be sent.");
        side.Pending = null;

        var sdp = description.Sdp;

        if (!string.IsNullOrWhiteSpace(edited) && Normalise(edited) != Normalise(sdp))
        {
            sdp = edited.ReplaceLineEndings("\r\n");

            // A browser's parser wants the last line ended too.
            if (!sdp.EndsWith("\r\n", StringComparison.Ordinal))
            {
                sdp += "\r\n";
            }

            if (side.IsOurs)
            {
                Note($"Our {description.Type} was edited by hand before it was sent: their side gets this, and ours keeps the one " +
                    "it created. The checks below are on what was sent.", CheckSent(description, sdp), sdp);
            }
            else
            {
                Note($"Their {description.Type} was edited by hand before it was sent: our side gets this, and the checks are on it.", sdp: sdp);
            }
        }

        await DeliverAsync(side, description, sdp).ConfigureAwait(false);
    }

    private static string Normalise(string sdp) => sdp.ReplaceLineEndings("\n").Trim();

    /// <summary>
    /// The standards checks on an SDP of ours edited by hand: on what was sent, where the runner's are on what was set.
    /// </summary>
    private List<string> CheckSent(SdpLabDescription description, string sdp)
    {
        SDP? parsed = null;

        try
        {
            parsed = SDP.ParseSDPDescription(sdp);
        }
        catch (Exception excp)
        {
            return new List<string> { $"The edited SDP doesn't parse: {excp.Message}" };
        }

        var marks = SdpChecks.CheckParsed(sdp, parsed);

        if (parsed != null && IsWebRtc)
        {
            marks.AddRange(SdpChecks.CheckFingerprints(parsed));
        }

        var remote = Ours is RTCPeerConnection pc ? pc.remoteDescription?.sdp : Ours.RemoteDescription;

        if (parsed != null && description.Type == RTCSdpType.answer && remote != null)
        {
            marks.AddRange(SdpChecks.CheckAnswer(remote, sdp, IsWebRtc, SdpSide.Ours));
        }

        return marks;
    }

    /// <summary>
    /// Sets the other side's description on a session here: an offer is answered, and the answer goes back the
    /// same way.
    /// </summary>
    /// <returns>Whether the session took it.</returns>
    protected async Task<bool> TakeAsync(SdpLabSide to, SdpLabDescription description, string sdp)
    {
        var session = to.Session;
        var label = $"{(to.IsOurs ? "their" : "our")} {description.Type}{(description.Intent != null ? $" ({description.Intent})" : "")}";

        if (to.IsOurs)
        {
            _nextHeading = label;
            StateBefore = (session as RTCPeerConnection)?.signalingState;
        }

        SetDescriptionResultEnum result;

        try
        {
            result = session is RTCPeerConnection pc
                ? pc.setRemoteDescription(new RTCSessionDescriptionInit { type = description.Type, sdp = sdp })
                : session.SetRemoteDescription(description.Type == RTCSdpType.offer ? SdpType.offer : SdpType.answer, SDP.ParseSDPDescription(sdp));
        }
        catch (Exception excp) when (excp is not SdpLabException)
        {
            _nextHeading = null;
            StateBefore = null;
            to.Say($"{to.Whose} side couldn't take {label}: {excp.Message}");
            return false;
        }

        if (result != SetDescriptionResultEnum.OK)
        {
            to.Say($"{to.Whose} side refused {label}: {result}.");
            return false;
        }

        if (description.Type == RTCSdpType.offer)
        {
            if (to.Pending is SdpLabDescription crossed)
            {
                to.Pending = null;
                to.Say($"{to.Whose} {crossed.Type}, waiting to be sent, is dropped: {to.Whose} side took {label} over it" +
                    (session is RTCPeerConnection ? ", rolling its own back (an implicit rollback, as W3C WebRTC's setRemoteDescription has it)." : "."));
            }

            var answer = await SetLocalAsync(to, RTCSdpType.answer, description.Intent).ConfigureAwait(false);
            await HandOnAsync(to, new SdpLabDescription(RTCSdpType.answer, answer, description.Intent)).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>Creates a side's offer or answer and sets it as its own.</summary>
    private async Task<string> SetLocalAsync(SdpLabSide side, RTCSdpType type, string? intent)
    {
        var session = side.Session;
        var what = $"{side.Whose} {type}{(intent != null ? $" ({intent})" : "")}";

        if (side.IsOurs)
        {
            _nextHeading = what;
        }

        if (session is RTCPeerConnection pc)
        {
            var init = type == RTCSdpType.offer
                ? pc.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = WaitForCandidates })
                : pc.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = WaitForCandidates });

            if (side.IsOurs)
            {
                StateBefore = pc.signalingState;
            }

            var result = await pc.setLocalDescription(init).ConfigureAwait(false);
            return result == SetDescriptionResultEnum.OK ? init.sdp : throw new SdpLabException($"{what} couldn't be set: {result}.");
        }

        var sdp = (type == RTCSdpType.offer ? session.CreateOffer(null) : session.CreateAnswer(null))
            ?? throw new SdpLabException($"{what} couldn't be created: there's nothing to {(type == RTCSdpType.offer ? "offer" : "answer")}.");
        var set = session.SetLocalDescription(type == RTCSdpType.offer ? SdpType.offer : SdpType.answer, sdp);
        return set == SetDescriptionResultEnum.OK ? sdp.ToString() : throw new SdpLabException($"{what} couldn't be set: {set}.");
    }

    private async Task RollbackAsync(SdpLabSide side)
    {
        var pc = side.PeerConnection;

        if (pc.signalingState != RTCSignalingState.have_local_offer)
        {
            throw new SdpLabException($"{side.Whose} side has no offer to roll back: it's {pc.signalingState}.");
        }

        side.Pending = null;

        if (side.IsOurs)
        {
            _nextHeading = "our rollback";
            StateBefore = pc.signalingState;
        }

        var result = await pc.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }).ConfigureAwait(false);

        if (!side.IsOurs)
        {
            side.Say($"their side rolled its offer back: {result}.");
        }
    }

    protected override void AddState(JsonObject state)
    {
        state["holdBeforeSending"] = _holdBeforeSending;
        var sides = new JsonObject();

        foreach (var side in Sides)
        {
            sides[side.Name] = new JsonObject
            {
                ["profile"] = side.Profile.Name,
                ["signalingState"] = (side.Session as RTCPeerConnection)?.signalingState.ToString(),
                ["pending"] = side.Pending is SdpLabDescription pending
                    ? new JsonObject { ["type"] = pending.Type.ToString(), ["sdp"] = pending.Sdp }
                    : null,
            };
        }

        state["sides"] = sides;
    }

    protected override IEnumerable<SdpLabAction> Actions()
    {
        yield return new SdpLabAction("hold-before-sending", "Hold before sending")
        {
            Choices = new[] { "off", "on" },
            Value = _holdBeforeSending ? "on" : "off",
            Title = HoldTitle,
        };

        foreach (var side in Sides)
        {
            foreach (var action in ExchangeActions(side).Concat(side.Actions()))
            {
                yield return action;
            }
        }
    }

    protected virtual string HoldTitle
        => "Keep each offer and answer once it's set, to edit it by hand or send it when you choose: two offers held and then sent make glare.";

    /// <summary>What starts an exchange, or goes on with one.</summary>
    private static IEnumerable<SdpLabAction> ExchangeActions(SdpLabSide side)
    {
        if (side.Pending is SdpLabDescription pending)
        {
            yield return new SdpLabAction("send", $"Send the {pending.Type}", side.Name)
            {
                TakesSdp = true,
                Title = "Set it on the other side, as it is here: edited, the other side gets the edit.",
            };
        }
        else
        {
            yield return new SdpLabAction("offer", "Offer", side.Name) { Title = "Create an offer, set it, and send it: the other side answers." };
            yield return new SdpLabAction("hold", "Hold", side.Name) { Title = "sendrecv to sendonly, recvonly to inactive (RFC 3264 section 8.4), and offer." };
            yield return new SdpLabAction("resume", "Resume", side.Name) { Title = "Back from hold, and offer." };
        }

        if ((side.Session as RTCPeerConnection)?.signalingState == RTCSignalingState.have_local_offer)
        {
            yield return new SdpLabAction("rollback", "Roll back", side.Name) { Title = "Roll the offer back (RFC 9429 section 4.1.10.2)." };
        }
    }
}
