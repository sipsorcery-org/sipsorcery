//-----------------------------------------------------------------------------
// Filename: GlobalUsings.cs
//
// Description: Project-wide usings that let the ported decoder read like the
// libaom C it came from:
//  - the C integer typedefs (uint8_t, int16_t, size_t, ...) and libaom's own
//    typedefs (tran_low_t, aom_cdf_prob, BLOCK_SIZE, ...; TypeAliases.cs),
//  - C enum type names, which alias the enum's C storage type (the members
//    are const ints on the owning header's class),
//  - bare calls to the ported functions and constants: each C file is a
//    static class, imported here with "using static".
// See thirdparty/libaom-av1-dotnet-port/README.md.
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

global using System;
global using System.Diagnostics;
global using System.Runtime.CompilerServices;
global using System.Runtime.InteropServices;

// <stdint.h>, <stddef.h>
global using int8_t = System.SByte;
global using uint8_t = System.Byte;
global using int16_t = System.Int16;
global using uint16_t = System.UInt16;
global using int32_t = System.Int32;
global using uint32_t = System.UInt32;
global using int64_t = System.Int64;
global using uint64_t = System.UInt64;
global using size_t = nuint;
global using ptrdiff_t = nint;
global using intptr_t = nint;
global using uintptr_t = nuint;

// aom_dsp/aom_dsp_common.h
global using tran_high_t = System.Int64;
global using tran_low_t = System.Int32;

// aom/aom_encoder.h
global using aom_codec_pts_t = System.Int64;
// <stdarg.h>: one argument, or the address of several
global using va_list = nint;

// The hand-written files.
global using static SIPSorcery.AV1.crt;
global using static SIPSorcery.AV1.aom_config;
global using static SIPSorcery.AV1.mem;
global using static SIPSorcery.AV1.recenter;
global using static SIPSorcery.AV1.mem_ops;
global using static SIPSorcery.AV1.bitops;
global using static SIPSorcery.AV1.threading;
global using static SIPSorcery.AV1.rtcd;
global using static SIPSorcery.AV1.aom_mem;

// The ported C files (refharness/tools/port_av1.py usings).
global using static SIPSorcery.AV1.aom_codec;
global using static SIPSorcery.AV1.aom_image_c;
global using static SIPSorcery.AV1.aom_frame_buffer;
global using static SIPSorcery.AV1.aom_decoder;
global using static SIPSorcery.AV1.aom_integer;
global using static SIPSorcery.AV1.aom_codec_internal;
global using static SIPSorcery.AV1.aom_image_internal;
global using static SIPSorcery.AV1.aom_h;
global using static SIPSorcery.AV1.aomdx;
global using static SIPSorcery.AV1.aom_thread;
global using static SIPSorcery.AV1.aom_dsp_common;
global using static SIPSorcery.AV1.prob;
global using static SIPSorcery.AV1.entcode;
global using static SIPSorcery.AV1.bitreader;
global using static SIPSorcery.AV1.entdec;
global using static SIPSorcery.AV1.binary_codes_reader;
global using static SIPSorcery.AV1.bitreader_buffer;
global using static SIPSorcery.AV1.blend;
global using static SIPSorcery.AV1.blend_a64_hmask;
global using static SIPSorcery.AV1.blend_a64_mask;
global using static SIPSorcery.AV1.blend_a64_vmask;
global using static SIPSorcery.AV1.aom_filter;
global using static SIPSorcery.AV1.aom_convolve;
global using static SIPSorcery.AV1.odintrin;
global using static SIPSorcery.AV1.grain_params;
global using static SIPSorcery.AV1.txfm_common;
global using static SIPSorcery.AV1.intrapred_common;
global using static SIPSorcery.AV1.intrapred;
global using static SIPSorcery.AV1.loopfilter_dsp;
global using static SIPSorcery.AV1.yv12config;
global using static SIPSorcery.AV1.yv12extend;
global using static SIPSorcery.AV1.enums;
global using static SIPSorcery.AV1.common_h;
global using static SIPSorcery.AV1.common_data;
global using static SIPSorcery.AV1.mv;
global using static SIPSorcery.AV1.filter;
global using static SIPSorcery.AV1.scale;
global using static SIPSorcery.AV1.seg_common;
global using static SIPSorcery.AV1.entropy;
global using static SIPSorcery.AV1.entropymv;
global using static SIPSorcery.AV1.entropymode;
global using static SIPSorcery.AV1.token_cdfs;
global using static SIPSorcery.AV1.timing;
global using static SIPSorcery.AV1.frame_buffers;
global using static SIPSorcery.AV1.quant_common;
global using static SIPSorcery.AV1.blockd;
global using static SIPSorcery.AV1.av1_loopfilter;
global using static SIPSorcery.AV1.cdef_block;
global using static SIPSorcery.AV1.cdef;
global using static SIPSorcery.AV1.convolve;
global using static SIPSorcery.AV1.restoration;
global using static SIPSorcery.AV1.av1_common_int;
global using static SIPSorcery.AV1.alloccommon;
global using static SIPSorcery.AV1.av1_txfm;
global using static SIPSorcery.AV1.av1_inv_txfm1d;
global using static SIPSorcery.AV1.av1_inv_txfm1d_cfg;
global using static SIPSorcery.AV1.av1_inv_txfm2d;
global using static SIPSorcery.AV1.idct;
global using static SIPSorcery.AV1.cfl;
global using static SIPSorcery.AV1.mvref_common;
global using static SIPSorcery.AV1.obu_util;
global using static SIPSorcery.AV1.obmc;
global using static SIPSorcery.AV1.pred_common;
global using static SIPSorcery.AV1.warped_motion;
global using static SIPSorcery.AV1.reconinter;
global using static SIPSorcery.AV1.reconintra;
global using static SIPSorcery.AV1.resize;
global using static SIPSorcery.AV1.scan;
global using static SIPSorcery.AV1.thread_common;
global using static SIPSorcery.AV1.tile_common;
global using static SIPSorcery.AV1.txb_common;
global using static SIPSorcery.AV1.dthread;
global using static SIPSorcery.AV1.grain_synthesis;
global using static SIPSorcery.AV1.decoder;
global using static SIPSorcery.AV1.detokenize;
global using static SIPSorcery.AV1.decodetxb;
global using static SIPSorcery.AV1.decodemv;
global using static SIPSorcery.AV1.decodeframe;
global using static SIPSorcery.AV1.obu;
global using static SIPSorcery.AV1.av1_dx_iface;

// The SIMD kernels (simd/), which the port's rtcd headers point the rtcd entries at.
global using static SIPSorcery.AV1.convolve_simd;
global using static SIPSorcery.AV1.loopfilter_simd;
global using static SIPSorcery.AV1.txfm_simd;
global using static SIPSorcery.AV1.blend_simd;
global using static SIPSorcery.AV1.restoration_simd;
global using static SIPSorcery.AV1.warp_simd;
global using static SIPSorcery.AV1.cdef_simd;

// C leaves locals uninitialised.
[module: SkipLocalsInit]
