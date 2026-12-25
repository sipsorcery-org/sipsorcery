//-----------------------------------------------------------------------------
// Filename: SdpLab.cs
//
// Description: What sdp lab's modes share: our session, made from a
// profile, and the trace of it, written as descriptions are set. Whatever
// sets a description on our session, the lab's own controls or a SIP user
// agent answering the far end, the session raises a record for it
// (OnDescriptionSet), and the lab writes it as sdp explain would, with the
// same standards checks (SdpSessionRunner.Observe).
//
// Between descriptions the session goes on changing: ICE connects, DTLS
// finishes, the far end's first packet gives its SSRC. The lab looks once a
// second, and when a peer connection's state changes, and writes the streams
// again when there's something new, with a transport event for the states.
//
// The page drives a lab with actions, one at a time, and reads its state:
// what can be done now, as a list the page draws buttons from.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 4.
// 22 Dec 2026  Aaron Clauson   The session's state as it changes, and a far end's actions, for step 5.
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

/// <summary>
/// An action the page can take now: a button, or a choice when it has choices.
/// </summary>
internal sealed class SdpLabAction
{
    public SdpLabAction(string action, string label, string? side = null)
    {
        Action = action;
        Label = label;
        Side = side;
    }

    public string Action { get; }

    public string Label { get; }

    /// <summary>ours or theirs, for loopback.</summary>
    public string? Side { get; }

    /// <summary>What it does, for a tooltip.</summary>
    public string? Title { get; init; }

    /// <summary>For a stream's action, the kind it's for.</summary>
    public string? Kind { get; init; }

    /// <summary>For one stream's action, its place among its kind's, and its name, which the page puts over its controls.</summary>
    public string? Target { get; init; }

    public string? Group { get; init; }

    /// <summary>For a choice, what can be chosen, and what's chosen now.</summary>
    public IReadOnlyList<string>? Choices { get; init; }

    public string? Value { get; init; }

    /// <summary>For an action on a description waiting to be sent: it takes the SDP as the page has it.</summary>
    public bool TakesSdp { get; init; }
}

/// <summary>An action the lab can't take now, with why: the page shows it.</summary>
internal sealed class SdpLabException : Exception
{
    public SdpLabException(string message) : base(message)
    { }
}

internal abstract class SdpLab : IDisposable
{
    protected static readonly JsonSerializerOptions JsonOptions = new(SdpTraceFormat.JsonOptions);

    /// <summary>How often our session is looked at for a change between descriptions.</summary>
    private static readonly TimeSpan WATCH_INTERVAL = TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim _acting = new(1, 1);
    private readonly Timer _watch;
    private readonly SdpLabMedia _media;
    private readonly SdpPacketWatch _packets;
    private string? _error;
    private string? _lastState;
    private int _stateVersion;
    private string? _lastSnapshot;
    private string? _lastTransport;
    private bool _disposed;

    /// <summary>Held while a description is written, so the trace has one at a time, whichever thread sets it.</summary>
    protected readonly object Sync = new();

    protected SdpLab(string mode, SdpProfile profile, RTPSession ours, SdpLabLog log, bool redact, JsonObject theirs, ILogger logger)
    {
        Mode = mode;
        Profile = profile;
        Ours = ours;
        Log = log;
        Logger = logger;
        Runner = new SdpSessionRunner("sdp lab", ours);
        Writer = new SdpTraceWriter(log.Writer, redact);

        Writer.WriteHeader(
            $"sipsorcery sdp lab {SdpTraceFormat.VersionOf(typeof(SdpLab).Assembly)}",
            DateTime.UtcNow,
            new JsonObject
            {
                ["session"] = IsWebRtc ? "RTCPeerConnection" : "RTPSession",
                ["profile"] = JsonNode.Parse(profile.ToJson()),
                ["mode"] = mode,
            },
            theirs);
        Writer.WriteStep(Runner.Steps[0], DateTime.UtcNow);

        ours.OnDescriptionSet += OnDescriptionSet;

        _media = new SdpLabMedia(ours, x => Note(x));
        _packets = new SdpPacketWatch(ours, SdpLabMedia.HasEncoder);

        _lastSnapshot = Serialise(ours.GetMediaSnapshot());
        _watch = new Timer(_ => WriteChanges(), null, WATCH_INTERVAL, WATCH_INTERVAL);

        if (ours is RTCPeerConnection pc)
        {
            pc.oniceconnectionstatechange += _ => LookNow();
            pc.onconnectionstatechange += _ => LookNow();
        }
    }

    public string Mode { get; }

    /// <summary>When the lab started: a page that sees another knows the lab it had has gone.</summary>
    public DateTime Started { get; } = DateTime.UtcNow;

    public SdpProfile Profile { get; }

    /// <summary>Our session.</summary>
    public RTPSession Ours { get; }

    public SdpLabLog Log { get; }

    protected ILogger Logger { get; }

    protected SdpSessionRunner Runner { get; }

    protected SdpTraceWriter Writer { get; }

    public bool IsWebRtc => Ours is RTCPeerConnection;

    /// <summary>The steps written so far, as the runner has them.</summary>
    public IReadOnlyList<SdpRunStep> Steps => Runner.Steps;

    /// <summary>Whether a description has been set on our session, by either side.</summary>
    public bool IsUsed { get; private set; }

    /// <summary>
    /// Whether the far end this lab had has gone for good, so another needs a new session: see SdpLabHost.
    /// </summary>
    public virtual bool IsOver => false;

    /// <summary>
    /// A peer connection's signalling state before the description the lab is about to set on our session, for
    /// the signalling checks; null when it's not the lab setting it.
    /// </summary>
    protected RTCSignalingState? StateBefore { get; set; }

    private void OnDescriptionSet(SdpDescriptionRecord record)
    {
        // The record is raised inside the call that set the description, a SIP user agent's say: an exception from
        // here would go to it, so one is written to the trace instead.
        try
        {
            lock (Sync)
            {
                var (heading, source) = Describe(record);
                var step = Runner.Observe(record, heading, source, StateBefore);
                StateBefore = null;
                IsUsed = true;
                Writer.WriteStep(step, record.At);
                _lastSnapshot = Serialise(record.After ?? step.Snapshot);
                HoldPacketsTo(record, record.After ?? step.Snapshot);
                Described(record);
            }
        }
        catch (Exception excp)
        {
            Logger.LogWarning(excp, "The lab couldn't write a description to the trace.");
            Note($"The lab couldn't write this description to the trace: {excp.Message}");
        }
    }

    /// <summary>What the packets are held against from here on: an answer's outcome, and with only an offer, nothing.</summary>
    private void HoldPacketsTo(SdpDescriptionRecord record, MediaSessionSnapshot? after)
    {
        if (record.Type is RTCSdpType.answer or RTCSdpType.pranswer && record.Result == SetDescriptionResultEnum.OK && after != null)
        {
            _packets.Agreed(after, DateTime.UtcNow);
        }
        else
        {
            _packets.Offered();
        }
    }

    private static string? Serialise(MediaSessionSnapshot? snapshot)
        => snapshot == null ? null : JsonSerializer.Serialize(snapshot, SdpTraceFormat.JsonOptions);

    /// <summary>
    /// Looks at our session on the watch's thread, not the caller's: a peer connection's events are raised inside
    /// the library's, which shouldn't wait for the trace.
    /// </summary>
    private void LookNow()
    {
        try
        {
            _watch.Change(TimeSpan.Zero, WATCH_INTERVAL);
        }
        catch (ObjectDisposedException)
        {
            // The lab was disposed of as the event was raised: there's nothing left to look at.
        }
    }

    /// <summary>
    /// Writes our session's streams, a peer connection's states, and what the packets show, if they've changed since
    /// the last time.
    /// </summary>
    private void WriteChanges()
    {
        try
        {
            lock (Sync)
            {
                // Part-way through an action a description can be half set, and what it changes belongs to its own
                // snapshot, which comes with it: RunAsync looks again when the action is done.
                if (_disposed || _acting.CurrentCount == 0)
                {
                    return;
                }

                var now = DateTime.UtcNow;
                WriteSnapshot(now);
                UpdateMedia();
                WritePackets(now);
            }
        }
        catch (Exception excp)
        {
            // Its streams changed while they were read, by an action or the far end: the next look has them.
            Logger.LogDebug(excp, "The lab couldn't look at the session.");
        }
    }

    private void WriteSnapshot(DateTime now)
    {
        var snapshot = Ours.GetMediaSnapshot();
        var json = Serialise(snapshot);

        if (json == _lastSnapshot)
        {
            return;
        }

        _lastSnapshot = json;
        Writer.WriteSnapshot(snapshot, now, SdpTraceWriter.CHANGE);

        if (snapshot.PeerConnection is PeerConnectionSnapshot pc)
        {
            var transport = $"{pc.IceConnectionState} {pc.ConnectionState} {pc.IsDtlsClient} {pc.IsDtlsComplete} {pc.SctpState}";

            if (transport != _lastTransport)
            {
                _lastTransport = transport;
                Writer.WriteTransport(pc, now);
            }
        }
    }

    /// <summary>What the packets show against what was agreed, when there's something new in it.</summary>
    private void WritePackets(DateTime now)
    {
        var (report, reportedAt) = FarEndReport;

        if (_packets.Look(now, report, reportedAt) is IReadOnlyList<SdpObservedStream> observed && _packets.IsNews(observed, now))
        {
            Writer.WriteObserved(observed, now);
        }
    }

    /// <summary>Takes up what's changed in the media the sessions here are sending, once a second and after an action.</summary>
    protected virtual void UpdateMedia() => _media.Update();

    /// <summary>The far end's own view of the session, when it's a browser, and when it came.</summary>
    protected virtual (JsonObject? Report, DateTime At) FarEndReport => default;

    /// <summary>A description's heading and source, from what the lab knows of where it came from.</summary>
    protected abstract (string Heading, string? Source) Describe(SdpDescriptionRecord record);

    /// <summary>After a description of our session is written.</summary>
    protected virtual void Described(SdpDescriptionRecord record)
    { }

    /// <summary>A line in the trace.</summary>
    public void Note(string text, IEnumerable<string>? marks = null, string? sdp = null)
    {
        lock (Sync)
        {
            Writer.WriteNote(DateTime.UtcNow, text, marks, sdp);
        }
    }

    /// <summary>
    /// What the page needs to draw the controls: the mode, what can be done now, and the last error. And its version,
    /// which goes up when the state is different from the last one read: a page is sent states two ways, and tells by
    /// it which is the newer.
    /// </summary>
    public JsonObject State()
    {
        // All of it is read, and numbered, before another is: a higher version is never the older state.
        lock (Sync)
        {
            try
            {
                var state = new JsonObject
                {
                    ["mode"] = Mode,
                    ["started"] = Started,
                    ["session"] = IsWebRtc ? "RTCPeerConnection" : "RTPSession",
                    ["busy"] = _acting.CurrentCount == 0,
                    ["error"] = _error,
                };

                AddState(state);
                var actions = JsonSerializer.SerializeToNode(Actions().ToList(), JsonOptions)!.AsArray();

                foreach (var action in FarEndActions())
                {
                    actions.Add(action);
                }

                state["actions"] = actions;
                var json = state.ToJsonString(SdpTraceFormat.JsonOptions);

                if (json != _lastState)
                {
                    _lastState = json;
                    _stateVersion++;
                }

                state["version"] = _stateVersion;
                return state;
            }
            catch (InvalidOperationException) when (_lastState != null)
            {
                // A session's streams changed while they were read, by an action or the far end: the page has the last
                // state, and gets the next when the change is done.
                var last = JsonNode.Parse(_lastState)!.AsObject();
                last["version"] = _stateVersion;
                return last;
            }
        }
    }

    /// <summary>The mode's own state.</summary>
    protected abstract void AddState(JsonObject state);

    /// <summary>What can be done now.</summary>
    protected abstract IEnumerable<SdpLabAction> Actions();

    /// <summary>What the far end says can be done on its side, in the same shape, when it has a page of its own.</summary>
    protected virtual IEnumerable<JsonNode> FarEndActions() => Enumerable.Empty<JsonNode>();

    /// <summary>
    /// Takes an action, one at a time. A lab exception is the page's to show: it becomes the state's error.
    /// </summary>
    public async Task<JsonObject> ActAsync(JsonObject request)
    {
        var action = request["action"]?.GetValue<string>() ?? throw new SdpLabException("The request has no action.");
        await RunAsync(action, () => ActCoreAsync(action, request), clearsError: true).ConfigureAwait(false);
        return State();
    }

    /// <summary>
    /// Runs an action, or takes a message from the far end, when the one before is done.
    /// </summary>
    /// <param name="what">What it is, for an error.</param>
    /// <param name="clearsError">Whether the last action's error goes: a far end's message keeps it, for the page
    /// to have shown it.</param>
    protected async Task RunAsync(string what, Func<Task> run, bool clearsError)
    {
        if (!await _acting.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false))
        {
            throw new SdpLabException("The lab is still busy with the last action.");
        }

        try
        {
            if (clearsError)
            {
                _error = null;
                Log.Changed();
            }

            await run().ConfigureAwait(false);
        }
        catch (SdpLabException excp)
        {
            _error = excp.Message;
        }
        catch (Exception excp)
        {
            // The library's, from the session or the user agent: the lab is the application here, and it shows it.
            Logger.LogWarning(excp, "The lab's {Action} failed.", what);
            _error = $"{what} failed: {excp.Message}";
            Note($"{what} failed: {excp.GetType().Name}: {excp.Message}");
        }
        finally
        {
            _acting.Release();
            Log.Changed();
            LookNow();
        }
    }

    protected abstract Task ActCoreAsync(string action, JsonObject request);

    internal static string Arg(JsonObject request, string name)
        => request[name]?.GetValue<string>() is string value && value.Length > 0
            ? value
            : throw new SdpLabException($"The action needs a {name}.");

    internal static MediaStreamStatusEnum ParseDirection(string text) => text.ToLowerInvariant() switch
    {
        "sendrecv" => MediaStreamStatusEnum.SendRecv,
        "sendonly" => MediaStreamStatusEnum.SendOnly,
        "recvonly" => MediaStreamStatusEnum.RecvOnly,
        "inactive" => MediaStreamStatusEnum.Inactive,
        _ => throw new SdpLabException($"\"{text}\" isn't a direction: sendrecv, sendonly, recvonly or inactive."),
    };

    internal static SDPMediaTypesEnum ParseKind(string text) => text.ToLowerInvariant() switch
    {
        "audio" => SDPMediaTypesEnum.audio,
        "video" => SDPMediaTypesEnum.video,
        "text" => SDPMediaTypesEnum.text,
        _ => throw new SdpLabException($"\"{text}\" isn't a kind of track: audio, video or text."),
    };

    internal static string DirectionName(MediaStreamStatusEnum status) => status.ToString().ToLowerInvariant();

    /// <summary>
    /// The primary stream of a kind, whose direction SetMediaStreamStatus sets.
    /// </summary>
    internal static MediaStream? PrimaryStream(RTPSession session, SDPMediaTypesEnum kind) => kind switch
    {
        SDPMediaTypesEnum.audio => session.AudioStream,
        SDPMediaTypesEnum.video => session.VideoStream,
        SDPMediaTypesEnum.text => session.TextStream,
        _ => null,
    };

    internal static readonly string[] Directions = { "sendrecv", "sendonly", "recvonly", "inactive" };

    /// <summary>The direction the application chose for a stream: what an answer narrowed it from, if one did.</summary>
    internal static MediaStreamStatusEnum ChosenDirection(MediaSessionSnapshot snapshot, MediaStream stream, MediaStreamTrack track)
    {
        var shown = snapshot.Streams.FirstOrDefault(x => x.Kind == stream.MediaType && x.Index == stream.Index);
        return shown?.LocalStatusBeforeAnswer ?? shown?.LocalStatus ?? track.StreamStatus;
    }

    /// <summary>
    /// A session's choices of direction, a kind each, for the kinds it has a track of.
    /// </summary>
    internal static IEnumerable<SdpLabAction> DirectionChoices(RTPSession session, string? side)
    {
        var snapshot = session.GetMediaSnapshot();

        foreach (var kind in new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.text })
        {
            if (PrimaryStream(session, kind) is MediaStream stream && stream.LocalTrack is MediaStreamTrack track)
            {
                yield return new SdpLabAction("direction", $"{kind} direction", side)
                {
                    Kind = kind.ToString(),
                    Choices = Directions,
                    Value = DirectionName(ChosenDirection(snapshot, stream, track)),
                    Title = $"The direction our next offer or answer gives the first {kind} track. It doesn't start an exchange.",
                };
            }
        }
    }

    public virtual void Dispose()
    {
        lock (Sync)
        {
            _disposed = true;
        }

        _watch.Dispose();
        _media.Dispose();
        Ours.OnDescriptionSet -= OnDescriptionSet;
        Runner.Dispose();
        // Not _acting: an action still running releases it when it's done, and it holds nothing to free.
    }
}
