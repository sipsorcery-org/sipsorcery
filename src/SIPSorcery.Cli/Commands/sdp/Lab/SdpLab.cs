//-----------------------------------------------------------------------------
// Filename: SdpLab.cs
//
// Description: What sdp lab's two modes share: our session, made from a
// profile, and the trace of it, written as descriptions are set. Whatever
// sets a description on our session, the lab's own controls or a SIP user
// agent answering the far end, the session raises a record for it
// (OnDescriptionSet), and the lab writes it as sdp explain would, with the
// same standards checks (SdpSessionRunner.Observe).
//
// The page drives a lab with actions, one at a time, and reads its state:
// what can be done now, as a list the page draws buttons from.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 4.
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

    private readonly SemaphoreSlim _acting = new(1, 1);
    private string? _error;
    private JsonObject? _lastState;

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
                Writer.WriteStep(step, record.At);
                Described(record);
            }
        }
        catch (Exception excp)
        {
            Logger.LogWarning(excp, "The lab couldn't write a description to the trace.");
            Note($"The lab couldn't write this description to the trace: {excp.Message}");
        }
    }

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
    /// What the page needs to draw the controls: the mode, what can be done now, and the last error.
    /// </summary>
    public JsonObject State()
    {
        var state = new JsonObject
        {
            ["mode"] = Mode,
            ["started"] = Started,
            ["session"] = IsWebRtc ? "RTCPeerConnection" : "RTPSession",
            ["busy"] = _acting.CurrentCount == 0,
            ["error"] = _error,
        };

        try
        {
            lock (Sync)
            {
                AddState(state);
                state["actions"] = JsonSerializer.SerializeToNode(Actions().ToList(), JsonOptions);
            }

            _lastState = state.DeepClone().AsObject();
        }
        catch (InvalidOperationException) when (_lastState != null)
        {
            // A session's streams changed while they were read, by an action or the far end: the page has the last
            // state, and gets the next when the change is done.
            return _lastState.DeepClone().AsObject();
        }

        return state;
    }

    /// <summary>The mode's own state.</summary>
    protected abstract void AddState(JsonObject state);

    /// <summary>What can be done now.</summary>
    protected abstract IEnumerable<SdpLabAction> Actions();

    /// <summary>
    /// Takes an action, one at a time. A lab exception is the page's to show: it becomes the state's error.
    /// </summary>
    public async Task<JsonObject> ActAsync(JsonObject request)
    {
        var action = request["action"]?.GetValue<string>() ?? throw new SdpLabException("The request has no action.");

        if (!await _acting.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false))
        {
            throw new SdpLabException("The lab is still busy with the last action.");
        }

        try
        {
            _error = null;
            Log.Changed();
            await ActCoreAsync(action, request).ConfigureAwait(false);
        }
        catch (SdpLabException excp)
        {
            _error = excp.Message;
        }
        catch (Exception excp)
        {
            // The library's, from the session or the user agent: the lab is the application here, and it shows it.
            Logger.LogWarning(excp, "The lab's {Action} failed.", action);
            _error = $"{action} failed: {excp.Message}";
            Note($"{action} failed: {excp.GetType().Name}: {excp.Message}");
        }
        finally
        {
            _acting.Release();
            Log.Changed();
        }

        return State();
    }

    protected abstract Task ActCoreAsync(string action, JsonObject request);

    protected static string Arg(JsonObject request, string name)
        => request[name]?.GetValue<string>() is string value && value.Length > 0
            ? value
            : throw new SdpLabException($"The action needs a {name}.");

    protected static MediaStreamStatusEnum ParseDirection(string text) => text.ToLowerInvariant() switch
    {
        "sendrecv" => MediaStreamStatusEnum.SendRecv,
        "sendonly" => MediaStreamStatusEnum.SendOnly,
        "recvonly" => MediaStreamStatusEnum.RecvOnly,
        "inactive" => MediaStreamStatusEnum.Inactive,
        _ => throw new SdpLabException($"\"{text}\" isn't a direction: sendrecv, sendonly, recvonly or inactive."),
    };

    protected static SDPMediaTypesEnum ParseKind(string text) => text.ToLowerInvariant() switch
    {
        "audio" => SDPMediaTypesEnum.audio,
        "video" => SDPMediaTypesEnum.video,
        "text" => SDPMediaTypesEnum.text,
        _ => throw new SdpLabException($"\"{text}\" isn't a kind of track: audio, video or text."),
    };

    protected static string DirectionName(MediaStreamStatusEnum status) => status.ToString().ToLowerInvariant();

    /// <summary>
    /// The primary stream of a kind, whose direction SetMediaStreamStatus sets.
    /// </summary>
    protected static MediaStream? PrimaryStream(RTPSession session, SDPMediaTypesEnum kind) => kind switch
    {
        SDPMediaTypesEnum.audio => session.AudioStream,
        SDPMediaTypesEnum.video => session.VideoStream,
        SDPMediaTypesEnum.text => session.TextStream,
        _ => null,
    };

    /// <summary>
    /// A session's choices of direction, a kind each, for the kinds it has a track of.
    /// </summary>
    protected static IEnumerable<SdpLabAction> DirectionChoices(RTPSession session, string? side)
    {
        var snapshot = session.GetMediaSnapshot();

        foreach (var kind in new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.text })
        {
            if (PrimaryStream(session, kind) is MediaStream stream && stream.LocalTrack is MediaStreamTrack track)
            {
                // What the application chose is what an answer narrowed it from, if one did.
                var shown = snapshot.Streams.FirstOrDefault(x => x.Kind == kind && x.Index == stream.Index);
                var chosen = shown?.LocalStatusBeforeAnswer ?? shown?.LocalStatus ?? track.StreamStatus;

                yield return new SdpLabAction("direction", $"{kind} direction", side)
                {
                    Kind = kind.ToString(),
                    Choices = new[] { "sendrecv", "sendonly", "recvonly", "inactive" },
                    Value = DirectionName(chosen),
                    Title = $"The direction our next offer or answer gives the first {kind} track. It doesn't start an exchange.",
                };
            }
        }
    }

    public virtual void Dispose()
    {
        Ours.OnDescriptionSet -= OnDescriptionSet;
        Runner.Dispose();
        _acting.Dispose();
    }
}
