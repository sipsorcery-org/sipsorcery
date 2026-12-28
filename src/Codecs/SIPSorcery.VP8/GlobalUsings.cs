//-----------------------------------------------------------------------------
// Filename: GlobalUsings.cs
//
// Description: Project-wide usings that let the ported code read like the
// libvpx C it came from:
//  - the C integer typedefs (uint8_t, int16_t, size_t, ...) and libvpx's own
//    typedefs (tran_low_t, vpx_prob, BLOCK_SIZE, ...),
//  - C enum type names, which alias the enum's C storage type (the members
//    are const ints on the owning header's class),
//  - bare calls to the ported functions and constants: each C file is a
//    static class, imported here with "using static".
// See thirdparty/libvpx-vp8-dotnet-port/README.md.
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

// vpx_dsp/vpx_dsp_common.h, without high bit depth
global using tran_high_t = System.Int32;
global using tran_low_t = System.Int16;
global using tran_coef_t = System.Int16;
// vpx_dsp/prob.h
global using vpx_prob = System.Byte;
global using vpx_tree_index = System.SByte;
// vpx_dsp/bitreader.h
global using BD_VALUE = nuint;

// vpx/vpx_codec.h, vpx_image.h, vpx_encoder.h enums (C enums are int)
global using vpx_codec_err_t = System.Int32;
global using vpx_bit_depth_t = System.Int32;
global using vpx_img_fmt_t = System.Int32;
global using vpx_color_space_t = System.Int32;
global using vpx_color_range_t = System.Int32;
global using vpx_codec_caps_t = System.Int32;
global using vpx_codec_flags_t = System.Int32;
global using vpx_codec_pts_t = System.Int64;
global using vpx_codec_frame_flags_t = System.UInt32;
global using vpx_codec_er_flags_t = System.UInt32;
global using vpx_enc_frame_flags_t = System.Int32;
global using vpx_enc_deadline_t = System.UInt32;

// Static classes, one per ported C file or header.
global using static SIPSorcery.VP8.crt;
global using static SIPSorcery.VP8.mem;
global using static SIPSorcery.VP8.mem_ops;
global using static SIPSorcery.VP8.bitops;
global using static SIPSorcery.VP8.system_state;
global using static SIPSorcery.VP8.vpx_timer;
global using static SIPSorcery.VP8.vpx_mem;
global using static SIPSorcery.VP8.vpx_dsp_common;

global using va_list = System.IntPtr;
global using jmp_buf = System.Int32;

// One class per ported C file (refharness/tools/port_vp8.py usings).
global using static SIPSorcery.VP8.vpx_integer;
global using static SIPSorcery.VP8.vpx_codec;
global using static SIPSorcery.VP8.vpx_image_c;
global using static SIPSorcery.VP8.vpx_frame_buffer;
global using static SIPSorcery.VP8.vpx_decoder;
global using static SIPSorcery.VP8.vpx_encoder;
global using static SIPSorcery.VP8.vpx_ext_ratectrl;
global using static SIPSorcery.VP8.vpx_tpl;
global using static SIPSorcery.VP8.vpx_codec_internal;
global using static SIPSorcery.VP8.vp8;
global using static SIPSorcery.VP8.vp8dx;
global using static SIPSorcery.VP8.vp8cx;
global using static SIPSorcery.VP8.vpx_timestamp;
global using static SIPSorcery.VP8.prob;
global using static SIPSorcery.VP8.intrapred;
global using static SIPSorcery.VP8.bitwriter;
global using static SIPSorcery.VP8.vpx_sad;
global using static SIPSorcery.VP8.subtract;
global using static SIPSorcery.VP8.sse;
global using static SIPSorcery.VP8.sum_squares;
global using static SIPSorcery.VP8.vpx_variance;
global using static SIPSorcery.VP8.skin_detection_dsp;
global using static SIPSorcery.VP8.psnr;
global using static SIPSorcery.VP8.yv12config;
global using static SIPSorcery.VP8.yv12extend;
global using static SIPSorcery.VP8.vpx_scale;
global using static SIPSorcery.VP8.gen_scalers;
global using static SIPSorcery.VP8.vp8_common;
global using static SIPSorcery.VP8.ppflags;
global using static SIPSorcery.VP8.mv;
global using static SIPSorcery.VP8.treecoder;
global using static SIPSorcery.VP8.header;
global using static SIPSorcery.VP8.coefupdateprobs;
global using static SIPSorcery.VP8.default_coef_probs_h;
global using static SIPSorcery.VP8.entropy;
global using static SIPSorcery.VP8.vp8_entropymodedata;
global using static SIPSorcery.VP8.entropymv;
global using static SIPSorcery.VP8.entropymode;
global using static SIPSorcery.VP8.blockd;
global using static SIPSorcery.VP8.modecont;
global using static SIPSorcery.VP8.filter;
global using static SIPSorcery.VP8.quant_common;
global using static SIPSorcery.VP8.loopfilter;
global using static SIPSorcery.VP8.onyxd;
global using static SIPSorcery.VP8.onyx;
global using static SIPSorcery.VP8.onyxc_int;
global using static SIPSorcery.VP8.alloccommon;
global using static SIPSorcery.VP8.extend;
global using static SIPSorcery.VP8.findnearmv;
global using static SIPSorcery.VP8.dequantize;
global using static SIPSorcery.VP8.idct_blk;
global using static SIPSorcery.VP8.idctllm;
global using static SIPSorcery.VP8.invtrans;
global using static SIPSorcery.VP8.loopfilter_filters;
global using static SIPSorcery.VP8.vp8_loopfilter;
global using static SIPSorcery.VP8.mbpitch;
global using static SIPSorcery.VP8.reconinter;
global using static SIPSorcery.VP8.reconintra;
global using static SIPSorcery.VP8.reconintra4x4;
global using static SIPSorcery.VP8.setupintrarecon;
global using static SIPSorcery.VP8.swapyv12buffer;
global using static SIPSorcery.VP8.systemdependent;
global using static SIPSorcery.VP8.vp8_skin_detection;
global using static SIPSorcery.VP8.systemdependent_c;
global using static SIPSorcery.VP8.dboolhuff;
global using static SIPSorcery.VP8.treereader;
global using static SIPSorcery.VP8.ec_types;
global using static SIPSorcery.VP8.onyxd_int;
global using static SIPSorcery.VP8.decodemv;
global using static SIPSorcery.VP8.detokenize;
global using static SIPSorcery.VP8.decodeframe;
global using static SIPSorcery.VP8.onyxd_if;
global using static SIPSorcery.VP8.decoderthreading;
global using static SIPSorcery.VP8.vp8_dx_iface;
global using static SIPSorcery.VP8.firstpass;
global using static SIPSorcery.VP8.boolhuff;
global using static SIPSorcery.VP8.treewriter;
global using static SIPSorcery.VP8.tokenize;
global using static SIPSorcery.VP8.dct_value_cost_h;
global using static SIPSorcery.VP8.dct_value_tokens_h;
global using static SIPSorcery.VP8.defaultcoefcounts;
global using static SIPSorcery.VP8.block;
global using static SIPSorcery.VP8.lookahead;
global using static SIPSorcery.VP8.mcomp;
global using static SIPSorcery.VP8.onyx_int;
global using static SIPSorcery.VP8.bitstream;
global using static SIPSorcery.VP8.copy_c;
global using static SIPSorcery.VP8.dct;
global using static SIPSorcery.VP8.encodeintra;
global using static SIPSorcery.VP8.encodemb;
global using static SIPSorcery.VP8.encodemv;
global using static SIPSorcery.VP8.encodeframe;
global using static SIPSorcery.VP8.modecosts;
global using static SIPSorcery.VP8.quantize_h;
global using static SIPSorcery.VP8.vp8_quantize;
global using static SIPSorcery.VP8.segmentation;
global using static SIPSorcery.VP8.pickinter;
global using static SIPSorcery.VP8.picklpf;
global using static SIPSorcery.VP8.ratectrl;
global using static SIPSorcery.VP8.rdopt;
global using static SIPSorcery.VP8.onyx_if;
global using static SIPSorcery.VP8.vp8_cx_iface;
global using static SIPSorcery.VP8.rtcd;
global using static SIPSorcery.VP8.threading;
global using static SIPSorcery.VP8.ethreading;

// The SIMD kernels (simd/), which the port's rtcd headers point the rtcd entries at.
global using static SIPSorcery.VP8.vpx_sad_simd;
global using static SIPSorcery.VP8.vpx_variance_simd;
global using static SIPSorcery.VP8.intrapred_simd;
global using static SIPSorcery.VP8.vp8_predict_simd;
global using static SIPSorcery.VP8.vp8_idct_simd;
global using static SIPSorcery.VP8.vp8_loopfilter_simd;
global using static SIPSorcery.VP8.vp8_encode_simd;

// C leaves locals uninitialised, and so does the port: .NET zeroing every stackalloc'd buffer
// takes a good part of an encode. A C
// "= { 0 }" is zeroed explicitly by the translator.
[module: System.Runtime.CompilerServices.SkipLocalsInit]
