//-----------------------------------------------------------------------------
// Filename: SdpNegotiatorShadowSetup.cs
//
// Description: Turns on shadow mode for the SDP negotiator in the test projects
// (step 2 of docs/sdp-negotiation-refactor.md): every SetRemoteDescription a test
// makes also runs SdpNegotiator and compares the two. The golden tests fail on a
// disagreement. Set SIPSORCERY_SDP_SHADOW_LOG to a file path to have every
// disagreement in a run written to it, with the test it came from.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using SIPSorcery.Net;

namespace SIPSorcery.UnitTests
{
    internal static class SdpNegotiatorShadowSetup
    {
        private static readonly object _logLock = new object();

        /// <summary>Every disagreement in this run.</summary>
        internal static ConcurrentQueue<string> Mismatches { get; } = new ConcurrentQueue<string>();

        // On .NET Framework the attribute is the library's (its Polyfill package), seen through InternalsVisibleTo.
#pragma warning disable CA2255 // A module initializer in a test assembly is what turns shadow mode on for every test.
        [ModuleInitializer]
#pragma warning restore CA2255
        internal static void TurnOn()
        {
            SdpNegotiatorShadow.Enabled = true;

            var logPath = Environment.GetEnvironmentVariable("SIPSORCERY_SDP_SHADOW_LOG");

            SdpNegotiatorShadow.OnMismatch = text =>
            {
                Mismatches.Enqueue(text);

                if (!string.IsNullOrEmpty(logPath))
                {
                    var from = Environment.StackTrace.Split('\n')
                        .Where(line => line.Contains("Tests.") && !line.Contains(nameof(SdpNegotiatorShadowSetup)))
                        .Select(line => line.Trim())
                        .FirstOrDefault() ?? "an unknown test";

                    lock (_logLock)
                    {
                        File.AppendAllText(logPath, $"{text}\n  {from}\n");
                    }
                }
            };
        }
    }
}
