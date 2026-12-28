//-----------------------------------------------------------------------------
// Filename: aom_codec_internal.cs
//
// Description: Port of:
//  - aom/internal/aom_codec_internal.h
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

internal static unsafe partial class aom_codec_internal
{
    // ---- aom_codec_internal.h ----

    /*!\file
     * \brief Describes the decoder algorithm interface for algorithm
     *        implementations.
     *
     * This file defines the private structures and data types that are only
     * relevant to implementing an algorithm, as opposed to using it.
     *
     * To create a decoder algorithm class, an interface structure is put
     * into the global namespace:
     *     <pre>
     *     my_codec.c:
     *       aom_codec_iface_t my_codec = {
     *           "My Codec v1.0",
     *           AOM_CODEC_ALG_ABI_VERSION,
     *           ...
     *       };
     *     </pre>
     *
     * An application instantiates a specific decoder instance by using
     * aom_codec_dec_init() and a pointer to the algorithm's interface structure:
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

    /*!\brief Current ABI version number
     *
     * \internal
     * If this file is altered in any way that changes the ABI, this value
     * must be bumped.  Examples include, but are not limited to, changing
     * types, removing or reassigning enums, adding/removing/rearranging
     * fields to structures
     */
    internal const int AOM_CODEC_INTERNAL_ABI_VERSION = (7);

    /*!\brief init function pointer prototype
     *
     * Performs algorithm-specific initialization of the decoder context. This
     * function is called by aom_codec_dec_init() and aom_codec_enc_init(), so
     * plugins implementing this interface may trust the input parameters to be
     * properly initialized.
     *
     * \param[in] ctx   Pointer to this instance's context
     * \retval #AOM_CODEC_OK
     *     The input stream was recognized and decoder initialized.
     * \retval #AOM_CODEC_MEM_ERROR
     *     Memory operation failed.
     */

    /*!\brief destroy function pointer prototype
     *
     * Performs algorithm-specific destruction of the decoder context. This
     * function is called by the generic aom_codec_destroy() wrapper function,
     * so plugins implementing this interface may trust the input parameters
     * to be properly initialized.
     *
     * \param[in] ctx   Pointer to this instance's context
     * \retval #AOM_CODEC_OK
     *     The input stream was recognized and decoder initialized.
     * \retval #AOM_CODEC_MEM_ERROR
     *     Memory operation failed.
     */

    /*!\brief parse stream info function pointer prototype
     *
     * Performs high level parsing of the bitstream. This function is called by the
     * generic aom_codec_peek_stream_info() wrapper function, so plugins
     * implementing this interface may trust the input parameters to be properly
     * initialized.
     *
     * \param[in]      data    Pointer to a block of data to parse
     * \param[in]      data_sz Size of the data buffer
     * \param[in,out]  si      Pointer to stream info to update. The is_annexb
     *                         member \ref MUST be properly initialized. This
     *                         function sets the rest of the members.
     *
     * \retval #AOM_CODEC_OK
     *     Bitstream is parsable and stream information updated
     */

    /*!\brief Return information about the current stream.
     *
     * Returns information about the stream that has been parsed during decoding.
     *
     * \param[in]      ctx     Pointer to this instance's context
     * \param[in,out]  si      Pointer to stream info to update
     *
     * \retval #AOM_CODEC_OK
     *     Bitstream is parsable and stream information updated
     */

    /*!\brief control function pointer prototype
     *
     * This function is used to exchange algorithm specific data with the decoder
     * instance. This can be used to implement features specific to a particular
     * algorithm.
     *
     * This function is called by the generic aom_codec_control() wrapper
     * function, so plugins implementing this interface may trust the input
     * parameters to be properly initialized. However,  this interface does not
     * provide type safety for the exchanged data or assign meanings to the
     * control IDs. Those details should be specified in the algorithm's
     * header file. In particular, the ctrl_id parameter is guaranteed to exist
     * in the algorithm's control mapping table, and the data parameter may be NULL.
     *
     *
     * \param[in]     ctx              Pointer to this instance's context
     * \param[in]     ctrl_id          Algorithm specific control identifier
     * \param[in,out] data             Data to exchange with algorithm instance.
     *
     * \retval #AOM_CODEC_OK
     *     The internal state data was deserialized.
     */

    /*!\brief codec option setter function pointer prototype
     * This function is used to set a codec option using a key (option name) & value
     * pair.
     *
     * \param[in]     ctx              Pointer to this instance's context
     * \param[in]     name             A string of the option's name (key)
     * \param[in]     value            A string of the value to be set to
     *
     * \retval #AOM_CODEC_OK
     *     The option is successfully set to the value
     * \retval #AOM_CODEC_INVALID_PARAM
     *     The data was not valid.
     */

    /*!\brief control function pointer mapping
     *
     * This structure stores the mapping between control identifiers and
     * implementing functions. Each algorithm provides a list of these
     * mappings. This list is searched by the aom_codec_control()
     * function to determine which function to invoke. The special
     * value defined by CTRL_MAP_END is used to indicate end-of-list, and must be
     * present. It can be tested with the at_ctrl_map_end function. Note that
     * ctrl_id values \ref MUST be non-zero.
     */

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int at_ctrl_map_end(aom_codec_ctrl_fn_map_t* e)
    {
  return ((e->ctrl_id == 0 && e->fn == null) ? 1 : 0);
}

    /*!\brief decode data function pointer prototype
     *
     * Processes a buffer of coded data. This function is called by the generic
     * aom_codec_decode() wrapper function, so plugins implementing this interface
     * may trust the input parameters to be properly initialized.
     *
     * \param[in] ctx          Pointer to this instance's context
     * \param[in] data         Pointer to this block of new coded data.
     * \param[in] data_sz      Size of the coded data, in bytes.
     *
     * \return Returns #AOM_CODEC_OK if the coded data was processed completely
     *         and future pictures can be decoded without error. Otherwise,
     *         see the descriptions of the other error codes in ::aom_codec_err_t
     *         for recoverability capabilities.
     */

    /*!\brief Decoded frames iterator
     *
     * Iterates over a list of the frames available for display. The iterator
     * storage should be initialized to NULL to start the iteration. Iteration is
     * complete when this function returns NULL.
     *
     * The list of available frames becomes valid upon completion of the
     * aom_codec_decode call, and remains valid until the next call to
     * aom_codec_decode.
     *
     * \param[in]     ctx      Pointer to this instance's context
     * \param[in out] iter     Iterator storage, initialized to NULL
     *
     * \return Returns a pointer to an image, if one is ready for display. Frames
     *         produced will always be in PTS (presentation time stamp) order.
     */

    /*!\brief Pass in external frame buffers for the decoder to use.
     *
     * Registers functions to be called when libaom needs a frame buffer
     * to decode the current frame and a function to be called when libaom does
     * not internally reference the frame buffer. This set function must
     * be called before the first call to decode or libaom will assume the
     * default behavior of allocating frame buffers internally.
     *
     * \param[in] ctx          Pointer to this instance's context
     * \param[in] cb_get       Pointer to the get callback function
     * \param[in] cb_release   Pointer to the release callback function
     * \param[in] cb_priv      Callback's private data
     *
     * \retval #AOM_CODEC_OK
     *     External frame buffers will be used by libaom.
     * \retval #AOM_CODEC_INVALID_PARAM
     *     One or more of the callbacks were NULL.
     * \retval #AOM_CODEC_ERROR
     *     Decoder context not initialized, or algorithm not capable of
     *     using external frame buffers.
     *
     * \note
     * When decoding AV1, the application may be required to pass in at least
     * #AOM_MAXIMUM_WORK_BUFFERS external frame
     * buffers.
     */

    /*!\brief Decoder algorithm interface
     *
     * All decoders \ref MUST expose a variable of this type.
     */


    /*!\brief Instance private storage
     *
     * This structure is allocated by the algorithm's init function. It can be
     * extended in one of two ways. First, a second, algorithm specific structure
     * can be allocated and the priv member pointed to it. Alternatively, this
     * structure can be made the first member of the algorithm specific structure,
     * and the pointer cast to the proper type.
     */

    /* Internal Utility Functions
     *
     * The following functions are intended to be used inside algorithms as
     * utilities for manipulating aom_codec_* data structures.
     */


    // Tells the compiler to perform `printf` format string checking if the
    // compiler supports it; see the 'format' attribute in
    // <https://gcc.gnu.org/onlinedocs/gcc/Common-Function-Attributes.html>.

    // Records the error code and error message. Does not call longjmp().

    // Calls aom_internal_error() with the error code and error message in `src`.
    // `info` and `src` must not point to the same struct, i.e., self copy is
    // prohibited.


}

internal unsafe struct aom_codec_ctrl_fn_map_t
{
    public int ctrl_id;
    public aom_codec_control_fn_t fn;
}

internal unsafe struct aom_codec_iface
{
    public byte* name;
    public int abi_version;
    public aom_codec_caps_t caps;
    public aom_codec_init_fn_t init;
    public aom_codec_destroy_fn_t destroy;
    public aom_codec_ctrl_fn_map_t* ctrl_maps;
    public aom_codec_iface_dec dec;
    public aom_codec_set_option_fn_t set_option;
}

internal unsafe struct aom_codec_iface_dec
{
    public aom_codec_peek_si_fn_t peek_si;
    public aom_codec_get_si_fn_t get_si;
    public aom_codec_decode_fn_t decode;
    public aom_codec_get_frame_fn_t get_frame;
    public aom_codec_set_fb_fn_t set_fb_fn;
}

internal unsafe struct aom_codec_priv
{
    public byte* err_detail;
    public aom_codec_flags_t init_flags;
}

internal unsafe struct aom_internal_error_info
{
    public aom_codec_err_t error_code;
    public int has_detail;
    public fixed byte detail[ARG_ERR_MSG_MAX_LEN];
    public int setjmp;
}
