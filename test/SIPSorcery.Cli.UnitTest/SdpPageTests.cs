//-----------------------------------------------------------------------------
// Filename: SdpPageTests.cs
//
// Description: Runs the SDP inspector page's JavaScript tests (SdpPage/*.test.mjs)
// with Node, where it's installed: the SDP diff shared with the softphone, and
// the page's model of a trace. They test the files the CLI embeds and serves,
// with traces "sdp explain" writes here first. Where Node isn't on the path the
// test passes with nothing run, and says so in its output.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 3.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.ComponentModel;
using System.Diagnostics;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Golden;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class SdpPageTests
{
    private static readonly DateTime _at = new DateTime(2026, 12, 21, 9, 30, 0, DateTimeKind.Utc);

    private readonly ITestOutputHelper _output;

    public SdpPageTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static string Trace(string profile, bool weOffer, params (string Name, string Sdp)[] sdps)
    {
        var p = SdpProfile.Load(profile);
        var inputs = sdps.Select(x => new SdpInput(x.Name, x.Sdp)).ToArray();
        return SdpTraceWriter.ForExplanation(p, inputs, SdpExplainCommand.Explain(p, inputs, weOffer), redact: true, _at);
    }

    [Fact]
    public void ThePagesJavaScriptPassesItsTests()
    {
        var folder = Directory.CreateTempSubdirectory("sdp-page-");
        try
        {
            foreach (var file in new[] { "model.js", "sdpdiff.js", "peerreport.js" })
            {
                File.WriteAllBytes(Path.Combine(folder.FullName, file), SdpViewServer.ReadPageFile(file)!);
            }
            foreach (var test in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "SdpPage"), "*.test.mjs"))
            {
                File.Copy(test, Path.Combine(folder.FullName, Path.GetFileName(test)));
            }

            File.WriteAllText(Path.Combine(folder.FullName, "asterisk.jsonl"), Trace("sip-av", false,
                ("seq #1", SdpCorpus.AsteriskOffer), ("seq #2", SdpCorpus.AsteriskHoldOffer), ("seq #3", SdpCorpus.AsteriskResumeOffer)));
            File.WriteAllText(Path.Combine(folder.FullName, "weoffer.jsonl"), Trace("webrtc-av", true, ("answer.sdp", SdpCorpus.ChromeAnswer)));
            File.WriteAllText(Path.Combine(folder.FullName, "safari.jsonl"), Trace("webrtc-av-data", false, ("safari.sdp", SdpCorpus.SafariOffer)));
            File.WriteAllText(Path.Combine(folder.FullName, "nocodec.jsonl"), Trace("sip-av", false, ("nocodec.sdp", SdpCorpus.AudioOfferNoCommonCodec)));

            var start = new ProcessStartInfo("node", "--test --test-reporter=spec")
            {
                WorkingDirectory = folder.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };

            Process? node;
            try
            {
                node = Process.Start(start);
            }
            catch (Win32Exception)
            {
                _output.WriteLine("Node isn't on the path: the page's JavaScript tests weren't run.");
                return;
            }

            using (node)
            {
                var stdout = node!.StandardOutput.ReadToEndAsync();
                var stderr = node.StandardError.ReadToEndAsync();
                Assert.True(node.WaitForExit(TimeSpan.FromMinutes(2)), "Node took more than two minutes.");
                _output.WriteLine(stdout.Result);
                _output.WriteLine(stderr.Result);
                Assert.True(node.ExitCode == 0, $"The page's JavaScript tests failed:\n{stdout.Result}\n{stderr.Result}");
                Assert.Matches(@"\bpass [1-9]", stdout.Result);
                Assert.Matches(@"\bfail 0\b", stdout.Result);
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
