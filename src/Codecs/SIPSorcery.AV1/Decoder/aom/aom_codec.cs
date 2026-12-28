//-----------------------------------------------------------------------------
// Filename: aom_codec.cs
//
// Description: Port of:
//  - aom/aom_codec.h
//  - aom/src/aom_codec.c
// libaom commit d03d2c63a.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libaom LICENSE (BSD 2-Clause) and PATENTS
// files, reproduced in LIBAOM_LICENSE and LIBAOM_PATENTS.
//-----------------------------------------------------------------------------

/*
 * Copyright (c) 2016, Alliance for Open Media. All rights reserved.
 *
 * This source code is subject to the terms of the BSD 2 Clause License and
 * the Alliance for Open Media Patent License 1.0. If the BSD 2 Clause License
 * was not distributed with this source code in the LICENSE file, you can
 * obtain it at www.aomedia.org/license/software. If the Alliance for Open
 * Media Patent License 1.0 was not distributed with this source code in the
 * PATENTS file, you can obtain it at www.aomedia.org/license/patent.
 */

#nullable disable

namespace SIPSorcery.AV1;

internal static unsafe partial class aom_codec
{
    // ---- aom_codec.h ----

    ///////////////////////////////////////////////////////////////////////////////
    // Internal implementation details
    ///////////////////////////////////////////////////////////////////////////////
    //
    // There are two levels of interfaces used to access the AOM codec: the
    // aom_codec_iface and the aom_codec_ctx.
    //
    // 1. aom_codec_iface_t
    //    (Related files: aom/aom_codec.h, aom/src/aom_codec.c,
    //    aom/internal/aom_codec_internal.h, av1/av1_cx_iface.c,
    //    av1/av1_dx_iface.c)
    //
    // Used to initialize the codec context, which contains the configuration for
    // for modifying the encoder/decoder during run-time. See the other
    // documentation in this header file for more details. For the most part,
    // users will call helper functions, such as aom_codec_iface_name,
    // aom_codec_get_caps, etc., to interact with it.
    //
    // The main purpose of the aom_codec_iface_t is to provide a way to generate
    // a default codec config, find out what capabilities the implementation has,
    // and create an aom_codec_ctx_t (which is actually used to interact with the
    // codec).
    //
    // Note that the implementations for the AV1 algorithm are located in
    // av1/av1_cx_iface.c and av1/av1_dx_iface.c
    //
    //
    // 2. aom_codec_ctx_t
    //  (Related files: aom/aom_codec.h, av1/av1_cx_iface.c, av1/av1_dx_iface.c,
    //   aom/aomcx.h, aom/aomdx.h, aom/src/aom_encoder.c, aom/src/aom_decoder.c)
    //
    // The actual interface between user code and the codec. It stores the name
    // of the codec, a pointer back to the aom_codec_iface_t that initialized it,
    // initialization flags, a config for either encoder or the decoder, and a
    // pointer to internal data.
    //
    // The codec is configured / queried through calls to aom_codec_control,
    // which takes a control ID (listed in aomcx.h and aomdx.h) and a parameter.
    // In the case of "getter" control IDs, the parameter is modified to have
    // the requested value; in the case of "setter" control IDs, the codec's
    // configuration is changed based on the parameter. Note that a aom_codec_err_t
    // is returned, which indicates if the operation was successful or not.
    //
    // Note that for the encoder, the aom_codec_alg_priv_t points to
    // the aom_codec_alg_priv structure in av1/av1_cx_iface.c, and for the decoder,
    // the struct in av1/av1_dx_iface.c. Variables such as AV1_COMP cpi are stored
    // here and also used in the core algorithm.
    //
    // At the end, aom_codec_destroy should be called for each initialized
    // aom_codec_ctx_t.

    /*!\defgroup codec Common Algorithm Interface
     * This abstraction allows applications to easily support multiple video
     * formats with minimal code duplication. This section describes the interface
     * common to all codecs (both encoders and decoders).
     * @{
     */

    /*!\file
     * \brief Describes the codec algorithm interface to applications.
     *
     * This file describes the interface between an application and a
     * video codec algorithm.
     *
     * An application instantiates a specific codec instance by using
     * aom_codec_dec_init() or aom_codec_enc_init() and a pointer to the
     * algorithm's interface structure:
     *     <pre>
     *     my_app.c:
     *       extern aom_codec_iface_t my_codec;
     *       {
     *           aom_codec_ctx_t algo;
     *           int threads = 4;
     *           aom_codec_dec_cfg_t cfg = { threads, 0, 0, 1 };
     *           res = aom_codec_dec_init(&algo, &my_codec, &cfg, 0);
     *       }
     *     </pre>
     *
     * Once initialized, the instance is managed using other functions from
     * the aom_codec_* family.
     */

    /*!\brief Decorator indicating a function is deprecated */

    /*!\brief \copydoc #AOM_DEPRECATED */

    /*!\brief Decorator indicating a function is potentially unused */

    /*!\brief Decorator indicating that given struct/union/enum is packed */

    /*!\brief Current ABI version number
     *
     * \internal
     * If this file is altered in any way that changes the ABI, this value
     * must be bumped.  Examples include, but are not limited to, changing
     * types, removing or reassigning enums, adding/removing/rearranging
     * fields to structures
     */
    internal const int AOM_CODEC_ABI_VERSION = (7 + AOM_IMAGE_ABI_VERSION);

    /*!\brief Algorithm return codes */
    // enum aom_codec_err_t
    internal const int AOM_CODEC_OK = 0;
    internal const int AOM_CODEC_ERROR = 1;
    internal const int AOM_CODEC_MEM_ERROR = 2;
    internal const int AOM_CODEC_ABI_MISMATCH = 3;
    internal const int AOM_CODEC_INCAPABLE = 4;
    internal const int AOM_CODEC_UNSUP_BITSTREAM = 5;
    internal const int AOM_CODEC_UNSUP_FEATURE = 6;
    internal const int AOM_CODEC_CORRUPT_FRAME = 7;
    internal const int AOM_CODEC_INVALID_PARAM = 8;
    internal const int AOM_CODEC_LIST_END = 9;

    /*! \brief Codec capabilities bitfield
     *
     *  Each codec advertises the capabilities it supports as part of its
     *  ::aom_codec_iface_t interface structure. Capabilities are extra interfaces
     *  or functionality, and are not required to be supported.
     *
     *  The available flags are specified by AOM_CODEC_CAP_* defines.
     */
    internal const int AOM_CODEC_CAP_DECODER = 0x1;
    internal const int AOM_CODEC_CAP_ENCODER = 0x2;

    /*! \brief Initialization-time Feature Enabling
     *
     *  Certain codec features must be known at initialization time, to allow for
     *  proper memory allocation.
     *
     *  The available flags are specified by AOM_CODEC_USE_* defines. The bits are
     *  allocated as follows:
     *      0x1 -     0x80: codec (common to decoder and encoder)
     *    0x100 -   0x8000: decoder
     *  0x10000 - 0x800000: encoder
     */

    // Experimental feature policy
    //
    // New features may be marked as experimental. Experimental features are not
    // part of the stable API and may be modified or removed in a future release.
    // Experimental features are made available only if you pass the
    // AOM_CODEC_USE_EXPERIMENTAL flag to the codec init function.
    //
    // If you use experimental features, you must rebuild your code whenever you
    // update to a new libaom release, and you must be prepared to modify your code
    // when an experimental feature you use is modified or removed. If you are not
    // sure, DO NOT use experimental features.
    internal const int AOM_CODEC_USE_EXPERIMENTAL = 0x1;

    /*!\brief Time Stamp Type
     *
     * An integer, which when multiplied by the stream's time base, provides
     * the absolute time of a sample.
     */

    /*!\brief Codec interface structure.
     *
     * Contains function pointers and other data private to the codec
     * implementation. This structure is opaque to the application. Common
     * functions used with this structure:
     *   - aom_codec_iface_name(aom_codec_iface_t *iface): get the
     *     name of the codec
     *   - aom_codec_get_caps(aom_codec_iface_t *iface): returns
     *     the capabilities of the codec
     *   - aom_codec_enc_config_default: generate the default config for
     *     initializing the encoder (see documentation in aom_encoder.h)
     *   - aom_codec_dec_init, aom_codec_enc_init: initialize the codec context
     *     structure (see documentation on aom_codec_ctx).
     *
     * To get access to the AV1 encoder and decoder, use aom_codec_av1_cx() and
     *  aom_codec_av1_dx().
     */

    /*!\brief Codec private data structure.
     *
     * Contains data private to the codec implementation. This structure is opaque
     * to the application.
     */

    /*!\brief Compressed Frame Flags
     *
     * This type represents a bitfield containing information about a compressed
     * frame that may be useful to an application. The most significant 16 bits
     * can be used by an algorithm to provide additional detail, for example to
     * support frame types that are codec specific (MPEG-1 D-frames for example)
     */
    internal const uint AOM_FRAME_IS_KEY = 0x1u;
    /*!\brief frame can be dropped without affecting the stream (no future frame
     * depends on this one) */
    internal const uint AOM_FRAME_IS_DROPPABLE = 0x2u;
    /*!\brief this is an INTRA_ONLY frame */
    internal const uint AOM_FRAME_IS_INTRAONLY = 0x10u;
    /*!\brief this is an S-frame */
    internal const uint AOM_FRAME_IS_SWITCH = 0x20u;
    /*!\brief this is an error-resilient frame */
    internal const uint AOM_FRAME_IS_ERROR_RESILIENT = 0x40u;
    /*!\brief this is a key-frame dependent recovery-point frame */
    internal const uint AOM_FRAME_IS_DELAYED_RANDOM_ACCESS_POINT = 0x80u;

    /*!\brief Iterator
     *
     * Opaque storage used for iterating over lists.
     */

    /*!\brief Codec context structure
     *
     * All codecs \ref MUST support this context structure fully. In general,
     * this data should be considered private to the codec algorithm, and
     * not be manipulated or examined by the calling application. Applications
     * may reference the 'name' member to get a printable description of the
     * algorithm.
     */


    /*!\brief Bit depth for codec
     * *
     * This enumeration determines the bit depth of the codec.
     */
    // enum aom_bit_depth_t
    internal const int AOM_BITS_8 = 8;
    internal const int AOM_BITS_10 = 10;
    internal const int AOM_BITS_12 = 12;

    /*!\brief Superblock size selection.
     *
     * Defines the superblock size used for encoding. The superblock size can
     * either be fixed at 64x64 or 128x128 pixels, or it can be dynamically
     * selected by the encoder for each frame.
     */
    // enum aom_superblock_size_t
    internal const int AOM_SUPERBLOCK_SIZE_64X64 = 0;
    internal const int AOM_SUPERBLOCK_SIZE_128X128 = 1;
    internal const int AOM_SUPERBLOCK_SIZE_DYNAMIC = 2;

    /*
     * Library Version Number Interface
     *
     * For example, see the following sample return values:
     *     aom_codec_version()           (1<<16 | 2<<8 | 3)
     *     aom_codec_version_str()       "v1.2.3-rc1-16-gec6a1ba"
     *     aom_codec_version_extra_str() "rc1-16-gec6a1ba"
     */

    /*!\brief Return the version information (as an integer)
     *
     * Returns a packed encoding of the library version number. This will only
     * include the major.minor.patch component of the version number. Note that this
     * encoded value should be accessed through the macros provided, as the encoding
     * may change in the future.
     *
     */

    /*!\brief Return the major version number */

    /*!\brief Return the minor version number */

    /*!\brief Return the patch version number */

    /*!\brief Return the version information (as a string)
     *
     * Returns a printable string containing the full library version number. This
     * may contain additional text following the three digit version number, as to
     * indicate release candidates, pre-release versions, etc.
     *
     */

    /*!\brief Return the version information (as a string)
     *
     * Returns a printable "extra string". This is the component of the string
     * returned by aom_codec_version_str() following the three digit version number.
     *
     */

    /*!\brief Return the build configuration
     *
     * Returns a printable string containing an encoded version of the build
     * configuration. This may be useful to aom support.
     *
     */

    /*!\brief Return the name for a given interface
     *
     * Returns a human readable string for name of the given codec interface.
     *
     * \param[in]    iface     Interface pointer
     *
     */

    /*!\brief Convert error number to printable string
     *
     * Returns a human readable string for the last error returned by the
     * algorithm. The returned error will be one line and will not contain
     * any newline characters.
     *
     *
     * \param[in]    err     Error number.
     *
     */

    /*!\brief Retrieve error synopsis for codec context
     *
     * Returns a human readable string for the last error returned by the
     * algorithm. The returned error will be one line and will not contain
     * any newline characters.
     *
     *
     * \param[in]    ctx     Pointer to this instance's context.
     *
     */

    /*!\brief Retrieve detailed error information for codec context
     *
     * Returns a human readable string providing detailed information about
     * the last error. The returned string is only valid until the next
     * aom_codec_* function call (except aom_codec_error and
     * aom_codec_error_detail) on the codec context.
     *
     * \param[in]    ctx     Pointer to this instance's context.
     *
     * \retval NULL
     *     No detailed information is available.
     */

    /* REQUIRED FUNCTIONS
     *
     * The following functions are required to be implemented for all codecs.
     * They represent the base case functionality expected of all codecs.
     */

    /*!\brief Destroy a codec instance
     *
     * Destroys a codec context, freeing any associated memory buffers.
     *
     * \param[in] ctx   Pointer to this instance's context
     *
     * \retval #AOM_CODEC_OK
     *     The codec instance has been destroyed.
     * \retval #AOM_CODEC_INVALID_PARAM
     *     ctx is a null pointer.
     * \retval #AOM_CODEC_ERROR
     *     Codec context not initialized.
     */

    /*!\brief Get the capabilities of an algorithm.
     *
     * Retrieves the capabilities bitfield from the algorithm's interface.
     *
     * \param[in] iface   Pointer to the algorithm interface
     *
     */

    /*!\name Codec Control
     *
     * The aom_codec_control function exchanges algorithm specific data with the
     * codec instance. Additionally, the macro AOM_CODEC_CONTROL_TYPECHECKED is
     * provided, which will type-check the parameter against the control ID before
     * calling aom_codec_control - note that this macro requires the control ID
     * to be directly encoded in it, e.g.,
     * AOM_CODEC_CONTROL_TYPECHECKED(&ctx, AOME_SET_CPUUSED, 8).
     *
     * The codec control IDs can be found in aom.h, aomcx.h, and aomdx.h
     * (defined as aom_com_control_id, aome_enc_control_id, and aom_dec_control_id).
     * @{
     */
    /*!\brief Algorithm Control
     *
     * aom_codec_control takes a context, a control ID, and a third parameter
     * (with varying type). If the context is non-null and an error occurs,
     * ctx->err will be set to the same value as the return value.
     *
     * \param[in]     ctx              Pointer to this instance's context
     * \param[in]     ctrl_id          Algorithm specific control identifier.
     *                                 Must be nonzero.
     *
     * \retval #AOM_CODEC_OK
     *     The control request was processed.
     * \retval #AOM_CODEC_ERROR
     *     The control request was not processed.
     * \retval #AOM_CODEC_INVALID_PARAM
     *     The control ID was zero, or the data was not valid.
     */

    /*!\brief Key & Value API
     *
     * aom_codec_set_option() takes a context, a key (option name) and a value. If
     * the context is non-null and an error occurs, ctx->err will be set to the same
     * value as the return value.
     *
     * \param[in]     ctx              Pointer to this instance's context
     * \param[in]     name             The name of the option (key)
     * \param[in]     value            The value of the option
     *
     * \retval #AOM_CODEC_OK
     *     The value of the option was set.
     * \retval #AOM_CODEC_INVALID_PARAM
     *     The data was not valid.
     * \retval #AOM_CODEC_ERROR
     *     The option was not successfully set.
     */

    /*!\brief aom_codec_control wrapper macro (adds type-checking, less flexible)
     *
     * This macro allows for type safe conversions across the variadic parameter
     * to aom_codec_control(). However, it requires the explicit control ID
     * be passed in (it cannot be passed in via a variable) -- otherwise a compiler
     * error will occur. After the type checking, it calls aom_codec_control.
     */

    /*!\brief Creates type checking mechanisms for aom_codec_control
     *
     * It defines a static function with the correctly typed arguments as a wrapper
     * to the type-unsafe aom_codec_control function. It also creates a typedef
     * for each type.
     */
    /*!@} end Codec Control group */

    /*!\brief OBU types. */
    // enum OBU_TYPE
    internal const int OBU_SEQUENCE_HEADER = 1;
    internal const int OBU_TEMPORAL_DELIMITER = 2;
    internal const int OBU_FRAME_HEADER = 3;
    internal const int OBU_TILE_GROUP = 4;
    internal const int OBU_METADATA = 5;
    internal const int OBU_FRAME = 6;
    internal const int OBU_REDUNDANT_FRAME_HEADER = 7;
    internal const int OBU_TILE_LIST = 8;
    internal const int OBU_PADDING = 15;

    /*!\brief OBU metadata types. */
    // enum OBU_METADATA_TYPE
    internal const int OBU_METADATA_TYPE_AOM_RESERVED_0 = 0;
    internal const int OBU_METADATA_TYPE_HDR_CLL = 1;
    internal const int OBU_METADATA_TYPE_HDR_MDCV = 2;
    internal const int OBU_METADATA_TYPE_SCALABILITY = 3;
    internal const int OBU_METADATA_TYPE_ITUT_T35 = 4;
    internal const int OBU_METADATA_TYPE_TIMECODE = 5;

    /*!\brief Returns string representation of OBU_TYPE.
     *
     * \param[in]     type            The OBU_TYPE to convert to string.
     */

    /*!@} - end defgroup codec*/

    // ---- aom_codec.c ----

    /*!\file
     * \brief Provides the high level interface to wrap decoder algorithms.
     *
     */

    internal static int aom_codec_version()
    { return VERSION_PACKED; }

    internal static byte* aom_codec_version_str()
    { return VERSION_STRING_NOSP; }

    internal static byte* aom_codec_version_extra_str()
    { return VERSION_EXTRA; }

    internal static byte* aom_codec_iface_name(aom_codec_iface_t* iface)
    {
  return (iface != null) ? iface->name : cstr("<invalid interface>");
}

    internal static byte* aom_codec_err_to_string(aom_codec_err_t err)
    {
  switch (err) {
    case AOM_CODEC_OK: return cstr("Success");
    case AOM_CODEC_ERROR: return cstr("Unspecified internal error");
    case AOM_CODEC_MEM_ERROR: return cstr("Memory allocation error");
    case AOM_CODEC_ABI_MISMATCH: return cstr("ABI version mismatch");
    case AOM_CODEC_INCAPABLE:
      return cstr("Codec does not implement requested capability");
    case AOM_CODEC_UNSUP_BITSTREAM:
      return cstr("Bitstream not supported by this decoder");
    case AOM_CODEC_UNSUP_FEATURE:
      return cstr("Bitstream required feature not supported by this decoder");
    case AOM_CODEC_CORRUPT_FRAME: return cstr("Corrupt frame detected");
    case AOM_CODEC_INVALID_PARAM: return cstr("Invalid parameter");
    case AOM_CODEC_LIST_END: return cstr("End of iterated list");
  }

  return cstr("Unrecognized error code");
}

    internal static byte* aom_codec_error(aom_codec_ctx_t* ctx)
    {
  return ((ctx) != null) ? aom_codec_err_to_string(ctx->err)
               : aom_codec_err_to_string(AOM_CODEC_INVALID_PARAM);
}

    internal static byte* aom_codec_error_detail(aom_codec_ctx_t* ctx)
    {
  if ((ctx != null) && ((ctx->err) != 0))
    return ((ctx->priv) != null) ? ctx->priv->err_detail : ctx->err_detail;

  return null;
}

    internal static aom_codec_err_t aom_codec_destroy(aom_codec_ctx_t* ctx)
    {
  if (ctx == null) {
    return AOM_CODEC_INVALID_PARAM;
  }
  if (((ctx->iface) == null) || ((ctx->priv) == null)) {
    ctx->err = AOM_CODEC_ERROR;
    return AOM_CODEC_ERROR;
  }
  ctx->iface->destroy((aom_codec_alg_priv_t *)ctx->priv);
  ctx->iface = null;
  ctx->name = null;
  ctx->priv = null;
  ctx->err = AOM_CODEC_OK;
  return AOM_CODEC_OK;
}

    internal static aom_codec_caps_t aom_codec_get_caps(aom_codec_iface_t* iface)
    {
  return (iface != null) ? iface->caps : 0;
}

    internal static aom_codec_err_t aom_codec_control(aom_codec_ctx_t* ctx, int ctrl_id, va_list ap)
    {
  if (ctx == null) {
    return AOM_CODEC_INVALID_PARAM;
  }
  // Control ID must be non-zero.
  if (ctrl_id == 0) {
    ctx->err = AOM_CODEC_INVALID_PARAM;
    return AOM_CODEC_INVALID_PARAM;
  }
  if (((ctx->iface) == null) || ((ctx->priv) == null) || ((ctx->iface->ctrl_maps) == null)) {
    ctx->err = AOM_CODEC_ERROR;
    return AOM_CODEC_ERROR;
  }

  // "ctrl_maps" is an array of (control ID, function pointer) elements,
  // with CTRL_MAP_END as a sentinel.
  for (aom_codec_ctrl_fn_map_t* entry = ctx->iface->ctrl_maps;
       ((at_ctrl_map_end(entry)) == 0); ++entry) {
    if (entry->ctrl_id == ctrl_id) {
      ctx->err = entry->fn((aom_codec_alg_priv_t *)ctx->priv, ap);
      return ctx->err;
    }
  }
  ctx->err = AOM_CODEC_ERROR;
  ctx->priv->err_detail = cstr("Invalid control ID");
  return AOM_CODEC_ERROR;
}

    internal static aom_codec_err_t aom_codec_set_option(aom_codec_ctx_t* ctx, byte* name, byte* value)
    {
  if (ctx == null) {
    return AOM_CODEC_INVALID_PARAM;
  }
  if (((ctx->iface) == null) || ((ctx->priv) == null) || ((ctx->iface->set_option) == null)) {
    ctx->err = AOM_CODEC_ERROR;
    return AOM_CODEC_ERROR;
  }
  ctx->err =
      ctx->iface->set_option((aom_codec_alg_priv_t *)ctx->priv, name, value);
  return ctx->err;
}

    internal static void aom_internal_error_copy(aom_internal_error_info* info, aom_internal_error_info* src)
    {
  Debug.Assert(info != src);
  Debug.Assert((src->setjmp) == 0);

  if ((src->has_detail) == 0) {
    aom_internal_error(info, src->error_code, null);
  } else {
    aom_internal_error(info, src->error_code, "%s", Tab.ToStr(src->detail));
  }
}

    internal static void aom_merge_corrupted_flag(int* corrupted, int value)
    {
  *corrupted |= value;
}

    internal static byte* aom_obu_type_to_string(OBU_TYPE type)
    {
  switch (type) {
    case OBU_SEQUENCE_HEADER: return cstr("OBU_SEQUENCE_HEADER");
    case OBU_TEMPORAL_DELIMITER: return cstr("OBU_TEMPORAL_DELIMITER");
    case OBU_FRAME_HEADER: return cstr("OBU_FRAME_HEADER");
    case OBU_REDUNDANT_FRAME_HEADER: return cstr("OBU_REDUNDANT_FRAME_HEADER");
    case OBU_FRAME: return cstr("OBU_FRAME");
    case OBU_TILE_GROUP: return cstr("OBU_TILE_GROUP");
    case OBU_METADATA: return cstr("OBU_METADATA");
    case OBU_TILE_LIST: return cstr("OBU_TILE_LIST");
    case OBU_PADDING: return cstr("OBU_PADDING");
    default: break;
  }
  return cstr("<Invalid OBU Type>");
}
}

internal unsafe struct aom_codec_ctx_t
{
    public byte* name;
    public aom_codec_iface_t* iface;
    public aom_codec_err_t err;
    public byte* err_detail;
    public aom_codec_flags_t init_flags;
    public aom_codec_ctx_t_config config;
    public aom_codec_priv_t* priv;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct aom_codec_ctx_t_config
{
    [FieldOffset(0)] public aom_codec_dec_cfg_t* dec;
    [FieldOffset(0)] public void* raw;
}

internal static unsafe partial class aom_codec
{
    internal const int ARG_ERR_MSG_MAX_LEN = 200;   // common/args_helper.h

    // Hand-written: aom_codec.c's set_error, aom_set_error and aom_internal_error. C#'s
    // params stand for C's variable arguments, and an exception for its longjmp.
    private static void set_error(aom_internal_error_info* info, aom_codec_err_t error, string fmt, object[] ap)
    {
        info->error_code = error;
        info->has_detail = 0;
        if (fmt != null)
        {
            info->has_detail = 1;
            vsnprintf(info->detail, ARG_ERR_MSG_MAX_LEN - 1, fmt, ap);
            info->detail[ARG_ERR_MSG_MAX_LEN - 1] = 0;
        }
    }

    internal static void aom_set_error(aom_internal_error_info* info, aom_codec_err_t error, string fmt, params object[] args)
    {
        set_error(info, error, fmt, args);
        Debug.Assert(info->setjmp == 0);
    }

    internal static void aom_internal_error(aom_internal_error_info* info, aom_codec_err_t error, string fmt, params object[] args)
    {
        set_error(info, error, fmt, args);
        if (info->setjmp != 0)
        {
            throw new AomInternalError(info);
        }
    }
}
