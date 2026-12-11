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
        {
            _transcript.Step(heading);

            var before = SdpGolden.Snapshot(Session);
            var ids = new SessionState.ObjectIds();
            var streamsBefore = SessionState.Capture(Session, ids);
            var changes = _remoteDescriptionChanges;
            var stateBefore = PeerConnection?.signalingState;

            var result = IsWebRtc
                ? PeerConnection.setRemoteDescription(new RTCSessionDescriptionInit
                {
                    type = type == SdpType.offer ? RTCSdpType.offer : RTCSdpType.answer,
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

            if (result == SetDescriptionResultEnum.OK)
            {
                SDP parsed = SDP.ParseSDPDescription(sdp);
                marks.AddRange(SdpGolden.CheckParsed(sdp, parsed));

                if (IsWebRtc)
                {
                    marks.AddRange(SdpGolden.CheckFingerprints(parsed));
                }

                if (type == SdpType.answer && IsWebRtc)
                {
                    if (stateBefore != RTCSignalingState.have_local_offer)
                    {
                        marks.Add($"S10 RFC 9429 section 5.6: an answer was accepted in {stateBefore}.");
                    }

                    if (_lastLocalOffer != null)
                    {
                        marks.AddRange(SdpGolden.CheckRemoteAnswer(_lastLocalOffer, parsed));
                    }
                }
            }
            else if (result == SetDescriptionResultEnum.WrongSdpTypeOfferAfterOffer)
            {
                marks.Add("S10 W3C WebRTC section 4.4.2: an offer in have-local-offer is refused rather than rolling back our offer first.");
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
        /// Creates our answer to the remote offer, applies it as our local description (WebRTC), and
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
                PeerConnection.setLocalDescription(init).Wait();
                answer = init.sdp;
                offer = PeerConnection.remoteDescription?.sdp;
            }
            else
            {
                answer = Session.CreateAnswer(null)?.ToString();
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
            marks.AddRange(_payloadTypes.Add(parsed));
            _transcript.Marks(marks);

            return answer;
        }

        /// <summary>
        /// Creates our offer, and applies it as our local description (WebRTC).
        /// </summary>
        public string Offer(string heading = "our offer")
        {
            _transcript.Step(heading);

            string offer;

            if (IsWebRtc)
            {
                var init = PeerConnection.createOffer();
                PeerConnection.setLocalDescription(init).Wait();
                offer = init.sdp;
            }
            else
            {
                offer = Session.CreateOffer(null)?.ToString();
            }

            _transcript.Sdp("sdp", offer);
            var previous = _lastLocal;
            _lastLocalOffer = SDP.ParseSDPDescription(offer);
            _transcript.Line(Origin(_lastLocalOffer));

            var marks = previous == null ? new List<string>() : SdpGolden.CheckReoffer(previous, _lastLocalOffer);
            marks.AddRange(_payloadTypes.Add(_lastLocalOffer));
            _transcript.Marks(marks);

            return offer;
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
