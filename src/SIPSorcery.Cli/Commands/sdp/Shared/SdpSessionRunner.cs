//-----------------------------------------------------------------------------
// Filename: SdpSessionRunner.cs
//
// Description: Drives an RTPSession (SIP) or RTCPeerConnection (WebRTC) through
// an offer/answer sequence, writing each step to a transcript (SdpTranscript)
// and to a list of steps as values: the result of setting a remote description
// and what it decided per m-line, whether the session raised its remote
// description event, the state it's left in, and each SDP we generate, with
// the standards checks (SdpChecks) on both sides' SDPs.
//
// sdp explain runs it on a profile's session. The SDP negotiation golden tests
// derive from it (SdpGoldenSession) to assert what it only reports: that each
// description set raises one OnDescriptionSet record that agrees with the
// call, and that a description that fails changes nothing the session holds.
// The unit tests compile this file from here (a linked file in
// SIPSorcery.UnitTests.csproj).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created, as the unit tests' SdpGoldenSession.cs.
// 21 Dec 2026  Aaron Clauson   Moved to the CLI for sdp explain; checks the far end's SDP too.
// 21 Dec 2026  Aaron Clauson   Each step keeps the library's record of its description, for a trace.
// 21 Dec 2026  Aaron Clauson   Observe: the same step and checks for a description something else set.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;

// The steps carry the session's MediaSessionSnapshot and SdpDescriptionRecord, which are marked for evaluation
// (SIPSORCERY002).
#pragma warning disable SIPSORCERY002

namespace SIPSorcery.Cli.Commands.Sdp
{
    /// <summary>
    /// One session taken through an offer/answer sequence. Each public method is one step of the transcript.
    /// </summary>
    internal class SdpSessionRunner : IDisposable
    {
        private readonly SdpTranscript _transcript;
        private readonly PayloadTypeTracker _ourPayloadTypes = new PayloadTypeTracker(SdpSide.Ours);
        private readonly PayloadTypeTracker _theirPayloadTypes = new PayloadTypeTracker(SdpSide.Theirs);
        private readonly List<SdpRunStep> _steps = new List<SdpRunStep>();
        private int _remoteDescriptionChanges;
        private SDP? _lastLocalOffer;
        private SDP? _lastLocal;
        private SDP? _lastRemote;
        private SetDescriptionResultEnum? _lastRemoteOfferResult;

        /// <summary>
        /// Each record the session raised, with how many signalling state changes had been raised and the
        /// signalling state when it was.
        /// </summary>
        protected List<RaisedRecord> Records { get; } = new List<RaisedRecord>();

        /// <summary>How many signalling state changes a peer connection has raised.</summary>
        protected int SignallingChanges { get; private set; }

        public RTPSession Session { get; }

        /// <summary>The steps so far, as values.</summary>
        public IReadOnlyList<SdpRunStep> Steps => _steps;

        /// <summary>The transcript so far.</summary>
        public string Transcript => _transcript.ToString();

        protected RTCPeerConnection? PeerConnection => Session as RTCPeerConnection;

        protected bool IsWebRtc => Session is RTCPeerConnection;

        public SdpSessionRunner(string title, RTPSession session)
        {
            Session = session;
            Session.OnRemoteDescriptionChanged += _ => _remoteDescriptionChanges++;
            Session.OnDescriptionSet += record => Records.Add(new RaisedRecord(record, SignallingChanges, PeerConnection?.signalingState));

            if (PeerConnection is RTCPeerConnection pc)
            {
                pc.onsignalingstatechange += () => SignallingChanges++;
            }

            _transcript = new SdpTranscript($"{title} ({(IsWebRtc ? "RTCPeerConnection" : "RTPSession")})");
            var step = Begin("start", "start");
            var snapshot = Session.GetMediaSnapshot();
            step.Snapshot = snapshot;
            _transcript.Block(SdpTranscript.Snapshot(snapshot));

            if (PeerConnection is RTCPeerConnection started && started.signalingState != RTCSignalingState.stable)
            {
                Marks(step, new[] { $"S10 W3C WebRTC section 4.4.1.1: signalingState starts {started.signalingState}, not stable." });
            }
        }

        /// <summary>
        /// Sets a remote offer or answer. For a description that fails, marks any change it left (S1).
        /// </summary>
        public SetDescriptionResultEnum Remote(string heading, SdpType type, string sdp)
            => Remote(heading, type, type == SdpType.offer ? RTCSdpType.offer : RTCSdpType.answer, sdp);

        /// <summary>
        /// Sets a remote WebRTC description of any type: an offer, answer or provisional answer, or a rollback
        /// (no SDP).
        /// </summary>
        public SetDescriptionResultEnum Remote(string heading, RTCSdpType webRtcType, string sdp)
            => Remote(heading, webRtcType == RTCSdpType.offer ? SdpType.offer : SdpType.answer, webRtcType, sdp);

        private SetDescriptionResultEnum Remote(string heading, SdpType type, RTCSdpType webRtcType, string sdp)
        {
            var step = Begin(heading, "remote");
            var recordType = IsWebRtc ? webRtcType : ToWebRtc(type);
            step.Type = recordType;

            var before = SdpTranscript.Snapshot(Session);
            var changes = _remoteDescriptionChanges;
            var stateBefore = PeerConnection?.signalingState;
            int records = Records.Count;

            var result = SetRemote(heading, type, webRtcType, sdp);

            var after = SdpTranscript.Snapshot(Session);
            var record = TakeRecord(records, false, recordType, result, heading, before, after);
            RemoteSet(step, type, webRtcType, sdp, result, record, before, after, _remoteDescriptionChanges > changes, stateBefore);

            return result;
        }

        /// <summary>
        /// What a remote description that was set, by this runner or by whatever drives the session, comes to: its
        /// result, decisions and state, and the checks on it.
        /// </summary>
        /// <param name="raised">Whether the session raised its remote description event, if that's known.</param>
        /// <param name="stateBefore">A peer connection's signalling state before the set, if it's known.</param>
        private void RemoteSet(SdpRunStep step, SdpType type, RTCSdpType webRtcType, string sdp, SetDescriptionResultEnum result,
            SdpDescriptionRecord? record, string before, string after, bool? raised, RTCSignalingState? stateBefore)
        {
            bool isRollback = webRtcType == RTCSdpType.rollback;

            _transcript.Line($"result: {result}");
            step.Result = result;
            step.Record = record;
            Decisions(step, record);

            if (raised is bool wasRaised)
            {
                step.RemoteDescriptionEvent = wasRaised;
                _transcript.Line($"remote description event: {(wasRaised ? "raised" : "not raised")}");
            }

            _transcript.Block(after);
            step.Snapshot = record?.After ?? Session.GetMediaSnapshot();

            if (type == SdpType.offer)
            {
                _lastRemoteOfferResult = result;
            }

            var marks = type == SdpType.offer ? SdpChecks.CheckIncompatibleOffer(sdp, result, IsWebRtc) : new List<string>();
            SDP? parsed = null;

            if (result == SetDescriptionResultEnum.OK && !isRollback)
            {
                parsed = SDP.ParseSDPDescription(sdp);
                marks.AddRange(SdpChecks.CheckParsed(sdp, parsed));

                if (IsWebRtc)
                {
                    marks.AddRange(SdpChecks.CheckFingerprints(parsed));
                }

                if (type == SdpType.answer && IsWebRtc && _lastLocalOffer != null)
                {
                    marks.AddRange(SdpChecks.CheckRemoteAnswer(_lastLocalOffer, parsed));
                }
            }

            // Set exactly when there's a peer connection.
            if (PeerConnection is RTCPeerConnection pc && stateBefore is RTCSignalingState signalingStateBefore)
            {
                marks.AddRange(SdpChecks.CheckRemoteSignalling(webRtcType, signalingStateBefore, result));
                marks.AddRange(SdpChecks.CheckSignalling(pc));
            }

            if (result != SetDescriptionResultEnum.OK)
            {
                var diff = SnapshotDiff.Changes(before, after);
                if (diff.Count > 0)
                {
                    marks.Add("S1 RFC 3261 section 14.1, RFC 9429 section 5.9: the description failed and changed the session:\n" +
                        string.Join("\n", diff));
                }
            }

            // The far end's SDP is checked as ours is: an answer against our offer, a re-offer against their last
            // SDP, and the codec each payload type number stands for.
            if (parsed != null)
            {
                if (type == SdpType.answer && _lastLocalOffer != null)
                {
                    marks.AddRange(SdpChecks.CheckAnswer(_lastLocalOffer, sdp, IsWebRtc, SdpSide.Theirs));
                }
                else if (type == SdpType.offer && _lastRemote != null)
                {
                    marks.AddRange(SdpChecks.CheckReoffer(_lastRemote, parsed, SdpSide.Theirs));
                }

                marks.AddRange(_theirPayloadTypes.Add(parsed));
                _lastRemote = parsed;
            }

            Marks(step, marks);
        }

        /// <summary>
        /// Sets a remote description: the one call a remote step makes.
        /// </summary>
        protected virtual SetDescriptionResultEnum SetRemote(string heading, SdpType type, RTCSdpType webRtcType, string sdp)
            => PeerConnection is RTCPeerConnection pc
                ? pc.setRemoteDescription(new RTCSessionDescriptionInit { type = webRtcType, sdp = sdp })
                : Session.SetRemoteDescription(type, SDP.ParseSDPDescription(sdp));

        /// <summary>
        /// The record a description set raised, if it raised one.
        /// </summary>
        /// <param name="recordsBefore">How many records had been raised before the call.</param>
        /// <param name="isLocal">Whether the call set a local description.</param>
        /// <param name="type">The type of description the call set.</param>
        /// <param name="result">The call's result.</param>
        /// <param name="what">The call, for a message.</param>
        /// <param name="before">The session's state before the call, as the transcript prints it.</param>
        /// <param name="after">The session's state after the call, as the transcript prints it.</param>
        protected virtual SdpDescriptionRecord? TakeRecord(int recordsBefore, bool isLocal, RTCSdpType type, SetDescriptionResultEnum result,
            string what, string before, string after)
            => Records.Count > recordsBefore ? Records[recordsBefore].Record : null;

        /// <summary>
        /// Creates our answer to the remote offer, sets it as our own (our local description, for WebRTC), and
        /// checks it against the offer.
        /// </summary>
        public string? Answer(string heading = "our answer")
        {
            var step = Begin(heading, "answer");
            step.Type = RTCSdpType.answer;

            if (_lastRemoteOfferResult != SetDescriptionResultEnum.OK)
            {
                Note($"not answered: their offer was {(_lastRemoteOfferResult?.ToString() ?? "not set")}");
                return null;
            }

            string? answer;
            SDP? offer;

            if (PeerConnection is RTCPeerConnection pc)
            {
                var init = pc.createAnswer();
                SetLocal(step, pc, init);
                answer = init.sdp;
                offer = pc.remoteDescription?.sdp;
            }
            else
            {
                answer = SetSessionLocal(step, SdpType.answer, Session.CreateAnswer(null));
                offer = Session.RemoteDescription;
            }

            if (answer == null)
            {
                Note("no answer");
                return null;
            }

            LocalAnswerSet(step, answer, offer);

            return answer;
        }

        /// <summary>Our answer, as it was set: its SDP, how its o= line moved on, and the checks on it.</summary>
        private void LocalAnswerSet(SdpRunStep step, string answer, SDP? offer)
        {
            _transcript.Sdp("sdp", answer);
            step.Sdp = SdpTranscript.NormaliseSdp(answer);

            var parsed = SDP.ParseSDPDescription(answer);
            Origin(step, parsed);
            var marks = offer == null ? new List<string>() : SdpChecks.CheckAnswer(offer, answer, IsWebRtc, SdpSide.Ours);
            marks.AddRange(SdpChecks.CheckH264PacketizationMode(parsed, "our answer"));
            marks.AddRange(_ourPayloadTypes.Add(parsed));
            Marks(step, marks);
        }

        /// <summary>
        /// Creates our offer, and sets it as our own (our local description, for WebRTC).
        /// </summary>
        public string Offer(string heading = "our offer")
        {
            var step = Begin(heading, "offer");
            step.Type = RTCSdpType.offer;

            string offer;

            if (PeerConnection is RTCPeerConnection pc)
            {
                var init = pc.createOffer();
                SetLocal(step, pc, init);
                offer = init.sdp;
            }
            else
            {
                offer = SetSessionLocal(step, SdpType.offer, Session.CreateOffer(null)) ?? string.Empty;
            }

            LocalOfferSet(step, offer);

            return offer;
        }

        /// <summary>Our offer, as it was set: its SDP, how its o= line moved on, and the checks on it.</summary>
        private void LocalOfferSet(SdpRunStep step, string offer)
        {
            _transcript.Sdp("sdp", offer);
            step.Sdp = SdpTranscript.NormaliseSdp(offer);
            var previous = _lastLocal;
            _lastLocalOffer = SDP.ParseSDPDescription(offer);
            Origin(step, _lastLocalOffer);

            var marks = previous == null ? new List<string>() : SdpChecks.CheckReoffer(previous, _lastLocalOffer, SdpSide.Ours);
            marks.AddRange(SdpChecks.CheckH264PacketizationMode(_lastLocalOffer, "our offer"));
            marks.AddRange(_ourPayloadTypes.Add(_lastLocalOffer));
            Marks(step, marks);
        }

        /// <summary>
        /// A description that something else set on the session, a SIP user agent say, from the record the
        /// session raised for it: a step as the runner's own would be, with the same checks. What a record doesn't
        /// say is left out: whether the remote description event was raised, and the signalling checks.
        /// </summary>
        /// <param name="record">The record the session raised.</param>
        /// <param name="heading">The step's heading.</param>
        /// <param name="source">Where a remote description came from, e.g. the SIP message.</param>
        /// <param name="stateBefore">A peer connection's signalling state before the description was set, if the
        /// caller knows it: with it, the signalling checks run as for the runner's own steps.</param>
        public SdpRunStep Observe(SdpDescriptionRecord record, string heading, string? source = null, RTCSignalingState? stateBefore = null)
        {
            var sdp = record.Sdp ?? string.Empty;
            var before = record.Before != null ? SdpTranscript.Snapshot(record.Before) : string.Empty;
            var after = record.After != null ? SdpTranscript.Snapshot(record.After) : SdpTranscript.Snapshot(Session);

            if (!record.IsLocal)
            {
                var remote = Begin(heading, "remote");
                remote.Type = record.Type;
                remote.Source = source;
                RemoteSet(remote, record.Type == RTCSdpType.offer ? SdpType.offer : SdpType.answer, record.Type, sdp, record.Result, record,
                    before, after, null, stateBefore);
                return remote;
            }

            var step = Begin(heading, record.Type == RTCSdpType.offer ? "offer" : record.Type == RTCSdpType.rollback ? "rollback" : "answer");
            step.Type = record.Type;
            step.Source = source;
            step.Result = record.Result;
            step.Record = record;
            step.Snapshot = record.After ?? Session.GetMediaSnapshot();

            if (record.Type == RTCSdpType.rollback)
            {
                _transcript.Line($"result: {record.Result}");
                Decisions(step, record);
                _transcript.Block(after);
            }
            else
            {
                if (record.Result != SetDescriptionResultEnum.OK)
                {
                    _transcript.Line($"local description: {record.Result}");
                    Decisions(step, record);
                }

                if (record.Type == RTCSdpType.offer)
                {
                    LocalOfferSet(step, sdp);
                }
                else
                {
                    LocalAnswerSet(step, sdp, PeerConnection?.remoteDescription?.sdp ?? Session.RemoteDescription);
                }
            }

            if (PeerConnection is RTCPeerConnection pc && stateBefore != null)
            {
                step.SignalingState = pc.signalingState;
                Marks(step, SdpChecks.CheckSignalling(pc));
            }

            return step;
        }

        /// <summary>
        /// Sets an offer or answer the SIP session created as its own, noting a failure, and returns its SDP.
        /// </summary>
        private string? SetSessionLocal(SdpRunStep step, SdpType type, SDP? sdp)
        {
            if (sdp == null)
            {
                return null;
            }

            var before = SdpTranscript.Snapshot(Session);
            int records = Records.Count;
            var result = Session.SetLocalDescription(type, sdp);
            var record = TakeRecord(records, true, ToWebRtc(type), result, $"local {type}", before, SdpTranscript.Snapshot(Session));
            step.Result = result;
            step.Record = record;
            step.Snapshot = record?.After;

            if (result != SetDescriptionResultEnum.OK)
            {
                _transcript.Line($"local description: {result}");
                Decisions(step, record);
            }

            return sdp.ToString();
        }

        /// <summary>
        /// Sets our offer or answer as the local description (WebRTC): a failure, and anything that breaks the
        /// W3C rules for the descriptions, goes in the transcript.
        /// </summary>
        private void SetLocal(SdpRunStep step, RTCPeerConnection pc, RTCSessionDescriptionInit init)
        {
            var before = SdpTranscript.Snapshot(Session);
            int records = Records.Count;
            var result = pc.setLocalDescription(init).Result;
            var record = TakeRecord(records, true, init.type, result, $"local {init.type}", before, SdpTranscript.Snapshot(Session));
            step.Result = result;
            step.Record = record;
            step.Snapshot = record?.After;

            if (result != SetDescriptionResultEnum.OK)
            {
                _transcript.Line($"local description: {result}");
                Decisions(step, record);
            }

            _transcript.Line($"signalling state: {pc.signalingState}");
            step.SignalingState = pc.signalingState;
            Marks(step, SdpChecks.CheckSignalling(pc));
        }

        /// <summary>
        /// Rolls our outstanding offer back (WebRTC). For a rollback that fails, marks any change it left (S1).
        /// </summary>
        public SetDescriptionResultEnum LocalRollback(string heading = "our rollback")
        {
            var pc = PeerConnection ?? throw new InvalidOperationException("Only a peer connection rolls its offer back.");
            var step = Begin(heading, "rollback");
            step.Type = RTCSdpType.rollback;

            var before = SdpTranscript.Snapshot(Session);
            int records = Records.Count;
            var result = pc.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }).Result;
            var after = SdpTranscript.Snapshot(Session);
            var record = TakeRecord(records, true, RTCSdpType.rollback, result, heading, before, after);

            _transcript.Line($"result: {result}");
            step.Result = result;
            step.Record = record;
            Decisions(step, record);
            _transcript.Block(after);
            step.Snapshot = record?.After ?? Session.GetMediaSnapshot();

            var marks = SdpChecks.CheckSignalling(pc);
            if (result != SetDescriptionResultEnum.OK)
            {
                var diff = SnapshotDiff.Changes(before, after);
                if (diff.Count > 0)
                {
                    marks.Add("S1 RFC 9429 section 5.9: the rollback failed and changed the session:\n" + string.Join("\n", diff));
                }
            }
            Marks(step, marks);

            return result;
        }

        /// <summary>
        /// Adds a line of explanation to the transcript, e.g. what a step stands for.
        /// </summary>
        public void Note(string text)
        {
            _transcript.Line(text);
            _steps[_steps.Count - 1].Notes.Add(text);
        }

        /// <summary>
        /// Records the session's state as it is now.
        /// </summary>
        public void State(string heading)
        {
            var step = Begin(heading, "state");
            var snapshot = Session.GetMediaSnapshot();
            step.Snapshot = snapshot;
            _transcript.Block(SdpTranscript.Snapshot(snapshot));
        }

        private SdpRunStep Begin(string heading, string action)
        {
            _transcript.Step(heading);
            var step = new SdpRunStep(heading, action);
            _steps.Add(step);
            return step;
        }

        private void Marks(SdpRunStep step, IEnumerable<string> marks)
        {
            var list = marks.ToList();
            step.Marks.AddRange(list);
            _transcript.Marks(list);
        }

        /// <summary>A record's failure reason and decisions, under the line with its result.</summary>
        private void Decisions(SdpRunStep step, SdpDescriptionRecord? record)
        {
            if (record == null)
            {
                return;
            }

            step.FailureReason = record.FailureReason;
            step.Decisions = record.Media;
            step.Omitted = record.Omitted;

            var decisions = SdpTranscript.Decisions(record);
            if (decisions.Length > 0)
            {
                _transcript.Block(decisions);
            }
        }

        private static RTCSdpType ToWebRtc(SdpType type) => type == SdpType.offer ? RTCSdpType.offer : RTCSdpType.answer;

        /// <summary>
        /// How the o= line moved on from our last SDP: RFC 3264 section 8 keeps the session ID and puts
        /// the version up by one for a changed SDP.
        /// </summary>
        private void Origin(SdpRunStep step, SDP sdp)
        {
            string text;

            if (_lastLocal == null)
            {
                text = "o=: first";
            }
            else
            {
                text = $"o=: session id {(sdp.SessionId == _lastLocal.SessionId ? "same" : "changed")}, version {(long)sdp.AnnouncementVersion - (long)_lastLocal.AnnouncementVersion:+0;-0;+0}";
            }

            _lastLocal = sdp;
            step.Origin = text;
            _transcript.Line(text);
        }

        public void Dispose()
        {
            if (PeerConnection is RTCPeerConnection pc)
            {
                pc.close();
            }
            else
            {
                Session.Close("sdp run done");
            }
        }

        /// <summary>
        /// A record the session raised, with how many signalling state changes had been raised when it was and the
        /// signalling state then.
        /// </summary>
        protected sealed class RaisedRecord
        {
            public RaisedRecord(SdpDescriptionRecord record, int signallingChanges, RTCSignalingState? state)
            {
                Record = record;
                SignallingChanges = signallingChanges;
                State = state;
            }

            public SdpDescriptionRecord Record { get; }

            public int SignallingChanges { get; }

            public RTCSignalingState? State { get; }
        }
    }

    /// <summary>
    /// One step of a run, as values: what the transcript says of it.
    /// </summary>
    internal sealed class SdpRunStep
    {
        public SdpRunStep(string heading, string action)
        {
            Heading = heading;
            Action = action;
        }

        /// <summary>The step's heading in the transcript.</summary>
        public string Heading { get; }

        /// <summary>start, remote, offer, answer, rollback or state.</summary>
        public string Action { get; }

        /// <summary>Where a remote description came from, if the caller says.</summary>
        public string? Source { get; set; }

        /// <summary>The type of description the step set.</summary>
        public RTCSdpType? Type { get; set; }

        /// <summary>The result of setting it: for our offer or answer, of setting it as our own.</summary>
        public SetDescriptionResultEnum? Result { get; set; }

        /// <summary>Why it failed, if it did.</summary>
        public string? FailureReason { get; set; }

        /// <summary>For a remote description that was set, the decision for each of its m-lines.</summary>
        public IReadOnlyList<SdpMediaDecision>? Decisions { get; set; }

        /// <summary>For a remote answer, the streams it left out.</summary>
        public IReadOnlyList<SdpOmittedStream>? Omitted { get; set; }

        /// <summary>Whether the session raised OnRemoteDescriptionChanged.</summary>
        public bool? RemoteDescriptionEvent { get; set; }

        /// <summary>A peer connection's signalling state after our offer or answer.</summary>
        public RTCSignalingState? SignalingState { get; set; }

        /// <summary>Our offer or answer, normalised as the transcript prints it.</summary>
        public string? Sdp { get; set; }

        /// <summary>How our o= line moved on from our last SDP.</summary>
        public string? Origin { get; set; }

        /// <summary>The session's streams after the step.</summary>
        public MediaSessionSnapshot? Snapshot { get; set; }

        /// <summary>Other lines of the step.</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>The standards marks.</summary>
        public List<string> Marks { get; } = new List<string>();

        /// <summary>
        /// The library's record of the description the step set, with its SDP as it was, for a trace. Internal, so
        /// the step's JSON leaves it out.
        /// </summary>
        internal SdpDescriptionRecord? Record { get; set; }
    }
}
