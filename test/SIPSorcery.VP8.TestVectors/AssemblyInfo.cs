//-----------------------------------------------------------------------------
// Filename: AssemblyInfo.cs
//
// Description: The test classes run one at a time. DecoderCorpusTests and
// EncoderTests check for leaks with vpx_mem's live allocation count, which is
// process-wide, so a class running beside them (they all allocate through
// vpx_mem) would change it under them.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SIPSorcery.VP8.TestVectors
{
    internal static class Kernels
    {
        /// <summary>VP8_C_KERNELS=1 runs the tests on the C kernels: the results have to be the same.</summary>
        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void Choose()
        {
            if (System.Environment.GetEnvironmentVariable("VP8_C_KERNELS") == "1")
            {
                System.AppContext.SetSwitch("SIPSorcery.VP8.DisableSimd", true);
            }
        }
    }
}
