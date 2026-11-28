//-----------------------------------------------------------------------------
// Filename: vpx_codec.cs
//
// Description: Port of:
//  - vpx/vpx_codec.h
//  - vpx/src/vpx_codec.c
// libvpx commit d1186e5b1.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libvpx LICENSE (BSD 3-Clause) and PATENTS
// files, reproduced in LIBVPX_LICENSE and LIBVPX_PATENTS.
//-----------------------------------------------------------------------------

/*
 *  Copyright (c) 2010 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vpx_codec
{
    // ---- vpx_codec.h ----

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
     * vpx_codec_dec_init() or vpx_codec_enc_init() and a pointer to the
     * algorithm's interface structure:
     *     <pre>
     *     my_app.c:
     *       extern vpx_codec_iface_t my_codec;
     *       {
     *           vpx_codec_ctx_t algo;
     *           int threads = 4;
     *           vpx_codec_dec_cfg_t cfg = { threads, 0, 0 };
     *           res = vpx_codec_dec_init(&algo, &my_codec, &cfg, 0);
     *       }
     *     </pre>
     *
     * Once initialized, the instance is manged using other functions from
     * the vpx_codec_* family.
     */

    /*!\brief Decorator indicating a function is deprecated */

    /*!\brief \copydoc #VPX_DEPRECATED */

    /*!\brief Decorator indicating a function is potentially unused */

    /*!\brief Current ABI version number
     *
     * \internal
     * If this file is altered in any way that changes the ABI, this value
     * must be bumped.  Examples include, but are not limited to, changing
     * types, removing or reassigning enums, adding/removing/rearranging
     * fields to structures
     */
    internal const int VPX_CODEC_ABI_VERSION = (4 + VPX_IMAGE_ABI_VERSION);

    /*!\brief Algorithm return codes */
    // enum vpx_codec_err_t
    internal const int VPX_CODEC_OK = 0;
    internal const int VPX_CODEC_ERROR = 1;
    internal const int VPX_CODEC_MEM_ERROR = 2;
    internal const int VPX_CODEC_ABI_MISMATCH = 3;
    internal const int VPX_CODEC_INCAPABLE = 4;
    internal const int VPX_CODEC_UNSUP_BITSTREAM = 5;
    internal const int VPX_CODEC_UNSUP_FEATURE = 6;
    internal const int VPX_CODEC_CORRUPT_FRAME = 7;
    internal const int VPX_CODEC_INVALID_PARAM = 8;
    internal const int VPX_CODEC_LIST_END = 9;

    /*! \brief Codec capabilities bitfield
     *
     *  Each codec advertises the capabilities it supports as part of its
     *  ::vpx_codec_iface_t interface structure. Capabilities are extra interfaces
     *  or functionality, and are not required to be supported.
     *
     *  The available flags are specified by VPX_CODEC_CAP_* defines.
     */
    internal const int VPX_CODEC_CAP_DECODER = 0x1;
    internal const int VPX_CODEC_CAP_ENCODER = 0x2;

    /*! Can support images at greater than 8 bitdepth.
     */
    internal const int VPX_CODEC_CAP_HIGHBITDEPTH = 0x4;

    /*! \brief Initialization-time Feature Enabling
     *
     *  Certain codec features must be known at initialization time, to allow for
     *  proper memory allocation.
     *
     *  The available flags are specified by VPX_CODEC_USE_* defines.
     */

    /*!\brief Codec interface structure.
     *
     * Contains function pointers and other data private to the codec
     * implementation. This structure is opaque to the application.
     */

    /*!\brief Codec private data structure.
     *
     * Contains data private to the codec implementation. This structure is opaque
     * to the application.
     */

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
    // enum vpx_bit_depth_t
    internal const int VPX_BITS_8 = 8;
    internal const int VPX_BITS_10 = 10;
    internal const int VPX_BITS_12 = 12;

    /*
     * Library Version Number Interface
     *
     * For example, see the following sample return values:
     *     vpx_codec_version()           (1<<16 | 2<<8 | 3)
     *     vpx_codec_version_str()       "v1.2.3-rc1-16-gec6a1ba"
     *     vpx_codec_version_extra_str() "rc1-16-gec6a1ba"
     */

    /*!\brief Return the version information (as an integer)
     *
     * Returns a packed encoding of the library version number. This will only
     * include
     * the major.minor.patch component of the version number. Note that this encoded
     * value should be accessed through the macros provided, as the encoding may
     * change
     * in the future.
     *
     */

    /*!\brief Return the version major number */

    /*!\brief Return the version minor number */

    /*!\brief Return the version patch number */

    /*!\brief Return the version information (as a string)
     *
     * Returns a printable string containing the full library version number. This
     * may
     * contain additional text following the three digit version number, as to
     * indicate
     * release candidates, prerelease versions, etc.
     *
     */

    /*!\brief Return the version information (as a string)
     *
     * Returns a printable "extra string". This is the component of the string
     * returned
     * by vpx_codec_version_str() following the three digit version number.
     *
     */

    /*!\brief Return the build configuration
     *
     * Returns a printable string containing an encoded version of the build
     * configuration. This may be useful to vpx support.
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
     * vpx_codec_* function call (except vpx_codec_error and
     * vpx_codec_error_detail) on the codec context.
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
     * \retval #VPX_CODEC_OK
     *     The codec instance has been destroyed.
     * \retval #VPX_CODEC_INVALID_PARAM
     *     ctx is a null pointer.
     * \retval #VPX_CODEC_ERROR
     *     Codec context not initialized.
     */

    /*!\brief Get the capabilities of an algorithm.
     *
     * Retrieves the capabilities bitfield from the algorithm's interface.
     *
     * \param[in] iface   Pointer to the algorithm interface
     *
     */

    /*!\brief Control algorithm
     *
     * This function is used to exchange algorithm specific data with the codec
     * instance. This can be used to implement features specific to a particular
     * algorithm.
     *
     * This wrapper function dispatches the request to the helper function
     * associated with the given ctrl_id. It tries to call this function
     * transparently, but will return #VPX_CODEC_ERROR if the request could not
     * be dispatched.
     *
     * Note that this function should not be used directly. Call the
     * #vpx_codec_control wrapper macro instead.
     *
     * \param[in]     ctx              Pointer to this instance's context
     * \param[in]     ctrl_id          Algorithm specific control identifier
     *
     * \retval #VPX_CODEC_OK
     *     The control request was processed.
     * \retval #VPX_CODEC_ERROR
     *     The control request was not processed.
     * \retval #VPX_CODEC_INVALID_PARAM
     *     The data was not valid.
     */

    /*!\brief vpx_codec_control wrapper macro
     *
     * This macro allows for type safe conversions across the variadic parameter
     * to vpx_codec_control_().
     *
     * \internal
     * It works by dispatching the call to the control function through a wrapper
     * function named with the id parameter.
     */

    /*!\brief vpx_codec_control type definition macro
     *
     * This macro allows for type safe conversions across the variadic parameter
     * to vpx_codec_control_(). It defines the type of the argument for a given
     * control identifier.
     *
     * \internal
     * It defines a static function with
     * the correctly typed arguments as a wrapper to the type-unsafe internal
     * function.
     */

    /*!\brief vpx_codec_control deprecated type definition macro
     *
     * Like #VPX_CTRL_USE_TYPE, but indicates that the specified control is
     * deprecated and should not be used. Consult the documentation for your
     * codec for more information.
     *
     * \internal
     * It defines a static function with the correctly typed arguments as a
     * wrapper to the type-unsafe internal function.
     */

    /*!\brief vpx_codec_control void type definition macro
     *
     * This macro allows for type safe conversions across the variadic parameter
     * to vpx_codec_control_(). It indicates that a given control identifier takes
     * no argument.
     *
     * \internal
     * It defines a static function without a data argument as a wrapper to the
     * type-unsafe internal function.
     */

    /*!@} - end defgroup codec*/

    // ---- vpx_codec.c ----

    /*!\file
     * \brief Provides the high level interface to wrap decoder algorithms.
     *
     */

    // vpx_version.h (libvpx v1.14.0).
    internal const int VERSION_MAJOR = 1;
    internal const int VERSION_MINOR = 14;
    internal const int VERSION_PATCH = 0;
    internal const int VERSION_PACKED = (VERSION_MAJOR << 16) | (VERSION_MINOR << 8) | VERSION_PATCH;

    internal static int vpx_codec_version()
    { return VERSION_PACKED; }

    internal static byte* vpx_codec_version_str()
    { return cstr("v1.14.0"); }

    internal static byte* vpx_codec_version_extra_str()
    { return cstr(""); }

    internal static byte* vpx_codec_iface_name(vpx_codec_iface_t* iface)
    {
  return iface != null ? iface->name : cstr("<invalid interface>");
}

    internal static byte* vpx_codec_err_to_string(vpx_codec_err_t err)
    {
  switch (err) {
    case VPX_CODEC_OK: return cstr("Success");
    case VPX_CODEC_ERROR: return cstr("Unspecified internal error");
    case VPX_CODEC_MEM_ERROR: return cstr("Memory allocation error");
    case VPX_CODEC_ABI_MISMATCH: return cstr("ABI version mismatch");
    case VPX_CODEC_INCAPABLE:
      return cstr("Codec does not implement requested capability");
    case VPX_CODEC_UNSUP_BITSTREAM:
      return cstr("Bitstream not supported by this decoder");
    case VPX_CODEC_UNSUP_FEATURE:
      return cstr("Bitstream required feature not supported by this decoder");
    case VPX_CODEC_CORRUPT_FRAME: return cstr("Corrupt frame detected");
    case VPX_CODEC_INVALID_PARAM: return cstr("Invalid parameter");
    case VPX_CODEC_LIST_END: return cstr("End of iterated list");
  }

  return cstr("Unrecognized error code");
}

    internal static byte* vpx_codec_error(vpx_codec_ctx_t* ctx)
    {
  return (ctx) != null ? vpx_codec_err_to_string(ctx->err)
               : vpx_codec_err_to_string(VPX_CODEC_INVALID_PARAM);
}

    internal static byte* vpx_codec_error_detail(vpx_codec_ctx_t* ctx)
    {
  if (ctx != null && (ctx->err) != 0)
    return (ctx->priv) != null ? ctx->priv->err_detail : ctx->err_detail;

  return null;
}

    internal static vpx_codec_err_t vpx_codec_destroy(vpx_codec_ctx_t* ctx)
    {
  vpx_codec_err_t res;

  if (ctx == null)
    res = VPX_CODEC_INVALID_PARAM;
  else if ((ctx->iface) == null || (ctx->priv) == null)
    res = VPX_CODEC_ERROR;
  else {
    ctx->iface->destroy((vpx_codec_alg_priv_t *)ctx->priv);

    ctx->iface = null;
    ctx->name = null;
    ctx->priv = null;
    res = VPX_CODEC_OK;
  }

  return ((ctx) != null ? ((ctx)->err = ( res)) : ( res));
}

    internal static vpx_codec_caps_t vpx_codec_get_caps(vpx_codec_iface_t* iface)
    {
  return iface != null ? iface->caps : 0;
}

    /// <summary>C's variadic vpx_codec_control_(ctx, ctrl_id, ...): every control
    /// takes exactly one argument (an int or a pointer), which the port passes
    /// as the nint "va_list" the control functions va_arg once.</summary>
    internal static vpx_codec_err_t vpx_codec_control_(vpx_codec_ctx_t* ctx, int ctrl_id, nint data)
    {
  vpx_codec_err_t res;

  if (ctx == null || ctrl_id == 0)
    res = VPX_CODEC_INVALID_PARAM;
  else if ((ctx->iface) == null || (ctx->priv) == null || (ctx->iface->ctrl_maps) == null)
    res = VPX_CODEC_ERROR;
  else {
    vpx_codec_ctrl_fn_map_t* entry;

    res = VPX_CODEC_INCAPABLE;

    for (entry = ctx->iface->ctrl_maps; (entry->fn) != null; entry++) {
      if ((entry->ctrl_id) == 0 || entry->ctrl_id == ctrl_id) {
        res = entry->fn((vpx_codec_alg_priv_t *)ctx->priv, data);
        break;
      }
    }
  }

  return ((ctx) != null ? ((ctx)->err = ( res)) : ( res));
}

    /// <summary>C: records the error and, when info->setjmp is set, longjmps to
    /// info->jmp. The port throws VpxInternalError instead; the try/catch that
    /// replaced each setjmp catches only the errors raised on its own info.</summary>
    internal static void vpx_internal_error(vpx_internal_error_info* info, vpx_codec_err_t error, string fmt, params object[] args)
    {
  info->error_code = error;
  info->has_detail = 0;

  if (fmt != null) {
    int sz = 80;   // sizeof(info->detail)

    info->has_detail = 1;
    crt.vsnprintf(info->detail, sz - 1, fmt, args);
    info->detail[sz - 1] = (byte)'\0';
  }

  if (info->setjmp != 0) throw new VpxInternalError(info);
}
}

internal unsafe struct vpx_codec_ctx_t
{
    public byte* name;
    public vpx_codec_iface_t* iface;
    public vpx_codec_err_t err;
    public byte* err_detail;
    public vpx_codec_flags_t init_flags;
    public vpx_codec_ctx_t_config config;
    public vpx_codec_priv_t* priv;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct vpx_codec_ctx_t_config
{
    [FieldOffset(0)] public vpx_codec_dec_cfg_t* dec;
    [FieldOffset(0)] public vpx_codec_enc_cfg_t* enc;
    [FieldOffset(0)] public void* raw;
}
