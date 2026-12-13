//-----------------------------------------------------------------------------
// Filename: SdpGoldenSession.cs
//
// Description: Drives an RTPSession (SIP) or RTCPeerConnection (WebRTC) through
// an offer/answer sequence for a golden test, writing each step to a transcript:
// the result of setting a remote description, whether the session raised its
// remote description event, the state it's left in, and each SDP we generate,
// with the standards checks of section 1.6 of docs/sdp-negotiation-refactor.md.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using SIPSorcery.SIP.App;
using Xunit;

namespace SIPSorcery.Net.UnitTests.Golden
{
    /// <summary>
    /// One session in a golden test. Each method is one step of the transcript.
    /// </summary>
    internal sealed class SdpGoldenSession : IDisposable
    {
        private readonly SdpGoldenTranscript _transcript;
        private readonly PayloadTypeTracker _payloadTypes = new PayloadTypeTracker();
        private int _remoteDescriptionChanges;
        private SDP _lastLocalOffer;
        private SDP _lastLocal;
        private SetDescriptionResultEnum? _lastRemoteOfferResult;

        public RTPSession Session { get; }

        private RTCPeerConnection PeerConnection => Session as RTCPeerConnection;

        private bool IsWebRtc => Session is RTCPeerConnection;

        public SdpGoldenSession(string title, RTPSession session)
        {
            Session = session;
            Session.OnRemoteDescriptionChanged += _ => _remoteDescriptionChanges++;
            _transcript = new SdpGoldenTranscript($"{title} ({(IsWebRtc ? "RTCPeerConnection" : "RTPSession")})");
            _transcript.Step("start");
            _transcript.Block(SdpGolden.Snapshot(Session));

            if (IsWebRtc && PeerConnection.signalingState != RTCSignalingState.stable)
            {
                _transcript.Marks(new[] { $"S10 W3C WebRTC section 4.4.1.1: signalingState starts {PeerConnection.signalingState}, not stable." });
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
            _transcript.Step(heading);
            bool isRollback = webRtcType == RTCSdpType.rollback;

            var before = SdpGolden.Snapshot(Session);
            var ids = new SessionState.ObjectIds();
            var streamsBefore = SessionState.Capture(Session, ids);
            var changes = _remoteDescriptionChanges;
            var stateBefore = PeerConnection?.signalingState;

            var result = IsWebRtc
                ? PeerConnection.setRemoteDescription(new RTCSessionDescriptionInit
                {
                    type = webRtcType,
                    sdp = sdp
                })
                : Session.SetRemoteDescription(type, SDP.ParseSDPDescription(sdp));

            // Step 3: a description that fails leaves the streams as they were, down to the objects they hold.
            if (result != SetDescriptionResultEnum.OK)
            {
                AssertUnchanged(streamsBefore, SessionState.Capture(Session, ids), $"{heading} ({result})");
            }

            var after = SdpGolden.Snapshot(Session);

            _transcript.Line($"result: {result}");
            _transcript.Line($"remote description event: {(_remoteDescriptionChanges > changes ? "raised" : "not raised")}");
            _transcript.Block(after);

            if (type == SdpType.offer)
            {
                _lastRemoteOfferResult = result;
            }

            var marks = new List<string>();
            if (type == SdpType.offer && IsStreamIncompatible(result))
            {
                var lines = SdpGolden.MediaLines(sdp);
                if (IsWebRtc || lines.Count(x => x.Length > 1 && x[1] != "0") > 1)
                {
                    marks.Add($"S3 RFC 3264 section 6, RFC 9429 section 5.3.1: a stream with no format in common fails the whole offer ({result}) rather than being rejected with port 0.");
                }
            }

            if (result == SetDescriptionResultEnum.OK && !isRollback)
            {
                SDP parsed = SDP.ParseSDPDescription(sdp);
                marks.AddRange(SdpGolden.CheckParsed(sdp, parsed));

                if (IsWebRtc)
                {
                    marks.AddRange(SdpGolden.CheckFingerprints(parsed));
                }

                if (type == SdpType.answer && IsWebRtc && _lastLocalOffer != null)
                {
                    marks.AddRange(SdpGolden.CheckRemoteAnswer(_lastLocalOffer, parsed));
                }
            }

            // Set exactly when IsWebRtc is.
            if (stateBefore is RTCSignalingState signalingStateBefore)
            {
                bool allowed = SdpGolden.IsRemoteAllowed(webRtcType, signalingStateBefore);
                bool refusedForState = result == SetDescriptionResultEnum.WrongSignalingState ||
                    result == SetDescriptionResultEnum.WrongSdpTypeOfferAfterOffer;

                if (result == SetDescriptionResultEnum.OK && !allowed)
                {
                    marks.Add($"S10 RFC 9429 section 5.6: a remote {webRtcType} was accepted in {signalingStateBefore}.");
                }
                else if (allowed && refusedForState && webRtcType == RTCSdpType.offer && signalingStateBefore == RTCSignalingState.have_local_offer)
                {
                    marks.Add("S10 W3C WebRTC section 4.4.2: an offer in have-local-offer is refused rather than rolling back our offer first.");
                }
                else if (allowed && refusedForState)
                {
                    marks.Add($"S10 RFC 9429 section 5.6: a remote {webRtcType} was refused in {signalingStateBefore}, where it's allowed.");
                }

                marks.AddRange(SdpGolden.CheckSignalling(PeerConnection));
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
            _transcript.Marks(marks);

            return result;
        }

        /// <summary>
        /// Creates our answer to the remote offer, sets it as our own (our local description, for WebRTC), and
        /// checks it against the offer.
        /// </summary>
        public string Answer(string heading = "our answer")
        {
            _transcript.Step(heading);

            if (_lastRemoteOfferResult != SetDescriptionResultEnum.OK)
            {
                _transcript.Line($"not answered: their offer was {(_lastRemoteOfferResult?.ToString() ?? "not set")}");
                return null;
            }

            string answer;
            SDP offer;

            if (IsWebRtc)
            {
                var init = PeerConnection.createAnswer();
                SetLocal(init);
                answer = init.sdp;
                offer = PeerConnection.remoteDescription?.sdp;
            }
            else
            {
                answer = SetSessionLocal(SdpType.answer, Session.CreateAnswer(null));
                offer = Session.RemoteDescription;
            }

            if (answer == null)
            {
                _transcript.Line("no answer");
                return null;
            }

            _transcript.Sdp("sdp", answer);

            var parsed = SDP.ParseSDPDescription(answer);
            _transcript.Line(Origin(parsed));
            var marks = offer == null ? new List<string>() : SdpGolden.CheckAnswer(offer, answer, IsWebRtc);
            marks.AddRange(SdpGolden.CheckH264PacketizationMode(parsed, "our answer"));
            marks.AddRange(_payloadTypes.Add(parsed));
            _transcript.Marks(marks);

            return answer;
        }

        /// <summary>
        /// Creates our offer, and sets it as our own (our local description, for WebRTC).
        /// </summary>
        public string Offer(string heading = "our offer")
        {
            _transcript.Step(heading);

            string offer;

            if (IsWebRtc)
            {
                var init = PeerConnection.createOffer();
                SetLocal(init);
                offer = init.sdp;
            }
            else
            {
                offer = SetSessionLocal(SdpType.offer, Session.CreateOffer(null));
            }

            _transcript.Sdp("sdp", offer);
            var previous = _lastLocal;
            _lastLocalOffer = SDP.ParseSDPDescription(offer);
            _transcript.Line(Origin(_lastLocalOffer));

            var marks = previous == null ? new List<string>() : SdpGolden.CheckReoffer(previous, _lastLocalOffer);
            marks.AddRange(SdpGolden.CheckH264PacketizationMode(_lastLocalOffer, "our offer"));
            marks.AddRange(_payloadTypes.Add(_lastLocalOffer));
            _transcript.Marks(marks);

            return offer;
        }

        /// <summary>
        /// Sets our offer or answer as the local description (WebRTC): a failure, and anything that breaks the
        /// W3C rules for the descriptions, goes in the transcript.
        /// </summary>
        /// <summary>
        /// Sets an offer or answer the SIP session created as its own, noting a failure, and returns its SDP.
        /// </summary>
        private string SetSessionLocal(SdpType type, SDP sdp)
        {
            if (sdp == null)
            {
                return null;
            }

            var result = Session.SetLocalDescription(type, sdp);
            if (result != SetDescriptionResultEnum.OK)
            {
                _transcript.Line($"local description: {result}");
            }

            return sdp.ToString();
        }

        private void SetLocal(RTCSessionDescriptionInit init)
        {
            var result = PeerConnection.setLocalDescription(init).Result;
            if (result != SetDescriptionResultEnum.OK)
            {
                _transcript.Line($"local description: {result}");
            }

            _transcript.Line($"signalling state: {PeerConnection.signalingState}");
            _transcript.Marks(SdpGolden.CheckSignalling(PeerConnection));
        }

        /// <summary>
        /// Rolls our outstanding offer back (WebRTC). For a rollback that fails, marks any change it left (S1).
        /// </summary>
        public SetDescriptionResultEnum LocalRollback(string heading = "our rollback")
        {
            _transcript.Step(heading);

            var before = SdpGolden.Snapshot(Session);
            var result = PeerConnection.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }).Result;
            var after = SdpGolden.Snapshot(Session);

            _transcript.Line($"result: {result}");
            _transcript.Block(after);

            var marks = SdpGolden.CheckSignalling(PeerConnection);
            if (result != SetDescriptionResultEnum.OK)
            {
                var diff = SnapshotDiff.Changes(before, after);
                if (diff.Count > 0)
                {
                    marks.Add("S1 RFC 9429 section 5.9: the rollback failed and changed the session:\n" + string.Join("\n", diff));
                }
            }
            _transcript.Marks(marks);

            return result;
        }

        private static bool IsStreamIncompatible(SetDescriptionResultEnum result)
            => result == SetDescriptionResultEnum.AudioIncompatible ||
               result == SetDescriptionResultEnum.VideoIncompatible ||
               result == SetDescriptionResultEnum.TextIncompatible;

        /// <summary>
        /// How the o= line moved on from our last SDP: RFC 3264 section 8 keeps the session ID and puts
        /// the version up by one for a changed SDP.
        /// </summary>
        private string Origin(SDP sdp)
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
            return text;
        }

        /// <summary>
        /// Adds a line of explanation to the transcript, e.g. what a step stands for.
        /// </summary>
        public void Note(string text) => _transcript.Line(text);

        /// <summary>
        /// Records the session's state as it is now.
        /// </summary>
        public void State(string heading)
        {
            _transcript.Step(heading);
            _transcript.Block(SdpGolden.Snapshot(Session));
        }

        /// <summary>
        /// Fails if a remote description that failed changed the session's streams (S1, RFC 3261 section
        /// 14.1, RFC 9429 section 5.9).
        /// </summary>
        public static void AssertUnchanged(string before, string after, string what)
        {
            Assert.True(before == after,
                $"The remote description {what} failed and changed the session.\nBefore:\n{before}\nAfter:\n{after}");
        }

        /// <summary>
        /// Checks the transcript against Expected/{name}.txt.
        /// </summary>
        public void Verify(string name) => SdpGolden.AssertMatches(name, _transcript.ToString());

        public void Dispose()
        {
            if (IsWebRtc)
            {
                PeerConnection.close();
            }
            else
            {
                Session.Close("golden test done");
            }
        }
    }
}
