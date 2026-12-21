//-----------------------------------------------------------------------------
// Filename: SdpGolden.cs
//
// Description: The comparison of a golden test's transcript with the expected
// one on disk. The transcript itself, its standards checks and the driver that
// takes a session through a sequence are the CLI's, for sdp explain, and the
// tests compile them from src/SIPSorcery.Cli/Commands/sdp/Shared (SdpTranscript,
// SdpChecks, SdpSessionRunner).
//
// The expected transcripts are in Expected/, one per test. They pin today's
// behaviour, including what's wrong with it: each standards conflict is marked
// with its number from section 1.6 of docs/sdp-negotiation-refactor.md and the
// clause, so the change that fixes one updates its transcript on purpose. A
// conflict in the far end's SDP is marked "theirs".
//
// To write the transcripts from the current code (a new test, or a deliberate
// change), set SIPSORCERY_UPDATE_SDP_GOLDEN=1 and run the tests; then review the
// diff of Expected/ like any other change. Build again before running without
// it: the tests read the copies in the output folder.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created.
// 21 Dec 2026  Aaron Clauson   The transcript and checks moved to the CLI, for sdp explain.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace SIPSorcery.Net.UnitTests.Golden
{
    /// <summary>
    /// Compares a transcript with its expected file.
    /// </summary>
    internal static class SdpGolden
    {
        public const string UPDATE_ENVIRONMENT_VARIABLE = "SIPSORCERY_UPDATE_SDP_GOLDEN";

        private const string EXPECTED_FOLDER = "Expected";

        /// <summary>
        /// Checks a transcript against Expected/{name}.txt. With the update environment variable
        /// set, writes it there instead (in the source tree, beside this file).
        /// </summary>
        public static void AssertMatches(string name, string actual)
        {
            actual = actual.Replace("\r\n", "\n");

            if (Environment.GetEnvironmentVariable(UPDATE_ENVIRONMENT_VARIABLE) == "1")
            {
                var sourcePath = Path.Combine(GetSourceFolder(), EXPECTED_FOLDER, name + ".txt");
                Directory.CreateDirectory(Path.GetDirectoryName(sourcePath));
                File.WriteAllText(sourcePath, actual, new UTF8Encoding(false));
                return;
            }

            var path = Path.Combine(AppContext.BaseDirectory, "net", "SDP", "Golden", EXPECTED_FOLDER, name + ".txt");
            Assert.True(File.Exists(path),
                $"No expected transcript {path}. Set {UPDATE_ENVIRONMENT_VARIABLE}=1 to write it. This run gave:\n{actual}");

            var expected = File.ReadAllText(path).Replace("\r\n", "\n");
            Assert.Equal(expected, actual);
        }

        private static string GetSourceFolder([CallerFilePath] string thisFile = null)
            => Path.GetDirectoryName(thisFile);
    }
}
