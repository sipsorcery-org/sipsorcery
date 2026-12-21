//-----------------------------------------------------------------------------
// Filename: SdpGoldenSession.cs
//
// Description: One session in a golden test: the CLI's SdpSessionRunner, which
// drives an RTPSession (SIP) or RTCPeerConnection (WebRTC) through an
// offer/answer sequence and writes the transcript, with the assertions the
// golden tests add. Each description set is checked to raise one
// OnDescriptionSet record that agrees with the call, and a remote description
// that fails to change none of the objects the session holds.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created.
// 21 Dec 2026  Aaron Clauson   The driver moved to the CLI as SdpSessionRunner, for sdp explain.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.SIP.App;
using Xunit;

#pragma warning disable SIPSORCERY002

namespace SIPSorcery.Net.UnitTests.Golden
{
    /// <summary>
    /// One session in a golden test. Each method of <see cref="SdpSessionRunner"/> is one step of the transcript.
    /// </summary>
    internal sealed class SdpGoldenSession : SdpSessionRunner
    {
        public SdpGoldenSession(string title, RTPSession session) : base(title, session)
        { }

        /// <summary>
        /// Sets the remote description, and fails if one that fails changed the objects the session holds (step 3 of
        /// the refactor plan).
        /// </summary>
        protected override SetDescriptionResultEnum SetRemote(string heading, SdpType type, RTCSdpType webRtcType, string sdp)
        {
            var ids = new SessionState.ObjectIds();
            var streamsBefore = SessionState.Capture(Session, ids);

            var result = base.SetRemote(heading, type, webRtcType, sdp);

            if (result != SetDescriptionResultEnum.OK)
            {
                AssertUnchanged(streamsBefore, SessionState.Capture(Session, ids), $"{heading} ({result})");
            }

            return result;
        }

        /// <summary>
        /// The one record a description set raised, checked against the call: its side, type and result, its
        /// snapshots against the session's before and after, its number, and for a peer connection that it
        /// came after the call's signalling state changes.
        /// </summary>
        protected override SdpDescriptionRecord TakeRecord(int recordsBefore, bool isLocal, RTCSdpType type, SetDescriptionResultEnum result,
            string what, string before, string after)
        {
            Assert.True(Records.Count == recordsBefore + 1, $"{what}: {Records.Count - recordsBefore} description records raised, not one.");

            var raised = Records[recordsBefore];
            var record = raised.Record;

            Assert.True(record.IsLocal == isLocal, $"{what}: the record is {(record.IsLocal ? "local" : "remote")}.");
            Assert.True(record.Type == type, $"{what}: the record's type is {record.Type}.");
            Assert.True(record.Result == result, $"{what}: the record's result is {record.Result}, the call's {result}.");
            Assert.True(record.Sequence == Records.Count, $"{what}: the record's number is {record.Sequence}, not {Records.Count}.");
            Assert.True(type == RTCSdpType.rollback ? record.Sdp == null : !string.IsNullOrEmpty(record.Sdp), $"{what}: the record's SDP is {record.Sdp ?? "null"}.");
            Assert.True(result == SetDescriptionResultEnum.OK || record.Media.Count == 0, $"{what}: a failure has decisions.");
            Assert.True(!isLocal || record.Media.Count == 0, $"{what}: a local description has decisions.");
            Assert.Equal(before, SdpTranscript.Snapshot(record.Before));
            Assert.Equal(after, SdpTranscript.Snapshot(record.After));

            if (PeerConnection != null)
            {
                // W3C WebRTC section 4.4.1.4: the record is raised last, after the change of signalling state.
                Assert.True(raised.SignallingChanges == SignallingChanges, $"{what}: a signalling state change was raised after the record.");
                Assert.True(raised.State == PeerConnection.signalingState, $"{what}: the record was raised in {raised.State}, not {PeerConnection.signalingState}.");
            }

            return base.TakeRecord(recordsBefore, isLocal, type, result, what, before, after);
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
        public void Verify(string name) => SdpGolden.AssertMatches(name, Transcript);
    }
}
