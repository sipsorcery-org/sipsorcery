//-----------------------------------------------------------------------------
// Filename: SdpExplainTests.cs
//
// Description: Tests for "sipsorcery sdp explain" and "sdp profiles". Each SDP
// of the negotiation golden tests' corpus, explained with the preset that is
// the golden test's session, gives the golden transcript (all but its title),
// and its JSON has the transcript's steps, results and marks. A sequence of
// re-offers, and our offer with their answer, give the golden sequences' steps.
// Then the splitting of the input, the profiles, the exit codes, and a far
// end's re-offer checked as ours is.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 2.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Text.Json;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Golden;
using SIPSorcery.Net.UnitTests.Helpers;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class SdpExplainTests
{
    private static readonly string _expectedFolder = Path.Combine(AppContext.BaseDirectory, "Sdp", "Expected");

    /// <summary>
    /// The SIP corpus of RTPSessionSdpGoldenUnitTest.Offers: the transcript, the SDP, and the preset that is the
    /// golden test's session.
    /// </summary>
    public static IEnumerable<object[]> SipOffers()
    {
        yield return new object[] { "Sip.AsteriskOffer", SdpCorpus.AsteriskOffer, "sip-av" };
        yield return new object[] { "Sip.FreeSwitchOffer", SdpCorpus.FreeSwitchOffer, "sip-av" };
        yield return new object[] { "Sip.PjsipSavpOffer", SdpCorpus.PjsipSavpOffer, "sip-audio-sdes" };
        yield return new object[] { "Sip.PjsipSavpOfferToPlainSession", SdpCorpus.PjsipSavpOffer, "sip-av" };
        yield return new object[] { "Sip.PjsipOptionalSrtpOffer", SdpCorpus.PjsipOptionalSrtpOffer, "sip-audio-sdes-optional" };
        yield return new object[] { "Sip.PjsipOptionalSrtpOfferToPlainSession", SdpCorpus.PjsipOptionalSrtpOffer, "sip-av" };
        yield return new object[] { "Sip.LinphoneTextOffer", SdpCorpus.LinphoneTextOffer, "sip-av-text" };
        yield return new object[] { "Sip.LinphoneTextOfferToSessionWithoutText", SdpCorpus.LinphoneTextOffer, "sip-av" };
        yield return new object[] { "Sip.T38Offer", SdpCorpus.T38ReOffer, "sip-av" };
        yield return new object[] { "Sip.TwoAudioLinesOffer", SdpCorpus.TwoAudioLinesOffer, "sip-av" };
        yield return new object[] { "Sip.AudioOfferNoCommonCodec", SdpCorpus.AudioOfferNoCommonCodec, "sip-av" };
        yield return new object[] { "Sip.AudioOnlyOfferPcmu", SdpFixtures.AudioOnlyOfferPcmu, "sip-av" };
        yield return new object[] { "Sip.AudioOfferPcmuWithDtmf", SdpFixtures.AudioOfferPcmuWithDtmf, "sip-av" };
        yield return new object[] { "Sip.VideoOnlyOfferVp8", SdpFixtures.VideoOnlyOfferVp8, "sip-av" };
        yield return new object[] { "Sip.AudioVideoOfferAudioFirst", SdpFixtures.AudioVideoOfferAudioFirst, "sip-av" };
        yield return new object[] { "Sip.AudioVideoOfferVideoFirst", SdpFixtures.AudioVideoOfferVideoFirst, "sip-av" };
        yield return new object[] { "Sip.AudioOfferSendOnly", SdpFixtures.AudioOfferSendOnly, "sip-av" };
        yield return new object[] { "Sip.AudioOfferRecvOnly", SdpFixtures.AudioOfferRecvOnly, "sip-av" };
        yield return new object[] { "Sip.AudioOfferInactive", SdpFixtures.AudioOfferInactive, "sip-av" };
        yield return new object[] { "Sip.AudioOfferHoldNullConnectionAddress", SdpFixtures.AudioOfferHoldNullConnectionAddress, "sip-av" };
        yield return new object[] { "Sip.AudioOfferWithSdesCrypto", SdpFixtures.AudioOfferWithSdesCrypto, "sip-audio-sdes" };
        yield return new object[] { "Sip.ReInviteRejectsVideoPortZero", SdpFixtures.ReInviteRejectsVideoPortZero, "sip-av" };
        yield return new object[] { "Sip.NotSdp", "this is not an SDP", "sip-av" };
        yield return new object[] { "Sip.SoftphoneOpusOffer", SdpCorpus.SoftphoneOpusOffer, "sip-opus" };
        yield return new object[] { "Sip.FreeSwitchOfferToOpusSession", SdpCorpus.FreeSwitchOffer, "sip-opus" };
        yield return new object[] { "Sip.LinphoneTextOfferToOpusSession", SdpCorpus.LinphoneTextOffer, "sip-opus" };
        yield return new object[] { "Sip.SipPhoneH264Offer", SdpCorpus.SipPhoneH264Offer, "sip-av" };
        yield return new object[] { "Sip.SipPhoneH264SingleNalOffer", SdpCorpus.SipPhoneH264SingleNalOffer, "sip-av" };
        yield return new object[] { "Sip.SipPhoneH264SingleNalOfferToAudioSession", SdpCorpus.SipPhoneH264SingleNalOffer, "sip-audio" };
        yield return new object[] { "Sip.SipPhoneH264OfferToBareH264Session", SdpCorpus.SipPhoneH264Offer, "sip-av-bare-h264" };
    }

    /// <summary>
    /// The WebRTC corpus of RTCPeerConnectionSdpGoldenUnitTest.Offers.
    /// </summary>
    public static IEnumerable<object[]> WebRtcOffers()
    {
        yield return new object[] { "WebRtc.ChromeOffer", SdpCorpus.ChromeOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.FirefoxOffer", SdpCorpus.FirefoxOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.SafariOffer", SdpCorpus.SafariOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.SafariOfferWithDataChannel", SdpCorpus.SafariOffer, "webrtc-av-data" };
        yield return new object[] { "WebRtc.TwoVideoSectionsOffer", SdpCorpus.TwoVideoSectionsOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.AudioTextOffer", SdpCorpus.WebRtcAudioTextOffer, "webrtc-audio-text" };
        yield return new object[] { "WebRtc.AudioTextOfferToSessionWithoutText", SdpCorpus.WebRtcAudioTextOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.DcmapOffer", SdpCorpus.WebRtcDcmapOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.UnsupportedDataChannelOffer", SdpCorpus.WebRtcUnsupportedDataChannelOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.Issue1789AudioVideo", SdpCorpus.Issue1789AudioVideo, "webrtc-av" };
        yield return new object[] { "WebRtc.Issue1789UnknownKind", SdpCorpus.Issue1789UnknownKind, "webrtc-av" };
        yield return new object[] { "WebRtc.Issue1789BadPort", SdpCorpus.Issue1789BadPort, "webrtc-av" };
        yield return new object[] { "WebRtc.Issue1789TwoDataChannels", SdpCorpus.Issue1789TwoDataChannels, "webrtc-av" };
        yield return new object[] { "WebRtc.Issue1789NoMid", SdpCorpus.Issue1789NoMid, "webrtc-av" };
        yield return new object[] { "WebRtc.WebRtcAudioOfferOpus", SdpFixtures.WebRtcAudioOfferOpus, "webrtc-av" };
        yield return new object[] { "WebRtc.WebRtcAudioVideoOfferBundled", SdpFixtures.WebRtcAudioVideoOfferBundled, "webrtc-av" };
        yield return new object[] { "WebRtc.FirefoxAudioOnlyWebRtcOffer", SdpFixtures.FirefoxAudioOnlyWebRtcOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.LargeWebRtcOffer", SdpFixtures.LargeWebRtcOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.ChromeAudioVideoWebRtcOfferBadFingerprint", SdpFixtures.ChromeAudioVideoWebRtcOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.NotSdp", "this is not an SDP", "webrtc-av" };
        yield return new object[] { "WebRtc.ChromeOfferToOpusSession", SdpCorpus.ChromeOffer, "webrtc-opus" };
        yield return new object[] { "WebRtc.FirefoxAudioOnlyOfferToOpusSession", SdpFixtures.FirefoxAudioOnlyWebRtcOffer, "webrtc-opus" };
        yield return new object[] { "WebRtc.ChromeOfferToVideoLevelsSession", SdpCorpus.ChromeOffer, "webrtc-video-levels" };
        yield return new object[] { "WebRtc.FirefoxOfferToVideoLevelsSession", SdpCorpus.FirefoxOffer, "webrtc-video-levels" };
        yield return new object[] { "WebRtc.SafariOfferToVideoLevelsSession", SdpCorpus.SafariOffer, "webrtc-video-levels" };
        yield return new object[] { "WebRtc.ChromeVideoCodecsOffer", SdpCorpus.ChromeVideoCodecsOffer, "webrtc-av" };
        yield return new object[] { "WebRtc.ChromeVideoCodecsOfferToVideoLevelsSession", SdpCorpus.ChromeVideoCodecsOffer, "webrtc-video-levels" };
        yield return new object[] { "WebRtc.ChromeVideoCodecsOfferToExampleVideoSession", SdpCorpus.ChromeVideoCodecsOffer, "webrtc-example-video" };
        yield return new object[] { "WebRtc.FirefoxOfferToExampleVideoSession", SdpCorpus.FirefoxOffer, "webrtc-example-video" };
        yield return new object[] { "WebRtc.SafariOfferToExampleVideoSession", SdpCorpus.SafariOffer, "webrtc-example-video" };
        yield return new object[] { "WebRtc.ChromeVideoCodecsOfferToOpusSession", SdpCorpus.ChromeVideoCodecsOffer, "webrtc-opus" };
    }

    /// <summary>
    /// Each SDP of the corpus, explained with the golden test's session, gives the golden transcript, all but the
    /// title. The SDP goes through the input's splitting, which must leave it as it is.
    /// </summary>
    [Theory]
    [MemberData(nameof(SipOffers))]
    [MemberData(nameof(WebRtcOffers))]
    public void TheCorpusGivesTheGoldenTranscripts(string transcript, string sdp, string profile)
    {
        var sdps = SdpExplainCommand.SplitSdps(sdp, out var leftOut);
        Assert.Equal(sdp.Trim(), Assert.Single(sdps));
        Assert.Equal(0, leftOut);

        var explanation = SdpExplainCommand.Explain(SdpProfile.Load(profile), new[] { new SdpInput("offer.sdp", sdps[0]) }, weOffer: false);

        Assert.Equal(WithoutTitle(Expected(transcript)), WithoutTitle(explanation.Transcript));
    }

    /// <summary>
    /// Every golden test that offers one SDP of the corpus is in the lists above.
    /// </summary>
    [Fact]
    public void EveryCorpusTranscriptIsExplained()
    {
        var explained = SipOffers().Concat(WebRtcOffers()).Select(x => (string)x[0]).ToHashSet();
        var corpus = Directory.GetFiles(_expectedFolder, "*.txt")
            .Select(x => Path.GetFileNameWithoutExtension(x))
            .Where(x => (x.StartsWith("Sip.", StringComparison.Ordinal) || x.StartsWith("WebRtc.", StringComparison.Ordinal)) &&
                !x.Contains(".Sequence.", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(corpus);
        Assert.Empty(corpus.Where(x => !explained.Contains(x)));
    }

    /// <summary>
    /// The JSON has the transcript's steps, each with its result and marks, and the exit code says whether every
    /// description was accepted with no mark.
    /// </summary>
    [Theory]
    [MemberData(nameof(SipOffers))]
    [MemberData(nameof(WebRtcOffers))]
    public void TheJsonHasTheTranscriptsStepsAndMarks(string transcript, string sdp, string profile)
    {
        var stdout = new StringWriter();
        int exitCode = SdpExplainCommand.Run(Array.Empty<string>(), profile, weOffer: false, asJson: true, new StringReader(sdp), stdout, TextWriter.Null);

        using var json = JsonDocument.Parse(stdout.ToString());
        var root = json.RootElement;
        var steps = root.GetProperty("steps").EnumerateArray().ToList();
        var expected = Steps(Expected(transcript));

        Assert.Equal(profile, root.GetProperty("profile").GetString());
        Assert.Equal(expected.Select(x => x.Heading), steps.Select(x => x.GetProperty("heading").GetString()));

        for (int i = 0; i < steps.Count; i++)
        {
            Assert.Equal(expected[i].Marks, steps[i].GetProperty("marks").EnumerateArray().Select(x => x.GetString()!));

            if (expected[i].Result != null)
            {
                Assert.Equal(expected[i].Result, steps[i].GetProperty("result").GetString());
            }
        }

        int conflicts = expected.Sum(x => x.Marks.Count);
        bool accepted = root.GetProperty("accepted").GetBoolean();
        Assert.Equal(conflicts, root.GetProperty("conflicts").GetInt32());
        Assert.Equal(accepted && conflicts == 0 ? 0 : 1, exitCode);
        var answer = steps.FirstOrDefault(x => x.GetProperty("action").GetString() == "answer");
        Assert.Equal(expected.All(x => x.Result == null || x.Result == "OK") && answer.ValueKind == JsonValueKind.Object &&
            answer.TryGetProperty("sdp", out _) && answer.GetProperty("result").GetString() == "OK", accepted);
    }

    /// <summary>
    /// Three offers in one paste are an offer and two re-offers, each answered: the golden sequence's steps.
    /// </summary>
    [Fact]
    public void OneTextOfThreeOffersGivesTheGoldenSequence()
    {
        var text = string.Join("\n\n", SdpCorpus.AsteriskOffer, SdpCorpus.AsteriskHoldOffer, SdpCorpus.AsteriskResumeOffer);
        var inputs = SdpExplainCommand.ReadInputs(new[] { "-" }, new StringReader(text), TextWriter.Null);

        var explanation = SdpExplainCommand.Explain(SdpProfile.Load("sip-av"), inputs, weOffer: false);

        Assert.Equal(new[] { "start", "their offer (stdin #1)", "our answer", "their re-offer (stdin #2)", "our answer", "their re-offer (stdin #3)", "our answer" },
            explanation.Steps.Select(x => x.Heading));
        Assert.Equal(WithoutHeadings(Expected("Sip.Sequence.AsteriskHoldAndResume")), WithoutHeadings(explanation.Transcript));
        Assert.Equal(new[] { "stdin #1", "stdin #2", "stdin #3" }, explanation.Steps.Where(x => x.Action == "remote").Select(x => x.Source));
    }

    /// <summary>
    /// With --we-offer, our offer and their answer to it: the start of the golden sequence that does the same.
    /// </summary>
    [Fact]
    public void WeOfferAndTheyAnswer()
    {
        var explanation = SdpExplainCommand.Explain(SdpProfile.Load("webrtc-av"), new[] { new SdpInput("answer.sdp", SdpCorpus.ChromeAnswer) }, weOffer: true);

        var golden = Expected("WebRtc.Sequence.OurOfferChromeAnswers");
        var ourOfferAndTheirAnswer = golden.Substring(0, golden.IndexOf("\n\n## our re-offer", StringComparison.Ordinal) + 1);

        Assert.Equal(WithoutTitle(ourOfferAndTheirAnswer), WithoutTitle(explanation.Transcript));
        Assert.True(explanation.Accepted);
    }

    /// <summary>
    /// The far end's re-offer is checked as ours is: one that drops a stream is marked theirs (RFC 3264 section 8).
    /// </summary>
    [Fact]
    public void TheirReofferIsCheckedAsOursIs()
    {
        var inputs = new[]
        {
            new SdpInput("audio-video.sdp", SdpFixtures.AudioVideoOfferAudioFirst),
            new SdpInput("audio.sdp", SdpCorpus.AsteriskOffer),
        };

        var explanation = SdpExplainCommand.Explain(SdpProfile.Load("sip-av"), inputs, weOffer: false);
        var reoffer = explanation.Steps.Single(x => x.Source == "audio.sdp");

        Assert.Contains("theirs RFC 3264 section 8: their offer has 1 m= lines, their last SDP 2; deleted streams MUST NOT be removed.", reoffer.Marks);
        Assert.Equal(1, explanation.ExitCode);
    }

    /// <summary>
    /// A text is split at each v=0 line: what's before the first is left out and counted, each SDP keeps its line
    /// endings, and the blank lines between them go.
    /// </summary>
    [Fact]
    public void ATextIsSplitAtEachSdp()
    {
        var text = "INVITE sip:1000@192.0.2.5 SIP/2.0\r\nContent-Type: application/sdp\r\n\r\n" +
            "v=0\r\no=- 1 1 IN IP4 192.0.2.1\r\ns=-\r\n\r\n\r\n" +
            "v=0\r\no=- 1 2 IN IP4 192.0.2.1\r\ns=-\r\n";

        var sdps = SdpExplainCommand.SplitSdps(text, out var leftOut);

        Assert.Equal(2, leftOut);
        Assert.Equal(new[] { "v=0\r\no=- 1 1 IN IP4 192.0.2.1\r\ns=-", "v=0\r\no=- 1 2 IN IP4 192.0.2.1\r\ns=-" }, sdps);
        Assert.Equal(new[] { "not an SDP" }, SdpExplainCommand.SplitSdps("\n not an SDP \n", out _));
        Assert.Empty(SdpExplainCommand.SplitSdps(" \r\n", out _));
    }

    /// <summary>
    /// Without --profile the SDP picks one: DTLS for WebRTC, else SIP, and the choice is noted on stderr.
    /// </summary>
    [Theory]
    [InlineData("chrome", "webrtc-av")]
    [InlineData("asterisk", "sip-av")]
    public void TheSdpPicksTheProfile(string sdp, string profile)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        SdpExplainCommand.Run(Array.Empty<string>(), null, false, true, new StringReader(sdp == "chrome" ? SdpCorpus.ChromeOffer : SdpCorpus.AsteriskOffer), stdout, stderr);

        using var json = JsonDocument.Parse(stdout.ToString());
        Assert.Equal(profile, json.RootElement.GetProperty("profile").GetString());
        Assert.Contains($"No --profile: using {profile}", stderr.ToString());
    }

    /// <summary>
    /// 0 for every description accepted with no mark, 1 for one refused, 2 for no SDP, no file or no such profile.
    /// </summary>
    [Fact]
    public void TheExitCodeSaysWhatCameOfIt()
    {
        Assert.Equal(Common.ExitCodes.Ok, Run(SdpCorpus.AsteriskOffer, "sip-av"));
        Assert.Equal(Common.ExitCodes.Failed, Run(SdpCorpus.AudioOfferNoCommonCodec, "sip-av"));
        Assert.Equal(Common.ExitCodes.Failed, Run("this is not an SDP", "sip-av"));
        Assert.Equal(Common.ExitCodes.InvalidArgument, Run(SdpCorpus.AsteriskOffer, "no-such-profile"));
        Assert.Equal(Common.ExitCodes.InvalidArgument, Run("", "sip-av"));
        Assert.Equal(Common.ExitCodes.InvalidArgument,
            SdpExplainCommand.Run(Array.Empty<string>(), "sip-av", false, false, null, TextWriter.Null, TextWriter.Null));
        Assert.Equal(Common.ExitCodes.InvalidArgument,
            SdpExplainCommand.Run(new[] { Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".sdp") }, "sip-av", false, false, null, TextWriter.Null, TextWriter.Null));

        static int Run(string sdp, string profile)
            => SdpExplainCommand.Run(Array.Empty<string>(), profile, false, false, new StringReader(sdp), TextWriter.Null, TextWriter.Null);
    }

    /// <summary>
    /// Each preset reads back from its own JSON as it was, and the two that aren't golden sessions answer.
    /// </summary>
    [Fact]
    public void PresetsReadBackFromTheirJson()
    {
        foreach (var preset in SdpProfile.Presets)
        {
            var json = preset.ToJson();
            Assert.Equal(json, SdpProfile.Parse(json).ToJson());
        }

        Assert.True(SdpExplainCommand.Explain(SdpProfile.Load("webrtc-audio"), new[] { new SdpInput("chrome", SdpCorpus.ChromeOffer) }, false).Accepted);
        Assert.True(SdpExplainCommand.Explain(SdpProfile.Load("webrtc-data"), new[] { new SdpInput("safari", SdpCorpus.SafariOffer) }, false).Accepted);
    }

    /// <summary>
    /// A profile file is read with its name from the file's, and builds the session it describes.
    /// </summary>
    [Fact]
    public void AProfileFileBuildsItsSession()
    {
        var path = Path.Combine(Path.GetTempPath(), $"sdp-profile-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            {
              // A SIP phone with PCMA only, that only listens.
              "session": "sip",
              "tracks": [ { "kind": "audio", "direction": "recvonly", "formats": [ "8 PCMA/8000" ] } ],
            }
            """);

        try
        {
            var profile = SdpProfile.Load(path);
            var explanation = SdpExplainCommand.Explain(profile, new[] { new SdpInput("asterisk", SdpCorpus.AsteriskOffer) }, false);
            var answer = explanation.Steps.Single(x => x.Action == "answer").Sdp!;

            Assert.Equal(Path.GetFileNameWithoutExtension(path), profile.Name);
            Assert.Contains("m=audio <PORT> RTP/AVP 8 101", answer);
            Assert.Contains("a=recvonly", answer);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("""{ "session": "h323", "tracks": [ { "formats": [ "0 PCMU/8000" ] } ] }""", "it's sip or webrtc")]
    [InlineData("""{ "session": "webrtc", "sdes": "required", "tracks": [ { "formats": [ "0 PCMU/8000" ] } ] }""", "are for a sip session")]
    [InlineData("""{ "dataChannel": true, "tracks": [ { "formats": [ "0 PCMU/8000" ] } ] }""", "are for a webrtc session")]
    [InlineData("""{ "sdes": "maybe", "tracks": [ { "formats": [ "0 PCMU/8000" ] } ] }""", "sdes is \"maybe\"")]
    [InlineData("""{ "tracks": [ { "formats": [ "PCMU" ] } ] }""", "The format \"PCMU\" isn't")]
    [InlineData("""{ "tracks": [ { "formats": [ "200 PCMU/8000" ] } ] }""", "The format \"200 PCMU/8000\" isn't")]
    [InlineData("""{ "tracks": [ { "kind": "image", "formats": [ "0 PCMU/8000" ] } ] }""", "kind is \"image\"")]
    [InlineData("""{ "tracks": [ { "direction": "both", "formats": [ "0 PCMU/8000" ] } ] }""", "direction is \"both\"")]
    [InlineData("""{ "tracks": [ { "kind": "video" } ] }""", "The video track has no formats.")]
    [InlineData("""{ "tracks": [] }""", "no tracks and no data channel")]
    [InlineData("""{ "tracks": [ { "format": [ "0 PCMU/8000" ] } ] }""", "Couldn't read")]
    public void ABadProfileSaysWhatsWrong(string json, string message)
    {
        var excp = Assert.Throws<SdpProfileException>(() => SdpProfile.Parse(json));

        Assert.Contains(message, excp.Message);
    }

    [Fact]
    public void ProfilesListsAndPrintsThePresets()
    {
        var list = new StringWriter();
        var one = new StringWriter();

        Assert.Equal(Common.ExitCodes.Ok, SdpProfilesCommand.Run(null, false, list, TextWriter.Null));
        Assert.Equal(Common.ExitCodes.Ok, SdpProfilesCommand.Run("sip-audio-sdes", false, one, TextWriter.Null));
        Assert.Equal(Common.ExitCodes.InvalidArgument, SdpProfilesCommand.Run("no-such-profile", false, TextWriter.Null, TextWriter.Null));

        Assert.All(SdpProfile.Presets, x => Assert.Contains(x.Name!, list.ToString()));
        Assert.Equal("required", SdpProfile.Parse(one.ToString()).Sdes);
    }

    private static string Expected(string name) => File.ReadAllText(Path.Combine(_expectedFolder, name + ".txt")).Replace("\r\n", "\n");

    private static string WithoutTitle(string transcript) => transcript.Substring(transcript.IndexOf('\n') + 1);

    private static string WithoutHeadings(string transcript)
        => string.Join("\n", WithoutTitle(transcript).Split('\n').Select(x => x.StartsWith("## ", StringComparison.Ordinal) ? "##" : x));

    /// <summary>
    /// A transcript's steps: each heading, the result line of a remote step, and the marks, a mark of a failure that
    /// changed the session going on over its "was" and "now" lines.
    /// </summary>
    private static List<TranscriptStep> Steps(string transcript)
    {
        var steps = new List<TranscriptStep>();
        string? mark = null;

        foreach (var line in transcript.Split('\n'))
        {
            if (mark != null && (line.StartsWith("  was: ", StringComparison.Ordinal) || line.StartsWith("  now: ", StringComparison.Ordinal)))
            {
                mark += "\n" + line;
                continue;
            }

            if (mark != null)
            {
                steps[^1].Marks.Add(mark);
                mark = null;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                steps.Add(new TranscriptStep(line.Substring(3)));
            }
            else if (line.StartsWith("result: ", StringComparison.Ordinal))
            {
                steps[^1].Result = line.Substring("result: ".Length);
            }
            else if (line.StartsWith("standards: ", StringComparison.Ordinal) && line != "standards: no conflict found")
            {
                mark = line.Substring("standards: ".Length);
            }
        }

        if (mark != null)
        {
            steps[^1].Marks.Add(mark);
        }

        return steps;
    }

    private sealed class TranscriptStep(string heading)
    {
        public string Heading { get; } = heading;

        public string? Result { get; set; }

        public List<string> Marks { get; } = new();
    }
}
