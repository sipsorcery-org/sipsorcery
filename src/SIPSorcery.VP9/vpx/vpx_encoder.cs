//-----------------------------------------------------------------------------
// Filename: vpx_encoder.cs
//
// Description: Port of:
//  - vpx/vpx_encoder.h
//  - vpx/src/vpx_encoder.c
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

internal static unsafe partial class vpx_encoder
{
    // ---- vpx_encoder.h ----

    /*!\defgroup encoder Encoder Algorithm Interface
     * \ingroup codec
     * This abstraction allows applications using this encoder to easily support
     * multiple video formats with minimal code duplication. This section describes
     * the interface common to all encoders.
     * @{
     */

    /*!\file
     * \brief Describes the encoder algorithm interface to applications.
     *
     * This file describes the interface between an application and a
     * video encoder algorithm.
     *
     */

    /*! Temporal Scalability: Maximum length of the sequence defining frame
     * layer membership
     */
    internal const int VPX_TS_MAX_PERIODICITY = 16;

    /*! Temporal Scalability: Maximum number of coding layers */
    internal const int VPX_TS_MAX_LAYERS = 5;

    /*! Temporal+Spatial Scalability: Maximum number of coding layers */
    internal const int VPX_MAX_LAYERS = 12;

    /*! Spatial Scalability: Maximum number of coding layers */
    internal const int VPX_SS_MAX_LAYERS = 5;

    /*! Spatial Scalability: Default number of coding layers */
    internal const int VPX_SS_DEFAULT_LAYERS = 1;

    /*!\brief Current ABI version number
     *
     * \internal
     * If this file is altered in any way that changes the ABI, this value
     * must be bumped.  Examples include, but are not limited to, changing
     * types, removing or reassigning enums, adding/removing/rearranging
     * fields to structures
     *
     * \note
     * VPX_ENCODER_ABI_VERSION has a VPX_EXT_RATECTRL_ABI_VERSION component
     * because the VP9E_SET_EXTERNAL_RATE_CONTROL codec control uses
     * vpx_rc_funcs_t.
     */
    internal const int VPX_ENCODER_ABI_VERSION = (18 + VPX_CODEC_ABI_VERSION +     VPX_EXT_RATECTRL_ABI_VERSION);

    /*! \brief Encoder capabilities bitfield
     *
     *  Each encoder advertises the capabilities it supports as part of its
     *  ::vpx_codec_iface_t interface structure. Capabilities are extra
     *  interfaces or functionality, and are not required to be supported
     *  by an encoder.
     *
     *  The available flags are specified by VPX_CODEC_CAP_* defines.
     */
    internal const int VPX_CODEC_CAP_PSNR = 0x10000;

    /*! Can output one partition at a time. Each partition is returned in its
     *  own VPX_CODEC_CX_FRAME_PKT, with the FRAME_IS_FRAGMENT flag set for
     *  every partition but the last. In this mode all frames are always
     *  returned partition by partition.
     */
    internal const int VPX_CODEC_CAP_OUTPUT_PARTITION = 0x20000;

    /*! \brief Initialization-time Feature Enabling
     *
     *  Certain codec features must be known at initialization time, to allow
     *  for proper memory allocation.
     *
     *  The available flags are specified by VPX_CODEC_USE_* defines.
     */
    internal const int VPX_CODEC_USE_PSNR = 0x10000;
    /*!\brief Make the encoder output one  partition at a time. */
    internal const int VPX_CODEC_USE_OUTPUT_PARTITION = 0x20000;
    internal const int VPX_CODEC_USE_HIGHBITDEPTH = 0x40000;

    /*!\brief Generic fixed size buffer structure
     *
     * This structure is able to hold a reference to any fixed size buffer.
     */
    /**< alias for struct vpx_fixed_buf */

    /*!\brief Time Stamp Type
     *
     * An integer, which when multiplied by the stream's time base, provides
     * the absolute time of a sample.
     */

    /*!\brief Compressed Frame Flags
     *
     * This type represents a bitfield containing information about a compressed
     * frame that may be useful to an application. The most significant 16 bits
     * can be used by an algorithm to provide additional detail, for example to
     * support frame types that are codec specific (MPEG-1 D-frames for example)
     */
    internal const uint VPX_FRAME_IS_KEY = 0x1u;
    /*!\brief frame can be dropped without affecting the stream (no future frame
     * depends on this one) */
    internal const uint VPX_FRAME_IS_DROPPABLE = 0x2u;
    /*!\brief frame should be decoded but will not be shown */
    internal const uint VPX_FRAME_IS_INVISIBLE = 0x4u;
    /*!\brief this is a fragment of the encoded frame */
    internal const uint VPX_FRAME_IS_FRAGMENT = 0x8u;

    /*!\brief Error Resilient flags
     *
     * These flags define which error resilient features to enable in the
     * encoder. The flags are specified through the
     * vpx_codec_enc_cfg::g_error_resilient variable.
     */
    /*!\brief Improve resiliency against losses of whole frames */
    internal const uint VPX_ERROR_RESILIENT_DEFAULT = 0x1u;
    /*!\brief The frame partitions are independently decodable by the bool decoder,
     * meaning that partitions can be decoded even though earlier partitions have
     * been lost. Note that intra prediction is still done over the partition
     * boundary.
     * \note This is only supported by VP8.*/
    internal const uint VPX_ERROR_RESILIENT_PARTITIONS = 0x2u;

    /*!\brief Encoder output packet variants
     *
     * This enumeration lists the different kinds of data packets that can be
     * returned by calls to vpx_codec_get_cx_data(). Algorithms \ref MAY
     * extend this list to provide additional functionality.
     */
    // enum vpx_codec_cx_pkt_kind
    internal const int VPX_CODEC_CX_FRAME_PKT = 0;
    internal const int VPX_CODEC_STATS_PKT = 1;
    internal const int VPX_CODEC_FPMB_STATS_PKT = 2;
    internal const int VPX_CODEC_PSNR_PKT = 3;
    internal const int VPX_CODEC_CUSTOM_PKT = 256;

    /*!\brief Encoder output packet
     *
     * This structure contains the different kinds of output data the encoder
     * may produce while compressing a frame.
     */



    /**< alias for struct vpx_codec_cx_pkt */

    /*!\brief Encoder return output buffer callback
     *
     * This callback function, when registered, returns with packets when each
     * spatial layer is encoded.
     */

    /*!\brief Callback function pointer / user data pair storage */

    /*!\brief Rational Number
     *
     * This structure holds a fractional value.
     */
    /**< alias for struct vpx_rational */

    /*!\brief Multi-pass Encoding Pass */
    // enum vpx_enc_pass
    internal const int VPX_RC_ONE_PASS = 0;
    internal const int VPX_RC_FIRST_PASS = 1;
    internal const int VPX_RC_LAST_PASS = 2;

    /*!\brief Rate control mode */
    // enum vpx_rc_mode
    internal const int VPX_VBR = 0;
    internal const int VPX_CBR = 1;
    internal const int VPX_CQ = 2;
    internal const int VPX_Q = 3;

    /*!\brief Keyframe placement mode.
     *
     * This enumeration determines whether keyframes are placed automatically by
     * the encoder or whether this behavior is disabled. Older releases of this
     * SDK were implemented such that VPX_KF_FIXED meant keyframes were disabled.
     * This name is confusing for this behavior, so the new symbols to be used
     * are VPX_KF_AUTO and VPX_KF_DISABLED.
     */
    // enum vpx_kf_mode
    internal const int VPX_KF_FIXED = 0;
    internal const int VPX_KF_AUTO = 1;
    internal const int VPX_KF_DISABLED = 0;

    /*!\brief Encoded Frame Flags
     *
     * This type indicates a bitfield to be passed to vpx_codec_encode(), defining
     * per-frame boolean values. By convention, bits common to all codecs will be
     * named VPX_EFLAG_*, and bits specific to an algorithm will be named
     * /algo/_eflag_*. The lower order 16 bits are reserved for common use.
     */
    internal const int VPX_EFLAG_FORCE_KF = (1 << 0);

    /*!\brief Encoder configuration structure
     *
     * This structure contains the encoder settings that have common representations
     * across all codecs. This doesn't imply that all codecs support all features,
     * however.
     */
    /**< alias for struct vpx_codec_enc_cfg */

    /*!\brief  vp9 svc extra configure parameters
     *
     * This defines max/min quantizers and scale factors for each layer
     *
     */

    /*!\brief Initialize an encoder instance
     *
     * Initializes an encoder context using the given interface. Applications
     * should call the vpx_codec_enc_init convenience macro instead of this
     * function directly, to ensure that the ABI version number parameter
     * is properly initialized.
     *
     * If the library was configured with --disable-multithread, this call
     * is not thread safe and should be guarded with a lock if being used
     * in a multithreaded context.
     *
     * If vpx_codec_enc_init_ver() fails, it is not necessary to call
     * vpx_codec_destroy() on the encoder context.
     *
     * \param[in]    ctx     Pointer to this instance's context.
     * \param[in]    iface   Pointer to the algorithm interface to use.
     * \param[in]    cfg     Configuration to use, if known. May be NULL.
     * \param[in]    flags   Bitfield of VPX_CODEC_USE_* flags
     * \param[in]    ver     ABI version number. Must be set to
     *                       VPX_ENCODER_ABI_VERSION
     * \retval #VPX_CODEC_OK
     *     The decoder algorithm initialized.
     * \retval #VPX_CODEC_MEM_ERROR
     *     Memory allocation failed.
     */

    /*!\brief Convenience macro for vpx_codec_enc_init_ver()
     *
     * Ensures the ABI version parameter is properly set.
     */

    /*!\brief Initialize multi-encoder instance
     *
     * Initializes multi-encoder context using the given interface.
     * Applications should call the vpx_codec_enc_init_multi convenience macro
     * instead of this function directly, to ensure that the ABI version number
     * parameter is properly initialized.
     *
     * \param[in]    ctx     Pointer to this instance's context.
     * \param[in]    iface   Pointer to the algorithm interface to use.
     * \param[in]    cfg     Configuration to use, if known. May be NULL.
     * \param[in]    num_enc Total number of encoders.
     * \param[in]    flags   Bitfield of VPX_CODEC_USE_* flags
     * \param[in]    dsf     Pointer to down-sampling factors.
     * \param[in]    ver     ABI version number. Must be set to
     *                       VPX_ENCODER_ABI_VERSION
     * \retval #VPX_CODEC_OK
     *     The encoder algorithm has been initialized.
     * \retval #VPX_CODEC_MEM_ERROR
     *     Memory allocation failed.
     */

    /*!\brief Convenience macro for vpx_codec_enc_init_multi_ver()
     *
     * Ensures the ABI version parameter is properly set.
     */

    /*!\brief Get a default configuration
     *
     * Initializes a encoder configuration structure with default values. Supports
     * the notion of "usages" so that an algorithm may offer different default
     * settings depending on the user's intended goal. This function \ref SHOULD
     * be called by all applications to initialize the configuration structure
     * before specializing the configuration with application specific values.
     *
     * \param[in]    iface     Pointer to the algorithm interface to use.
     * \param[out]   cfg       Configuration buffer to populate.
     * \param[in]    usage     Must be set to 0.
     *
     * \retval #VPX_CODEC_OK
     *     The configuration was populated.
     * \retval #VPX_CODEC_INCAPABLE
     *     Interface is not an encoder interface.
     * \retval #VPX_CODEC_INVALID_PARAM
     *     A parameter was NULL, or the usage value was not recognized.
     */

    /*!\brief Set or change configuration
     *
     * Reconfigures an encoder instance according to the given configuration.
     *
     * \param[in]    ctx     Pointer to this instance's context
     * \param[in]    cfg     Configuration buffer to use
     *
     * \retval #VPX_CODEC_OK
     *     The configuration was populated.
     * \retval #VPX_CODEC_INCAPABLE
     *     Interface is not an encoder interface.
     * \retval #VPX_CODEC_INVALID_PARAM
     *     A parameter was NULL, or the usage value was not recognized.
     */

    /*!\brief Get global stream headers
     *
     * Retrieves a stream level global header packet, if supported by the codec.
     *
     * \li VP8: Unsupported
     * \li VP9: Returns a buffer of <tt>ID (1 byte)|Length (1 byte)|Length
     * bytes</tt> values. The function should be called after encoding to retrieve
     * the most accurate information.
     *
     * \param[in]    ctx     Pointer to this instance's context
     *
     * \retval NULL
     *     Encoder does not support global header
     * \retval Non-NULL
     *     Pointer to buffer containing global header packet. The buffer pointer
     *     and its contents are only valid for the lifetime of \a ctx. The contents
     *     may change in subsequent calls to the function.
     * \sa
     * https://www.webmproject.org/docs/container/#vp9-codec-feature-metadata-codecprivate
     */

    /*!\brief Encode Deadline
     *
     * This type indicates a deadline, in microseconds, to be passed to
     * vpx_codec_encode().
     */
    /*!\brief deadline parameter analogous to VPx REALTIME mode. */
    internal const uint VPX_DL_REALTIME = 1U;
    /*!\brief deadline parameter analogous to  VPx GOOD QUALITY mode. */
    internal const uint VPX_DL_GOOD_QUALITY = 1000000U;
    /*!\brief deadline parameter analogous to VPx BEST QUALITY mode. */
    internal const uint VPX_DL_BEST_QUALITY = 0U;
    /*!\brief Encode a frame
     *
     * Encodes a video frame at the given "presentation time." The presentation
     * time stamp (PTS) \ref MUST be strictly increasing.
     *
     * The encoder supports the notion of a soft real-time deadline. Given a
     * non-zero value to the deadline parameter, the encoder will make a "best
     * effort" guarantee to  return before the given time slice expires. It is
     * implicit that limiting the available time to encode will degrade the
     * output quality. The encoder can be given an unlimited time to produce the
     * best possible frame by specifying a deadline of '0'. This deadline
     * supersedes the VPx notion of "best quality, good quality, realtime".
     * Applications that wish to map these former settings to the new deadline
     * based system can use the symbols #VPX_DL_REALTIME, #VPX_DL_GOOD_QUALITY,
     * and #VPX_DL_BEST_QUALITY.
     *
     * When the last frame has been passed to the encoder, this function should
     * continue to be called, with the img parameter set to NULL. This will
     * signal the end-of-stream condition to the encoder and allow it to encode
     * any held buffers. Encoding is complete when vpx_codec_encode() is called
     * and vpx_codec_get_cx_data() returns no data.
     *
     * \param[in]    ctx       Pointer to this instance's context
     * \param[in]    img       Image data to encode, NULL to flush.
     *                         Encoding sample values outside the range
     *                         [0..(1<<img->bit_depth)-1] is undefined behavior.
     * \param[in]    pts       Presentation time stamp, in timebase units.
     * \param[in]    duration  Duration to show frame, in timebase units.
     * \param[in]    flags     Flags to use for encoding this frame.
     * \param[in]    deadline  Time to spend encoding, in microseconds. (0=infinite)
     *
     * \retval #VPX_CODEC_OK
     *     The configuration was populated.
     * \retval #VPX_CODEC_INCAPABLE
     *     Interface is not an encoder interface.
     * \retval #VPX_CODEC_INVALID_PARAM
     *     A parameter was NULL, the image format is unsupported, etc.
     */

    /*!\brief Set compressed data output buffer
     *
     * Sets the buffer that the codec should output the compressed data
     * into. This call effectively sets the buffer pointer returned in the
     * next VPX_CODEC_CX_FRAME_PKT packet. Subsequent packets will be
     * appended into this buffer. The buffer is preserved across frames,
     * so applications must periodically call this function after flushing
     * the accumulated compressed data to disk or to the network to reset
     * the pointer to the buffer's head.
     *
     * `pad_before` bytes will be skipped before writing the compressed
     * data, and `pad_after` bytes will be appended to the packet. The size
     * of the packet will be the sum of the size of the actual compressed
     * data, pad_before, and pad_after. The padding bytes will be preserved
     * (not overwritten).
     *
     * Note that calling this function does not guarantee that the returned
     * compressed data will be placed into the specified buffer. In the
     * event that the encoded data will not fit into the buffer provided,
     * the returned packet \ref MAY point to an internal buffer, as it would
     * if this call were never used. In this event, the output packet will
     * NOT have any padding, and the application must free space and copy it
     * to the proper place. This is of particular note in configurations
     * that may output multiple packets for a single encoded frame (e.g., lagged
     * encoding) or if the application does not reset the buffer periodically.
     *
     * Applications may restore the default behavior of the codec providing
     * the compressed data buffer by calling this function with a NULL
     * buffer.
     *
     * Applications \ref MUSTNOT call this function during iteration of
     * vpx_codec_get_cx_data().
     *
     * \param[in]    ctx         Pointer to this instance's context
     * \param[in]    buf         Buffer to store compressed data into
     * \param[in]    pad_before  Bytes to skip before writing compressed data
     * \param[in]    pad_after   Bytes to skip after writing compressed data
     *
     * \retval #VPX_CODEC_OK
     *     The buffer was set successfully.
     * \retval #VPX_CODEC_INVALID_PARAM
     *     A parameter was NULL, the image format is unsupported, etc.
     *
     * \note
     * `duration` and `deadline` are of the unsigned long type, which can be 32
     * or 64 bits. `duration` and `deadline` must be less than or equal to
     * UINT32_MAX so that their ranges are independent of the size of unsigned
     * long.
     */

    /*!\brief Encoded data iterator
     *
     * Iterates over a list of data packets to be passed from the encoder to the
     * application. The different kinds of packets available are enumerated in
     * #vpx_codec_cx_pkt_kind.
     *
     * #VPX_CODEC_CX_FRAME_PKT packets should be passed to the application's
     * muxer. Multiple compressed frames may be in the list.
     * #VPX_CODEC_STATS_PKT packets should be appended to a global buffer.
     *
     * The application \ref MUST silently ignore any packet kinds that it does
     * not recognize or support.
     *
     * The data buffers returned from this function are only guaranteed to be
     * valid until the application makes another call to any vpx_codec_* function.
     *
     * \param[in]     ctx      Pointer to this instance's context
     * \param[in,out] iter     Iterator storage, initialized to NULL
     *
     * \return Returns a pointer to an output data packet (compressed frame data,
     *         two-pass statistics, etc.) or NULL to signal end-of-list.
     *
     */

    /*!\brief Get Preview Frame
     *
     * Returns an image that can be used as a preview. Shows the image as it would
     * exist at the decompressor. The application \ref MUST NOT write into this
     * image buffer.
     *
     * \param[in]     ctx      Pointer to this instance's context
     *
     * \return Returns a pointer to a preview image, or NULL if no image is
     *         available.
     *
     */

    /*!@} - end defgroup encoder*/

    // ---- vpx_encoder.c ----

    /*!\file
     * \brief Provides the high level interface to wrap encoder algorithms.
     *
     */

    private static vpx_codec_alg_priv_t* get_alg_priv(vpx_codec_ctx_t* ctx)
    {
  return (vpx_codec_alg_priv_t *)ctx->priv;
}

    internal static vpx_codec_err_t vpx_codec_enc_init_ver(vpx_codec_ctx_t* ctx, vpx_codec_iface_t* iface, vpx_codec_enc_cfg_t* cfg, vpx_codec_flags_t flags, int ver)
    {
  vpx_codec_err_t res;

  if (ver != VPX_ENCODER_ABI_VERSION)
    res = VPX_CODEC_ABI_MISMATCH;
  else if ((ctx == null) || (iface == null) || (cfg == null))
    res = VPX_CODEC_INVALID_PARAM;
  else if (iface->abi_version != VPX_CODEC_INTERNAL_ABI_VERSION)
    res = VPX_CODEC_ABI_MISMATCH;
  else if ((iface->caps & VPX_CODEC_CAP_ENCODER) == 0)
    res = VPX_CODEC_INCAPABLE;
  else if (((flags & VPX_CODEC_USE_PSNR) != 0) && ((iface->caps & VPX_CODEC_CAP_PSNR) == 0))
    res = VPX_CODEC_INCAPABLE;
  else if (((flags & VPX_CODEC_USE_OUTPUT_PARTITION) != 0) &&
           ((iface->caps & VPX_CODEC_CAP_OUTPUT_PARTITION) == 0))
    res = VPX_CODEC_INCAPABLE;
  else {
    ctx->iface = iface;
    ctx->name = iface->name;
    ctx->priv = null;
    ctx->init_flags = flags;
    ctx->config.enc = cfg;
    res = ctx->iface->init(ctx, null);

    if (res != 0) {
      // IMPORTANT: ctx->priv->err_detail must be null or point to a string
      // that remains valid after ctx->priv is destroyed, such as a C string
      // literal. This makes it safe to call vpx_codec_error_detail() after
      // vpx_codec_enc_init_ver() failed.
      ctx->err_detail = ((ctx->priv) != null) ? ctx->priv->err_detail : null;
      vpx_codec_destroy(ctx);
    }
  }

  return (((ctx) != null) ? ((ctx)->err = ( res)) : ( res));
}

    internal static vpx_codec_err_t vpx_codec_enc_init_multi_ver(vpx_codec_ctx_t* ctx, vpx_codec_iface_t* iface, vpx_codec_enc_cfg_t* cfg, int num_enc, vpx_codec_flags_t flags, vpx_rational_t* dsf, int ver)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;

  if (ver != VPX_ENCODER_ABI_VERSION)
    res = VPX_CODEC_ABI_MISMATCH;
  else if ((ctx == null) || (iface == null) || (cfg == null) || (num_enc > 16 || num_enc < 1))
    res = VPX_CODEC_INVALID_PARAM;
  else if (iface->abi_version != VPX_CODEC_INTERNAL_ABI_VERSION)
    res = VPX_CODEC_ABI_MISMATCH;
  else if ((iface->caps & VPX_CODEC_CAP_ENCODER) == 0)
    res = VPX_CODEC_INCAPABLE;
  else if (((flags & VPX_CODEC_USE_PSNR) != 0) && ((iface->caps & VPX_CODEC_CAP_PSNR) == 0))
    res = VPX_CODEC_INCAPABLE;
  else if (((flags & VPX_CODEC_USE_OUTPUT_PARTITION) != 0) &&
           ((iface->caps & VPX_CODEC_CAP_OUTPUT_PARTITION) == 0))
    res = VPX_CODEC_INCAPABLE;
  else {
    int i;
    void* mem_loc = null;

    if (iface->enc.mr_get_mem_loc == null) return VPX_CODEC_INCAPABLE;

    if ((res = iface->enc.mr_get_mem_loc(cfg, &mem_loc)) == 0) {
      for (i = 0; i < num_enc; i++) {
        vpx_codec_priv_enc_mr_cfg_t mr_cfg;

        /* Validate down-sampling factor. */
        if (dsf->num < 1 || dsf->num > 4096 || dsf->den < 1 ||
            dsf->den > dsf->num) {
          res = VPX_CODEC_INVALID_PARAM;
        } else {
          mr_cfg.mr_low_res_mode_info = mem_loc;
          mr_cfg.mr_total_resolutions = (uint)num_enc;
          mr_cfg.mr_encoder_id = (uint)(num_enc - 1 - i);
          mr_cfg.mr_down_sampling_factor.num = dsf->num;
          mr_cfg.mr_down_sampling_factor.den = dsf->den;

          ctx->iface = iface;
          ctx->name = iface->name;
          ctx->priv = null;
          ctx->init_flags = flags;
          ctx->config.enc = cfg;
          res = ctx->iface->init(ctx, &mr_cfg);
        }

        if (res != 0) {
          byte* error_detail = ((ctx->priv) != null) ? ctx->priv->err_detail : null;
          /* Destroy current ctx */
          ctx->err_detail = error_detail;
          vpx_codec_destroy(ctx);

          /* Destroy already allocated high-level ctx */
          while (i != 0) {
            ctx--;
            ctx->err_detail = error_detail;
            vpx_codec_destroy(ctx);
            i--;
          }
          return (((ctx) != null) ? ((ctx)->err = ( res)) : ( res));
        }
        ctx++;
        cfg++;
        dsf++;
      }
      ctx--;
    }
  }

  return (((ctx) != null) ? ((ctx)->err = ( res)) : ( res));
}

    internal static vpx_codec_err_t vpx_codec_enc_config_default(vpx_codec_iface_t* iface, vpx_codec_enc_cfg_t* cfg, uint usage)
    {
  vpx_codec_err_t res;

  if ((iface == null) || (cfg == null) || usage != 0)
    res = VPX_CODEC_INVALID_PARAM;
  else if ((iface->caps & VPX_CODEC_CAP_ENCODER) == 0)
    res = VPX_CODEC_INCAPABLE;
  else {
    Debug.Assert(iface->enc.cfg_map_count == 1);
    *cfg = iface->enc.cfg_maps->cfg;
    res = VPX_CODEC_OK;
  }

  return res;
}

    private static void FLOATING_POINT_INIT()
    {}
    private static void FLOATING_POINT_RESTORE()
    {}

    internal static vpx_codec_err_t vpx_codec_encode(vpx_codec_ctx_t* ctx, vpx_image_t* img, vpx_codec_pts_t pts, uint duration, vpx_enc_frame_flags_t flags, vpx_enc_deadline_t deadline)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;

  if ((ctx == null) || ((img != null) && (duration == 0)))
    res = VPX_CODEC_INVALID_PARAM;
  else if (((ctx->iface) == null) || ((ctx->priv) == null))
    res = VPX_CODEC_ERROR;
  else if ((ctx->iface->caps & VPX_CODEC_CAP_ENCODER) == 0)
    res = VPX_CODEC_INCAPABLE;
  else {
    uint num_enc = ctx->priv->enc.total_encoders;

    /* Execute in a normalized floating point environment, if the platform
     * requires it.
     */
    FLOATING_POINT_INIT();

    if (num_enc == 1)
      res = ctx->iface->enc.encode(get_alg_priv(ctx), img, pts, duration, flags,
                                   deadline);
    else {
      /* Multi-resolution encoding:
       * Encode multi-levels in reverse order. For example,
       * if mr_total_resolutions = 3, first encode level 2,
       * then encode level 1, and finally encode level 0.
       */
      int i;

      ctx += num_enc - 1;
      if (img != null) img += num_enc - 1;

      for (i = (int)(num_enc - 1); i >= 0; i--) {
        if ((res = ctx->iface->enc.encode(get_alg_priv(ctx), img, pts, duration,
                                          flags, deadline)) != 0)
          break;

        ctx--;
        if (img != null) img--;
      }
      ctx++;
    }

    FLOATING_POINT_RESTORE();
  }

  return (((ctx) != null) ? ((ctx)->err = ( res)) : ( res));
}

    internal static vpx_codec_cx_pkt_t* vpx_codec_get_cx_data(vpx_codec_ctx_t* ctx, vpx_codec_iter_t* iter)
    {
  vpx_codec_cx_pkt_t* pkt = null;

  if (ctx != null) {
    if (iter == null)
      ctx->err = VPX_CODEC_INVALID_PARAM;
    else if (((ctx->iface) == null) || ((ctx->priv) == null))
      ctx->err = VPX_CODEC_ERROR;
    else if ((ctx->iface->caps & VPX_CODEC_CAP_ENCODER) == 0)
      ctx->err = VPX_CODEC_INCAPABLE;
    else
      pkt = ctx->iface->enc.get_cx_data(get_alg_priv(ctx), iter);
  }

  if ((pkt != null) && pkt->kind == VPX_CODEC_CX_FRAME_PKT) {
    // If the application has specified a destination area for the
    // compressed data, and the codec has not placed the data there,
    // and it fits, copy it.
    vpx_codec_priv_t* priv = ctx->priv;
    byte* dst_buf = (byte *)priv->enc.cx_data_dst_buf.buf;

    if ((dst_buf != null) && pkt->data.raw.buf != dst_buf &&
        pkt->data.raw.sz + priv->enc.cx_data_pad_before +
                priv->enc.cx_data_pad_after <=
            priv->enc.cx_data_dst_buf.sz) {
      vpx_codec_cx_pkt_t* modified_pkt = &priv->enc.cx_data_pkt;

      memcpy(dst_buf + priv->enc.cx_data_pad_before, pkt->data.raw.buf,
             pkt->data.raw.sz);
      *modified_pkt = *pkt;
      modified_pkt->data.raw.buf = dst_buf;
      modified_pkt->data.raw.sz +=
          priv->enc.cx_data_pad_before + priv->enc.cx_data_pad_after;
      pkt = modified_pkt;
    }

    if (dst_buf == pkt->data.raw.buf) {
      priv->enc.cx_data_dst_buf.buf = dst_buf + pkt->data.raw.sz;
      priv->enc.cx_data_dst_buf.sz -= pkt->data.raw.sz;
    }
  }

  return pkt;
}

    internal static vpx_codec_err_t vpx_codec_set_cx_data_buf(vpx_codec_ctx_t* ctx, vpx_fixed_buf_t* buf, uint pad_before, uint pad_after)
    {
  if ((ctx == null) || ((ctx->priv) == null)) return VPX_CODEC_INVALID_PARAM;

  if (buf != null) {
    ctx->priv->enc.cx_data_dst_buf = *buf;
    ctx->priv->enc.cx_data_pad_before = pad_before;
    ctx->priv->enc.cx_data_pad_after = pad_after;
  } else {
    ctx->priv->enc.cx_data_dst_buf.buf = null;
    ctx->priv->enc.cx_data_dst_buf.sz = 0;
    ctx->priv->enc.cx_data_pad_before = 0;
    ctx->priv->enc.cx_data_pad_after = 0;
  }

  return VPX_CODEC_OK;
}

    internal static vpx_image_t* vpx_codec_get_preview_frame(vpx_codec_ctx_t* ctx)
    {
  vpx_image_t* img = null;

  if (ctx != null) {
    if (((ctx->iface) == null) || ((ctx->priv) == null))
      ctx->err = VPX_CODEC_ERROR;
    else if ((ctx->iface->caps & VPX_CODEC_CAP_ENCODER) == 0)
      ctx->err = VPX_CODEC_INCAPABLE;
    else if ((ctx->iface->enc.get_preview) == null)
      ctx->err = VPX_CODEC_INCAPABLE;
    else
      img = ctx->iface->enc.get_preview(get_alg_priv(ctx));
  }

  return img;
}

    internal static vpx_fixed_buf_t* vpx_codec_get_global_headers(vpx_codec_ctx_t* ctx)
    {
  vpx_fixed_buf_t* buf = null;

  if (ctx != null) {
    if (((ctx->iface) == null) || ((ctx->priv) == null))
      ctx->err = VPX_CODEC_ERROR;
    else if ((ctx->iface->caps & VPX_CODEC_CAP_ENCODER) == 0)
      ctx->err = VPX_CODEC_INCAPABLE;
    else if ((ctx->iface->enc.get_glob_hdrs) == null)
      ctx->err = VPX_CODEC_INCAPABLE;
    else
      buf = ctx->iface->enc.get_glob_hdrs(get_alg_priv(ctx));
  }

  return buf;
}

    internal static vpx_codec_err_t vpx_codec_enc_config_set(vpx_codec_ctx_t* ctx, vpx_codec_enc_cfg_t* cfg)
    {
  vpx_codec_err_t res;

  if ((ctx == null) || ((ctx->iface) == null) || ((ctx->priv) == null) || (cfg == null))
    res = VPX_CODEC_INVALID_PARAM;
  else if ((ctx->iface->caps & VPX_CODEC_CAP_ENCODER) == 0)
    res = VPX_CODEC_INCAPABLE;
  else
    res = ctx->iface->enc.cfg_set(get_alg_priv(ctx), cfg);

  return (((ctx) != null) ? ((ctx)->err = ( res)) : ( res));
}

    internal static int vpx_codec_pkt_list_add(vpx_codec_pkt_list* list, vpx_codec_cx_pkt_t* pkt)
    {
  if (list->cnt < list->max) {
    (&list->pkts)[0][(int)list->cnt++] = *pkt;
    return 0;
  }

  return 1;
}

    internal static vpx_codec_cx_pkt_t* vpx_codec_pkt_list_get(vpx_codec_pkt_list* list, vpx_codec_iter_t* iter)
    {
  vpx_codec_cx_pkt_t* pkt;

  if ((*iter) == null) {
    *iter = (void*)&(list->pkts);
  }

  pkt = ( vpx_codec_cx_pkt_t *)*iter;

  if ((size_t)(pkt - ((vpx_codec_cx_pkt_t*)&(list->pkts))) < list->cnt)
    *iter = pkt + 1;
  else
    pkt = null;

  return pkt;
}
}

internal unsafe struct vpx_fixed_buf_t
{
    public void* buf;
    public size_t sz;
}

internal unsafe struct vpx_codec_cx_pkt_t
{
    public vpx_codec_cx_pkt_kind kind;
    public vpx_codec_cx_pkt_t_data data;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct vpx_codec_cx_pkt_t_data
{
    [FieldOffset(0)] public vpx_codec_cx_pkt_t_data_frame frame;
    [FieldOffset(0)] public vpx_fixed_buf_t twopass_stats;
    [FieldOffset(0)] public vpx_fixed_buf_t firstpass_mb_stats;
    [FieldOffset(0)] public vpx_codec_cx_pkt_t_data_psnr psnr;
    [FieldOffset(0)] public vpx_fixed_buf_t raw;
    [FieldOffset(0)] public fixed byte pad[124];   // 128 - sizeof(enum vpx_codec_cx_pkt_kind)
}

internal unsafe struct vpx_codec_cx_pkt_t_data_frame
{
    public void* buf;
    public size_t sz;
    public vpx_codec_pts_t pts;
    public uint duration;
    public vpx_codec_frame_flags_t flags;
    public int partition_id;
    public fixed uint width[VPX_SS_MAX_LAYERS];
    public fixed uint height[VPX_SS_MAX_LAYERS];
    public fixed uint8_t spatial_layer_encoded[VPX_SS_MAX_LAYERS];
}

internal unsafe struct vpx_codec_cx_pkt_t_data_psnr
{
    public fixed uint samples[4];
    public fixed uint64_t sse[4];
    public fixed double psnr[4];
}

internal unsafe struct vpx_codec_priv_output_cx_pkt_cb_pair_t
{
    public vpx_codec_enc_output_cx_pkt_cb_fn_t output_cx_pkt;
    public void* user_priv;
}

internal unsafe struct vpx_rational_t
{
    public int num;
    public int den;
}

internal unsafe struct vpx_codec_enc_cfg_t
{
    public uint g_usage;
    public uint g_threads;
    public uint g_profile;
    public uint g_w;
    public uint g_h;
    public vpx_bit_depth_t g_bit_depth;
    public uint g_input_bit_depth;
    public vpx_rational_t g_timebase;
    public vpx_codec_er_flags_t g_error_resilient;
    public vpx_enc_pass g_pass;
    public uint g_lag_in_frames;
    public uint rc_dropframe_thresh;
    public uint rc_resize_allowed;
    public uint rc_scaled_width;
    public uint rc_scaled_height;
    public uint rc_resize_up_thresh;
    public uint rc_resize_down_thresh;
    public vpx_rc_mode rc_end_usage;
    public vpx_fixed_buf_t rc_twopass_stats_in;
    public vpx_fixed_buf_t rc_firstpass_mb_stats_in;
    public uint rc_target_bitrate;
    public uint rc_min_quantizer;
    public uint rc_max_quantizer;
    public uint rc_undershoot_pct;
    public uint rc_overshoot_pct;
    public uint rc_buf_sz;
    public uint rc_buf_initial_sz;
    public uint rc_buf_optimal_sz;
    public uint rc_2pass_vbr_bias_pct;
    public uint rc_2pass_vbr_minsection_pct;
    public uint rc_2pass_vbr_maxsection_pct;
    public uint rc_2pass_vbr_corpus_complexity;
    public vpx_kf_mode kf_mode;
    public uint kf_min_dist;
    public uint kf_max_dist;
    public uint ss_number_layers;
    public fixed int ss_enable_auto_alt_ref[VPX_SS_MAX_LAYERS];
    public fixed uint ss_target_bitrate[VPX_SS_MAX_LAYERS];
    public uint ts_number_layers;
    public fixed uint ts_target_bitrate[VPX_TS_MAX_LAYERS];
    public fixed uint ts_rate_decimator[VPX_TS_MAX_LAYERS];
    public uint ts_periodicity;
    public fixed uint ts_layer_id[VPX_TS_MAX_PERIODICITY];
    public fixed uint layer_target_bitrate[VPX_MAX_LAYERS];
    public int temporal_layering_mode;
    public int use_vizier_rc_params;
    public vpx_rational_t active_wq_factor;
    public vpx_rational_t err_per_mb_factor;
    public vpx_rational_t sr_default_decay_limit;
    public vpx_rational_t sr_diff_factor;
    public vpx_rational_t kf_err_per_mb_factor;
    public vpx_rational_t kf_frame_min_boost_factor;
    public vpx_rational_t kf_frame_max_boost_first_factor;
    public vpx_rational_t kf_frame_max_boost_subs_factor;
    public vpx_rational_t kf_max_total_boost_factor;
    public vpx_rational_t gf_max_total_boost_factor;
    public vpx_rational_t gf_frame_max_boost_factor;
    public vpx_rational_t zm_factor;
    public vpx_rational_t rd_mult_inter_qp_fac;
    public vpx_rational_t rd_mult_arf_qp_fac;
    public vpx_rational_t rd_mult_key_qp_fac;
}

internal unsafe struct vpx_svc_extra_cfg_t
{
    public fixed int max_quantizers[VPX_MAX_LAYERS];
    public fixed int min_quantizers[VPX_MAX_LAYERS];
    public fixed int scaling_factor_num[VPX_MAX_LAYERS];
    public fixed int scaling_factor_den[VPX_MAX_LAYERS];
    public fixed int speed_per_layer[VPX_MAX_LAYERS];
    public int temporal_layering_mode;
    public fixed int loopfilter_ctrl[VPX_MAX_LAYERS];
}
