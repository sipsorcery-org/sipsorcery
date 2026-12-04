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
// See thirdparty/libvpx-vp9-dotnet-port/diary/2026-11-28-Claude-Opus-5.5/conventions.md.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
// 28 Nov 2026  Claude          SkipLocalsInit.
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
// nuint and nint, not UIntPtr and IntPtr: the same types, but only .NET 7 and later give
// IntPtr and UIntPtr nint's arithmetic and constants, and the netstandard2.1 build needs them.
global using size_t = nuint;
global using ptrdiff_t = nint;
global using intptr_t = nint;
global using uintptr_t = nuint;

// vpx_dsp/vpx_dsp_common.h (CONFIG_VP9_HIGHBITDEPTH=0)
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
global using static SIPSorcery.VP9.crt;
global using static SIPSorcery.VP9.mem;
global using static SIPSorcery.VP9.mem_ops;
global using static SIPSorcery.VP9.bitops;
global using static SIPSorcery.VP9.system_state;
global using static SIPSorcery.VP9.vpx_mem;
global using static SIPSorcery.VP9.vpx_dsp_common;

global using va_list = System.IntPtr;
global using jmp_buf = System.Int32;

// One class per ported C file (refharness/tools/port.py usings).
global using static SIPSorcery.VP9.vpx_integer;
global using static SIPSorcery.VP9.vpx_codec;
global using static SIPSorcery.VP9.vpx_image_c;
global using static SIPSorcery.VP9.vpx_frame_buffer;
global using static SIPSorcery.VP9.vpx_decoder;
global using static SIPSorcery.VP9.vpx_encoder;
global using static SIPSorcery.VP9.vpx_ext_ratectrl;
global using static SIPSorcery.VP9.vpx_tpl;
global using static SIPSorcery.VP9.vpx_codec_internal;
global using static SIPSorcery.VP9.vp8;
global using static SIPSorcery.VP9.vp8dx;
global using static SIPSorcery.VP9.vp8cx;
global using static SIPSorcery.VP9.vpx_thread;
global using static SIPSorcery.VP9.vpx_timestamp;
global using static SIPSorcery.VP9.prob;
global using static SIPSorcery.VP9.bitreader;
global using static SIPSorcery.VP9.bitreader_buffer;
global using static SIPSorcery.VP9.txfm_common;
global using static SIPSorcery.VP9.inv_txfm;
global using static SIPSorcery.VP9.intrapred;
global using static SIPSorcery.VP9.loopfilter_dsp;
global using static SIPSorcery.VP9.vpx_filter;
global using static SIPSorcery.VP9.vpx_convolve;
global using static SIPSorcery.VP9.yv12config;
global using static SIPSorcery.VP9.yv12extend;
global using static SIPSorcery.VP9.vpx_scale;
global using static SIPSorcery.VP9.gen_scalers;
global using static SIPSorcery.VP9.vp9_common;
global using static SIPSorcery.VP9.vp9_enums;
global using static SIPSorcery.VP9.vp9_common_data;
global using static SIPSorcery.VP9.vp9_mv;
global using static SIPSorcery.VP9.vp9_entropy;
global using static SIPSorcery.VP9.vp9_entropymode;
global using static SIPSorcery.VP9.vp9_entropymv;
global using static SIPSorcery.VP9.vp9_filter;
global using static SIPSorcery.VP9.vp9_scale;
global using static SIPSorcery.VP9.vp9_seg_common;
global using static SIPSorcery.VP9.vp9_tile_common;
global using static SIPSorcery.VP9.vp9_blockd;
global using static SIPSorcery.VP9.vp9_frame_buffers;
global using static SIPSorcery.VP9.vp9_loopfilter;
global using static SIPSorcery.VP9.vp9_onyxc_int;
global using static SIPSorcery.VP9.vp9_alloccommon;
global using static SIPSorcery.VP9.vp9_idct;
global using static SIPSorcery.VP9.vp9_mvref_common;
global using static SIPSorcery.VP9.vp9_pred_common;
global using static SIPSorcery.VP9.vp9_quant_common;
global using static SIPSorcery.VP9.vp9_reconinter;
global using static SIPSorcery.VP9.vp9_reconintra;
global using static SIPSorcery.VP9.vp9_scan;
global using static SIPSorcery.VP9.vp9_thread_common;
global using static SIPSorcery.VP9.vp9_dsubexp;
global using static SIPSorcery.VP9.vp9_detokenize;
global using static SIPSorcery.VP9.vp9_decodemv;
global using static SIPSorcery.VP9.vp9_job_queue;
global using static SIPSorcery.VP9.vp9_decoder;
global using static SIPSorcery.VP9.vp9_decodeframe;
global using static SIPSorcery.VP9.vp9_iface_common;
global using static SIPSorcery.VP9.vp9_dx_iface;
global using static SIPSorcery.VP9.bitwriter;
global using static SIPSorcery.VP9.bitwriter_buffer;
global using static SIPSorcery.VP9.fwd_txfm;
global using static SIPSorcery.VP9.quantize_dsp;
global using static SIPSorcery.VP9.avg;
global using static SIPSorcery.VP9.vpx_sad;
global using static SIPSorcery.VP9.subtract;
global using static SIPSorcery.VP9.sse;
global using static SIPSorcery.VP9.sum_squares;
global using static SIPSorcery.VP9.vpx_variance;
global using static SIPSorcery.VP9.skin_detection_dsp;
global using static SIPSorcery.VP9.psnr;
global using static SIPSorcery.VP9.vp9_block;
global using static SIPSorcery.VP9.vp9_firstpass_stats;
global using static SIPSorcery.VP9.vp9_mbgraph;
global using static SIPSorcery.VP9.vp9_temporal_filter;
global using static SIPSorcery.VP9.vp9_firstpass;
global using static SIPSorcery.VP9.vp9_job_queue_enc;
global using static SIPSorcery.VP9.vp9_partition_models;
global using static SIPSorcery.VP9.vp9_cost;
global using static SIPSorcery.VP9.vp9_treewriter;
global using static SIPSorcery.VP9.vp9_dct;
global using static SIPSorcery.VP9.vp9_quantize;
global using static SIPSorcery.VP9.vp9_subexp;
global using static SIPSorcery.VP9.vp9_encodemv;
global using static SIPSorcery.VP9.vp9_tokenize;
global using static SIPSorcery.VP9.vp9_segmentation;
global using static SIPSorcery.VP9.vp9_bitstream;
global using static SIPSorcery.VP9.vp9_context_tree;
global using static SIPSorcery.VP9.vp9_lookahead;
global using static SIPSorcery.VP9.vp9_extend;
global using static SIPSorcery.VP9.vp9_frame_scale;
global using static SIPSorcery.VP9.vp9_resize;
global using static SIPSorcery.VP9.vp9_mcomp;
global using static SIPSorcery.VP9.vp9_rd;
global using static SIPSorcery.VP9.vp9_rdopt;
global using static SIPSorcery.VP9.vp9_encodemb;
global using static SIPSorcery.VP9.vp9_pickmode;
global using static SIPSorcery.VP9.vp9_picklpf;
global using static SIPSorcery.VP9.vp9_ratectrl;
global using static SIPSorcery.VP9.vp9_speed_features;
global using static SIPSorcery.VP9.vp9_aq_cyclicrefresh;
global using static SIPSorcery.VP9.vp9_noise_estimate;
global using static SIPSorcery.VP9.vp9_skin_detection;
global using static SIPSorcery.VP9.vp9_svc_layercontext;
global using static SIPSorcery.VP9.vp9_tpl_model;
global using static SIPSorcery.VP9.vp9_ext_ratectrl;
global using static SIPSorcery.VP9.vp9_ethread;
global using static SIPSorcery.VP9.vp9_multi_thread;
global using static SIPSorcery.VP9.vp9_encodeframe;
global using static SIPSorcery.VP9.vp9_encoder;
global using static SIPSorcery.VP9.vp9_cx_iface;
global using static SIPSorcery.VP9.rtcd;
// The SIMD kernels (simd/), which the port's rtcd headers point the rtcd entries at.
global using static SIPSorcery.VP9.vpx_convolve_simd;
global using static SIPSorcery.VP9.vpx_sad_simd;
global using static SIPSorcery.VP9.vpx_variance_simd;
global using static SIPSorcery.VP9.avg_simd;
global using static SIPSorcery.VP9.quantize_simd;
global using static SIPSorcery.VP9.loopfilter_simd;
global using static SIPSorcery.VP9.txfm_simd;
global using static SIPSorcery.VP9.intrapred_simd;

// C leaves locals uninitialised, and so does the port: .NET zeroing every stackalloc'd buffer
// (vpx_convolve8_c's 8.6 KB, the sub-pixel variances' up to 20 KB) took most of an encode. A C
// "= { 0 }" is zeroed explicitly by the translator.
[module: System.Runtime.CompilerServices.SkipLocalsInit]
