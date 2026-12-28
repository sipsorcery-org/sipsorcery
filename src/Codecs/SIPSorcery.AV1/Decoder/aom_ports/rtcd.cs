//-----------------------------------------------------------------------------
// Filename: rtcd.cs
//
// Description: The run-time CPU detection of aom_dsp/aom_dsp_rtcd.c, av1/common/av1_rtcd.c and
// aom_scale/aom_scale_rtcd.c, and aom_ports/aom_once.h.
//
// The rtcd headers' "#define aom_foo aom_foo_c" are expanded by the translator
// at each call site, exactly as the C preprocessor does. Where there is a SIMD
// kernel (simd/*.cs), the VP9 port's refharness/tools/simd.py has rewritten the
// port's copy of the header to "#define aom_foo aom_foo_simd", and aom_foo_simd runs
// its vector code or, with aom_simd false, aom_foo_c. The choice is the JIT's (the
// instruction set classes' IsSupported), not run-time CPU detection, so the
// setup functions have nothing to set up.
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

#nullable disable

namespace SIPSorcery.AV1;

internal static unsafe class rtcd
{
    /// <summary>
    /// The AppContext switch that turns the SIMD kernels off, for tests and benchmarks: set it
    /// (<c>AppContext.SetSwitch("SIPSorcery.AV1.DisableSimd", true)</c>, or in runtimeconfig.json)
    /// before the decoder is first used.
    /// </summary>
    internal const string DISABLE_SIMD_SWITCH = "SIPSorcery.AV1.DisableSimd";

    /// <summary>
    /// True runs the SIMD kernels (simd/*.cs) where there are some: where .NET accelerates
    /// Vector128 (SSE2 on x86 and x64, AdvSimd on Arm64) and the switch is not set. Read once, so
    /// the JIT folds every kernel's test of it away. Each SIMD kernel gives exactly what its C
    /// kernel gives, so the pictures don't depend on it.
    /// </summary>
    internal static readonly bool aom_simd = System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated &&
        !(AppContext.TryGetSwitch(DISABLE_SIMD_SWITCH, out bool disabled) && disabled);

    internal static void aom_dsp_rtcd() { }

    internal static void av1_rtcd() { }

    internal static void aom_scale_rtcd() { }

    /// <summary>aom_ports/aom_once.h: run func once per process.</summary>
    internal static void aom_once(delegate*<void> func)
    {
        lock (s_onceLock)
        {
            if (s_onceDone.Add((nint)func))
            {
                func();
            }
        }
    }

    private static readonly object s_onceLock = new object();
    private static readonly System.Collections.Generic.HashSet<nint> s_onceDone = new System.Collections.Generic.HashSet<nint>();
}
