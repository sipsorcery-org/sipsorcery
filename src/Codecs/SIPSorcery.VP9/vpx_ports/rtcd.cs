//-----------------------------------------------------------------------------
// Filename: rtcd.cs
//
// Description: Port of:
//  - vpx_dsp/vpx_dsp_rtcd.c, vp9/common/vp9_rtcd.c, vpx_scale/vpx_scale_rtcd.c
//  - vpx_ports/vpx_once.h
// libvpx commit d1186e5b1.
//
// The rtcd headers' "#define vpx_foo vpx_foo_c" are expanded by the translator
// at each call site, exactly as the C preprocessor does. Where there is a SIMD
// kernel (simd/*.cs), refharness/tools/simd.py has rewritten the port's copy of
// the header to "#define vpx_foo vpx_foo_simd", and vpx_foo_simd runs its vector
// code or, with vpx_simd false, vpx_foo_c. The choice is the JIT's (the
// instruction set classes' IsSupported), not run-time CPU detection, so the
// setup functions have nothing to set up.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
// 28 Nov 2026  Claude          vpx_simd, the SIMD kernels' switch.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libvpx LICENSE (BSD 3-Clause) and PATENTS
// files, reproduced in LIBVPX_LICENSE and LIBVPX_PATENTS.
//-----------------------------------------------------------------------------

/*
 *  Copyright (c) 2011 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe class rtcd
{
    /// <summary>
    /// The AppContext switch that turns the SIMD kernels off, for tests and benchmarks: set it
    /// (<c>AppContext.SetSwitch("SIPSorcery.VP9.DisableSimd", true)</c>, or in runtimeconfig.json)
    /// before the codec is first used.
    /// </summary>
    internal const string DISABLE_SIMD_SWITCH = "SIPSorcery.VP9.DisableSimd";

    /// <summary>
    /// True runs the SIMD kernels (simd/*.cs) where there are some: where .NET accelerates
    /// Vector128 (SSE2 on x86 and x64, AdvSimd on Arm64) and the switch is not set. Read once, so
    /// the JIT folds every kernel's test of it away. Each SIMD kernel gives exactly what its C
    /// kernel gives, so the streams don't depend on it.
    /// </summary>
#if NETSTANDARD2_1
    // netstandard2.1 has no System.Runtime.Intrinsics: that build has no SIMD kernels
    // (netstandard/simd_c.cs calls the C ones).
    internal static readonly bool vpx_simd = false;
#else
    internal static readonly bool vpx_simd = System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated &&
        !(AppContext.TryGetSwitch(DISABLE_SIMD_SWITCH, out bool disabled) && disabled);
#endif

    internal static void vpx_dsp_rtcd() { }

    internal static void vp9_rtcd() { }

    internal static void vpx_scale_rtcd() { }

    /// <summary>vpx_ports/vpx_once.h: run func once per process.</summary>
    internal static void once(delegate*<void> func)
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
