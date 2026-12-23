//-----------------------------------------------------------------------------
// Filename: SdpLoopbackLab.cs
//
// Description: sdp lab's loopback mode: our session and another, each made
// from a profile, in the same process, with the SDP passed between them by
// the lab. Either side can offer, hold, resume, change a direction, add or
// remove a track, restart ICE or add a data channel (WebRTC). An offer or
// answer can be held before it's sent, to edit it by hand or to send both
// sides' offers at once (glare), and a WebRTC offer rolled back.
//
// The trace is our session's; the other session's streams go in as peer
// events, its own view of the far end. Two copies of the same library agree
// on their shared mistakes, so this is for showing sequences: the SIP and
// browser modes are the real checks (docs/sdp-inspector.md, 3.5).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 4.
// 22 Dec 2026  Aaron Clauson   What the browser mode does too moved to SdpSignallingLab and SdpLabSide.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpLoopbackLab : SdpSignallingLab
{
    private readonly SdpLabSide _theirSide;
    private readonly SdpLabMedia _theirMedia;
    private string? _lastPeer;

    public SdpLoopbackLab(SdpProfile ours, SdpProfile theirs, SdpLabLog log, bool redact, ILogger logger)
        : base("loopback", ours, ours.CreateSession(), log, redact,
            new JsonObject { ["name"] = $"loopback: {theirs.Name ?? "a profile"}", ["profile"] = JsonNode.Parse(theirs.ToJson()) }, logger)
    {
        _theirSide = new SdpLabSide(SdpLabSide.THEIRS, theirs.CreateSession(), theirs, x => Note(x));
        _theirMedia = new SdpLabMedia(Theirs, x => Note($"Their side: {x}"));
        WritePeer();
    }

    /// <summary>The other session, for the tests.</summary>
    public RTPSession Theirs => _theirSide.Session;

    protected override IEnumerable<SdpLabSide> Sides => new[] { OurSide, _theirSide };

    protected override string Source => "loopback";

    protected override async Task ActCoreAsync(string action, JsonObject request)
    {
        await base.ActCoreAsync(action, request).ConfigureAwait(false);
        await StartAsync().ConfigureAwait(false);
        WritePeer();
    }

    /// <summary>
    /// Starts sessions that aren't peer connections once they've an answer, as a SIP user agent does when a call's
    /// answered. It leaves the streams that have been started as they are.
    /// </summary>
    private async Task StartAsync()
    {
        if (!IsWebRtc && Steps.Any(x => x.Record?.Type == RTCSdpType.answer && x.Record.Result == SetDescriptionResultEnum.OK))
        {
            await Ours.Start().ConfigureAwait(false);
            await Theirs.Start().ConfigureAwait(false);
        }
    }

    protected override void UpdateMedia()
    {
        base.UpdateMedia();
        // The watch can look before the constructor's done.
        _theirMedia?.Update();
    }

    protected override Task DeliverAsync(SdpLabSide from, SdpLabDescription description, string sdp)
        => TakeAsync(from.IsOurs ? _theirSide : OurSide, description, sdp);

    /// <summary>The other session's streams, when they've changed since they were last written.</summary>
    private void WritePeer()
    {
        var snapshot = Theirs.GetMediaSnapshot();
        var json = JsonSerializer.Serialize(snapshot, SdpTraceFormat.JsonOptions);

        lock (Sync)
        {
            if (json != _lastPeer)
            {
                _lastPeer = json;
                Writer.WritePeer(snapshot, DateTime.UtcNow);
            }
        }
    }

    public override void Dispose()
    {
        _theirMedia.Dispose();

        if (Theirs is RTCPeerConnection pc)
        {
            pc.close();
        }
        else
        {
            Theirs.Close("sdp lab done");
        }

        base.Dispose();
    }
}
