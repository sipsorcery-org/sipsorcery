//-----------------------------------------------------------------------------
// Filename: SdpSipLab.cs
//
// Description: sdp lab's SIP mode: our session, made from a SIP profile, in a
// call through SIPUserAgent with any SIP endpoint, called or calling in. The
// user agent sets each description, as an application's would; the lab
// writes each to the trace with the SIP message that carried it, and its
// controls are the user agent's: hold, resume, a re-INVITE, video added or
// removed, a direction for the next offer, and hanging up.
//
// One call: a lab waiting for a call takes the first and turns the rest away
// (486). It has no control for a re-INVITE without an offer, or for an UPDATE
// (RFC 3311), but takes theirs: without one our offer goes in the 200 and their
// answer comes in the ACK, and an UPDATE's is answered in the 200.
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

using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpSipLab : SdpLab
{
    private readonly SIPTransport _transport;
    private readonly SIPUserAgent _ua;
    private readonly string? _destination;
    private readonly string? _username;
    private readonly string? _password;
    private readonly object _callLock = new();
    private string _call = "starting";
    private string? _remote;
    private string? _lastIn;
    private string? _intent;
    private RTCSdpType? _lastLocal;
    private bool _taken;
    private bool _weHungUp;

    /// <param name="transport">The SIP transport, with its channels; the lab has it to itself.</param>
    /// <param name="destination">Who to call, or null to wait for a call.</param>
    public SdpSipLab(SdpProfile profile, SIPTransport transport, string? destination, string? username, string? password,
        SdpLabLog log, bool redact, ILogger logger)
        : base("sip", profile, profile.CreateSession(bindToLoopback: false), log, redact,
            new JsonObject { ["name"] = destination ?? "whoever calls" }, logger)
    {
        _transport = transport;
        _destination = destination;
        _username = username;
        _password = password;

        _transport.SIPRequestInTraceEvent += (_, _, request) => In(request.Body, $"{request.Method} (CSeq {request.Header.CSeq})", request);
        _transport.SIPResponseInTraceEvent += (_, _, response) => InResponse(response);
        _transport.SIPRequestOutTraceEvent += (_, _, request) => Out(request.Body, $"{request.Method} (CSeq {request.Header.CSeq})");
        _transport.SIPResponseOutTraceEvent += (_, _, response) =>
            Out(response.Body, $"{(int)response.Status} {response.ReasonPhrase} (CSeq {response.Header.CSeq} {response.Header.CSeqMethod})");

        _ua = new SIPUserAgent(transport, null, isTransportExclusive: true);
        _ua.ClientCallRinging += (_, response) => SetCall("ringing", $"{(int)response.Status} {response.ReasonPhrase}");
        _ua.ClientCallFailed += (_, error, _) => SetCall("failed", error);
        // Raised for our hang-up too.
        _ua.OnCallHungup += _ => { if (!_weHungUp) SetCall("ended", "they hung up"); };
        _ua.OnIncomingCall += (ua, request) => _ = TakeCallAsync(ua, request);
    }

    /// <summary>The user agent, for the tests.</summary>
    public SIPUserAgent UserAgent => _ua;

    /// <summary>Whether a call is up.</summary>
    public bool IsCallUp => _ua.IsCallActive;

    /// <summary>
    /// Calls the destination, or starts waiting for a call. A call's progress goes to the trace and the state.
    /// </summary>
    public async Task StartAsync()
    {
        if (_destination == null)
        {
            SetCall("waiting", "waiting for a call");
            return;
        }

        SetCall("calling", $"calling {_destination}");
        _remote = _destination;
        _intent = "call";

        try
        {
            if (await _ua.Call(_destination, _username, _password, Ours).ConfigureAwait(false))
            {
                SetCall("up", "answered");
            }
        }
        catch (Exception excp)
        {
            SetCall("failed", excp.Message);
        }
    }

    private async Task TakeCallAsync(SIPUserAgent ua, SIPRequest request)
    {
        lock (_callLock)
        {
            if (_taken)
            {
                var busy = new UASInviteTransaction(_transport, request, null);
                busy.SendFinalResponse(SIPResponse.GetResponse(request, SIPResponseStatusCodesEnum.BusyHere, "The lab takes one call"));
                return;
            }

            _taken = true;
        }

        _remote = request.Header.From?.FromURI?.ToString();
        SetCall("answering", $"answering {_remote}");

        try
        {
            var uas = ua.AcceptCall(request);

            if (await ua.Answer(uas, Ours).ConfigureAwait(false))
            {
                SetCall("up", "answered");
            }
            else
            {
                SetCall("failed", "the call couldn't be answered");
            }
        }
        catch (Exception excp)
        {
            SetCall("failed", excp.Message);
        }
    }

    private void SetCall(string state, string note)
    {
        _call = state;
        Note($"Call: {note}.");
        Log.Changed();
    }

    /// <summary>A message in: one with an SDP is where their next description comes from.</summary>
    private void In(string? body, string message, SIPRequest? request = null)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            _lastIn = message;
        }
        else if (request?.Method == SIPMethodsEnum.INVITE)
        {
            _lastIn = null;
            Note($"Their {message} has no offer: ours goes in the 200, and their answer comes in the ACK.");
        }

        if (request?.Method == SIPMethodsEnum.UPDATE)
        {
            Note(string.IsNullOrWhiteSpace(body)
                ? $"Their {message} has no offer: it changes nothing in the session (RFC 3311)."
                : $"Their {message} has an offer: our answer goes in the 200 (RFC 3311).");
        }
    }

    private void InResponse(SIPResponse response)
    {
        In(response.Body, $"{(int)response.Status} {response.ReasonPhrase} (CSeq {response.Header.CSeq} {response.Header.CSeqMethod})");

        if (response.Header.CSeqMethod == SIPMethodsEnum.INVITE && (int)response.Status >= 300 && _ua.IsCallActive)
        {
            var then = response.Status switch
            {
                SIPResponseStatusCodesEnum.RequestPending => "It crossed a request of theirs. The first time, it's tried again in a few seconds (RFC 3261 section 14.1).",
                SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist or SIPResponseStatusCodesEnum.RequestTimeout => "That ends the call (RFC 3261 section 12.2.1.2).",
                _ => "The call goes on as it was.",
            };
            Note($"They turned our re-INVITE down: {(int)response.Status} {response.ReasonPhrase}. {then}");
        }
    }

    /// <summary>A message out with our SDP: which one it went in.</summary>
    private void Out(string? body, string message)
    {
        if (!string.IsNullOrWhiteSpace(body))
        {
            Note($"Our {_lastLocal?.ToString() ?? "SDP"} went in the {message}.");
        }
    }

    protected override (string Heading, string? Source) Describe(SdpDescriptionRecord record)
    {
        if (!record.IsLocal)
        {
            return ($"their {record.Type}", _lastIn ?? "SIP");
        }

        _lastLocal = record.Type;
        var heading = $"our {record.Type}{(_intent != null && record.Type == RTCSdpType.offer ? $" ({_intent})" : "")}";

        if (record.Type == RTCSdpType.offer)
        {
            _intent = null;
        }

        return (heading, null);
    }

    protected override Task ActCoreAsync(string action, JsonObject request)
    {
        if (action != "direction" && !_ua.IsCallActive)
        {
            throw new SdpLabException("There's no call up.");
        }

        switch (action)
        {
            case "hold":
                _intent = "hold";
                _ua.PutOnHold();
                break;

            case "resume":
                _intent = "resume";
                _ua.TakeOffHold();
                break;

            case "reinvite":
                _intent = "re-INVITE";
                if (!_ua.SendReInvite())
                {
                    throw new SdpLabException("The re-INVITE couldn't be sent: see the trace.");
                }
                break;

            case "add-video":
                _intent = "add video";
                _ua.AddVideo();
                break;

            case "remove-video":
                _intent = "remove video";
                _ua.RemoveVideo();
                break;

            case "direction":
                {
                    var kind = ParseKind(Arg(request, "kind"));
                    var direction = ParseDirection(Arg(request, "value"));
                    Ours.SetMediaStreamStatus(kind, direction);
                    Note($"Our {kind} direction set to {DirectionName(direction)}: the next re-INVITE has it.");
                    break;
                }

            case "hangup":
                _weHungUp = true;
                _ua.Hangup();
                SetCall("ended", "we hung up");
                break;

            default:
                throw new SdpLabException($"\"{action}\" isn't something the SIP mode does.");
        }

        return Task.CompletedTask;
    }

    protected override void AddState(JsonObject state)
    {
        state["call"] = new JsonObject
        {
            ["state"] = _call,
            ["remote"] = _remote,
            ["onHold"] = _ua.IsOnLocalHold,
            ["heldByThem"] = _ua.IsOnRemoteHold,
        };
    }

    protected override IEnumerable<SdpLabAction> Actions()
    {
        if (!_ua.IsCallActive)
        {
            yield break;
        }

        yield return _ua.IsOnLocalHold
            ? new SdpLabAction("resume", "Resume") { Title = "A re-INVITE that takes the hold off: SIPUserAgent's TakeOffHold." }
            : new SdpLabAction("hold", "Hold") { Title = "A re-INVITE with every stream sendonly: SIPUserAgent's PutOnHold." };
        yield return new SdpLabAction("reinvite", "Re-INVITE") { Title = "A re-INVITE offering the session as it is now." };

        if (Ours.VideoStream?.LocalTrack != null)
        {
            yield return new SdpLabAction("add-video", "Add video") { Title = "A re-INVITE with the video stream sending again: SIPUserAgent's AddVideo." };
            yield return new SdpLabAction("remove-video", "Remove video") { Title = "A re-INVITE with the video stream recvonly: SIPUserAgent's RemoveVideo." };
        }

        foreach (var choice in DirectionChoices(Ours, null))
        {
            yield return choice;
        }

        yield return new SdpLabAction("hangup", "Hang up");
    }

    public override void Dispose()
    {
        if (_ua.IsCallActive)
        {
            _ua.Hangup();
        }

        _ua.Dispose();
        _transport.Shutdown();
        base.Dispose();
    }
}
