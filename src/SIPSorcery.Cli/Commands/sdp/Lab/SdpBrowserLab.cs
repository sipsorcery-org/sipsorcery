//-----------------------------------------------------------------------------
// Filename: SdpBrowserLab.cs
//
// Description: sdp lab's browser mode: our RTCPeerConnection against the
// browser that opens the lab's peer page (peer.html), Chrome, Edge, Firefox or
// Safari. The page has a peer connection of its own, and the lab carries the
// SDP between them: what we send goes to the page as a server-sent event, and
// what the page sends comes back in a POST. Each description has all its ICE
// candidates in it.
//
// The browser's side is driven from either page: the peer page has the
// controls, and says what they are in each report, so the inspector page can
// draw the same ones; a click there goes to the peer page to be done.
//
// The report is the browser's own view of the session, from its transceivers,
// getParameters() and getStats(). It comes once a second, and goes in the
// trace when anything but its counts has changed, and otherwise every
// COUNTS_INTERVAL, so that a long run doesn't fill the trace.
//
// If both sides' offers cross on the way, the browser is the polite side of
// W3C WebRTC's perfect negotiation (section 10.7) and the lab the impolite
// one: it drops the browser's offer, and the browser rolls its own back to
// take ours.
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

using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpBrowserLab : SdpSignallingLab
{
    /// <summary>The peer page, among the page's files.</summary>
    public const string PAGE = "peer.html";

    /// <summary>How often a report with nothing new but its counts goes in the trace.</summary>
    private static readonly TimeSpan COUNTS_INTERVAL = TimeSpan.FromSeconds(10);

    /// <summary>The names of a report's counts: a change in one alone isn't news.</summary>
    private static readonly HashSet<string> _counts = new() { "packets", "bytes", "lost", "frames" };

    /// <summary>
    /// How long the page there is has to say it's still there when another says hello. A page says goodbye when it's
    /// closed or loaded again, but a browser needn't send what a page posts as it goes.
    /// </summary>
    private static readonly TimeSpan STILL_THERE_TIMEOUT = TimeSpan.FromSeconds(1.5);

    private const int MAX_TEXT = 2000;
    private const int MAX_ACTIONS = 200;

    private readonly object _pageLock = new();
    private SdpLabLog? _outbox;
    private string? _page;
    private string? _browser;
    private string? _signalingState;
    private bool _gone;
    private bool _over;
    private TaskCompletionSource? _stillThere;
    private JsonArray _actions = new();
    private string? _lastSettled;
    private DateTime _lastWritten;
    private (JsonObject? Report, DateTime At) _lastReport;

    public SdpBrowserLab(SdpProfile profile, SdpLabLog log, bool redact, ILogger logger)
        : base("browser", profile, profile.CreateSession(bindToLoopback: false), log, redact, new JsonObject { ["name"] = "a browser" }, logger)
    { }

    protected override IEnumerable<SdpLabSide> Sides => new[] { OurSide };

    protected override string Source => "browser";

    protected override string ModeName => "the browser mode";

    protected override bool WaitForCandidates => true;

    protected override string HoldTitle
        => "Keep each offer and answer of ours once it's set, to edit it by hand or send it when you choose. An offer from the browser " +
           "while ours waits is glare: ours is rolled back.";

    public override bool IsOver => _over;

    /// <summary>Whether a browser's page is the far end now.</summary>
    public bool IsPageHere
    {
        get
        {
            lock (_pageLock)
            {
                return _page != null && !_gone;
            }
        }
    }

    /// <summary>What's waiting to go to a page, for its event stream; null for a page that isn't this lab's.</summary>
    public SdpLabLog? OutboxOf(string? page)
    {
        lock (_pageLock)
        {
            return page != null && page == _page ? _outbox : null;
        }
    }

    // ---- From the page ----

    /// <summary>
    /// Takes a message from a peer page. A hello from a page that needs a session of its own is answered with
    /// over, and the lab is over: SdpLabHost makes the next.
    /// </summary>
    public async Task<JsonObject> TakeMessageAsync(JsonObject message)
    {
        var type = Arg(message, "type");
        var page = Arg(message, "page");

        if (type == "hello")
        {
            var takeOver = message["takeOver"]?.GetValue<bool>() == true || !await IsStillThereAsync(page).ConfigureAwait(false);
            return Join(page, Text(message, "browser") ?? "a browser", takeOver);
        }

        lock (_pageLock)
        {
            if (page != _page)
            {
                return new JsonObject { ["gone"] = true };
            }

            _stillThere?.TrySetResult();
        }

        switch (type)
        {
            case "offer":
            case "answer":
                {
                    var sdp = Arg(message, "sdp");
                    var kind = type == "offer" ? RTCSdpType.offer : RTCSdpType.answer;
                    await RunAsync($"their {type}", () => TakeTheirsAsync(kind, sdp), clearsError: false).ConfigureAwait(false);
                    break;
                }

            case "report":
                TakeReport(message);
                break;

            case "did":
                Note(Text(message, "text") ?? "Their side did something, and didn't say what.");
                break;

            case "here":
                break;

            case "bye":
                Gone();
                break;

            default:
                throw new SdpLabException($"\"{type}\" isn't a message the lab takes.");
        }

        return new JsonObject { ["ok"] = true };
    }

    /// <summary>The page has gone: there's no far end until another says hello.</summary>
    private void Gone()
    {
        lock (_pageLock)
        {
            if (_gone)
            {
                return;
            }

            _gone = true;
            _actions = new JsonArray();
        }

        Note($"{_browser}'s page was closed or loaded again. Opened again, it has a new session, with a trace of its own.");
        Log.Changed();
    }

    /// <summary>Whether the page there is, if it isn't the one asking, answers that it's still there.</summary>
    private async Task<bool> IsStillThereAsync(string asking)
    {
        TaskCompletionSource stillThere;

        lock (_pageLock)
        {
            if (_page == null || _gone || _page == asking)
            {
                return true;
            }

            stillThere = _stillThere = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        Send(new JsonObject { ["do"] = "ping" });
        await Task.WhenAny(stillThere.Task, Task.Delay(STILL_THERE_TIMEOUT)).ConfigureAwait(false);

        if (!stillThere.Task.IsCompleted)
        {
            Gone();
        }

        return stillThere.Task.IsCompleted;
    }

    private JsonObject Join(string page, string browser, bool takeOver)
    {
        lock (_pageLock)
        {
            if (page != _page)
            {
                if (_page != null && !_gone && !takeOver)
                {
                    return new JsonObject { ["taken"] = true };
                }

                Send(new JsonObject { ["do"] = "leave" });

                if (IsUsed)
                {
                    // Our session was with the page that's gone: its ICE credentials, its DTLS, its m-lines.
                    _gone = true;
                    _over = true;
                    return new JsonObject { ["over"] = true };
                }

                _page = page;
                _browser = browser;
                _outbox = new SdpLabLog();
                _gone = false;
            }
        }

        Note($"{browser} opened the peer page.");
        Log.Changed();

        // The browser starts with a track of each kind we have one of.
        var tracks = Profile.Tracks.Select(x => x.Kind.ToLowerInvariant()).Where(x => x == "audio" || x == "video").Distinct();
        return new JsonObject { ["ok"] = true, ["tracks"] = new JsonArray(tracks.Select(x => (JsonNode)x!).ToArray()) };
    }

    private async Task TakeTheirsAsync(RTCSdpType type, string sdp)
    {
        var state = OurSide.PeerConnection.signalingState;

        if (type == RTCSdpType.offer && state == RTCSignalingState.have_local_offer && OurSide.Pending == null)
        {
            Note("Their offer crossed ours, and is dropped: the browser is the polite side (W3C WebRTC section 10.7), so it rolls its own back " +
                "to take ours, and can offer again after.", sdp: sdp);
            return;
        }

        if (type == RTCSdpType.answer && state != RTCSignalingState.have_local_offer)
        {
            Note($"Their answer came with no offer of ours to answer, and is dropped: we're {state}. The browser has the offer agreed, and we don't: offer again.", sdp: sdp);
            return;
        }

        if (!await TakeAsync(OurSide, new SdpLabDescription(type, sdp, null), sdp).ConfigureAwait(false) && type == RTCSdpType.offer)
        {
            Send(new JsonObject { ["do"] = "refused" });
        }
    }

    private void TakeReport(JsonObject message)
    {
        if (message["report"]?.DeepClone() is not JsonObject report)
        {
            throw new SdpLabException("The message has no report.");
        }

        var actions = new JsonArray();

        foreach (var action in (message["actions"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(MAX_ACTIONS)
            .Select(x => x.DeepClone().AsObject()))
        {
            action["side"] = SdpLabSide.THEIRS;
            actions.Add(action);
        }

        var signalingState = Text(report, "signalingState");
        bool changed;

        lock (_pageLock)
        {
            changed = signalingState != _signalingState || actions.ToJsonString() != _actions.ToJsonString();
            _signalingState = signalingState;
            _actions = actions;
        }

        if (changed)
        {
            Log.Changed();
        }

        var settled = report.DeepClone();
        RemoveCounts(settled);
        var text = settled.ToJsonString();
        var now = DateTime.UtcNow;

        lock (Sync)
        {
            _lastReport = (report.DeepClone().AsObject(), now);

            if (text != _lastSettled || now - _lastWritten >= COUNTS_INTERVAL)
            {
                _lastSettled = text;
                _lastWritten = now;
                Writer.WriteBrowser(report, now);
            }
        }
    }

    protected override (JsonObject? Report, DateTime At) FarEndReport => IsPageHere ? _lastReport : default;

    private static void RemoveCounts(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var name in obj.Select(x => x.Key).ToList())
            {
                if (_counts.Contains(name))
                {
                    obj.Remove(name);
                }
                else
                {
                    RemoveCounts(obj[name]);
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array)
            {
                RemoveCounts(item);
            }
        }
    }

    private static string? Text(JsonObject message, string name)
        => message[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
            ? text.Length > MAX_TEXT ? text[..MAX_TEXT] : text
            : null;

    // ---- To the page ----

    private void Send(JsonObject message)
    {
        lock (_pageLock)
        {
            _outbox?.Add(message.ToJsonString(SdpTraceFormat.JsonOptions));
        }
    }

    protected override Task DeliverAsync(SdpLabSide from, SdpLabDescription description, string sdp)
    {
        CheckCanOffer(from);
        Send(new JsonObject { ["do"] = "description", ["type"] = description.Type.ToString(), ["sdp"] = sdp });
        return Task.CompletedTask;
    }

    protected override void CheckCanOffer(SdpLabSide side)
    {
        if (!IsPageHere)
        {
            throw new SdpLabException("There's no browser on the other side: open the peer page in one.");
        }
    }

    protected override Task ActCoreAsync(string action, JsonObject request)
    {
        if (request["side"]?.GetValue<string>() != SdpLabSide.THEIRS)
        {
            return base.ActCoreAsync(action, request);
        }

        CheckCanOffer(OurSide);

        var act = new JsonObject { ["do"] = "act", ["action"] = action };

        foreach (var name in new[] { "kind", "target", "value" })
        {
            act[name] = request[name]?.DeepClone();
        }

        Send(act);
        return Task.CompletedTask;
    }

    protected override IEnumerable<JsonNode> FarEndActions()
    {
        lock (_pageLock)
        {
            return _actions.Select(x => x!.DeepClone()).ToList();
        }
    }

    protected override void AddState(JsonObject state)
    {
        base.AddState(state);

        lock (_pageLock)
        {
            state["peerPage"] = PAGE;
            state["sides"]![SdpLabSide.THEIRS] = new JsonObject
            {
                ["browser"] = _browser,
                ["page"] = _page == null ? "waiting" : _gone ? "gone" : "here",
                ["signalingState"] = _page != null && !_gone ? _signalingState : null,
            };
        }
    }

    public override void Dispose()
    {
        Send(new JsonObject { ["do"] = "leave" });
        base.Dispose();
    }
}
