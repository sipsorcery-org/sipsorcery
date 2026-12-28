//-----------------------------------------------------------------------------
// Filename: vpx_timer.cs
//
// Description: vpx_ports/vpx_timer.h: the microsecond timer the encoder times
// each frame with, to pick its own speed (VP8E_SET_CPUUSED above 0).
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

namespace SIPSorcery.VP8;

internal struct vpx_usec_timer
{
    public long begin, end;
}

internal static unsafe class vpx_timer
{
    internal static void vpx_usec_timer_start(vpx_usec_timer* t) => t->begin = Stopwatch.GetTimestamp();

    internal static void vpx_usec_timer_mark(vpx_usec_timer* t) => t->end = Stopwatch.GetTimestamp();

    internal static int64_t vpx_usec_timer_elapsed(vpx_usec_timer* t) =>
        (int64_t)((t->end - t->begin) * (1000000.0 / Stopwatch.Frequency));
}
