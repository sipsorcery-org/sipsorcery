//-----------------------------------------------------------------------------
// Filename: obu_util.cs
//
// Description: Port of:
//  - av1/common/obu_util.h
//  - av1/common/obu_util.c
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
 * Copyright (c) 2018, Alliance for Open Media. All rights reserved.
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

internal static unsafe partial class obu_util
{
    // ---- obu_util.h ----


    // ---- obu_util.c ----

    private static aom_codec_err_t read_obu_size(uint8_t* data, size_t bytes_available, size_t* obu_size, size_t* length_field_size)
    {
  uint64_t u_obu_size = 0;
  if (aom_uleb_decode(data, bytes_available, &u_obu_size, length_field_size) !=
      0) {
    return AOM_CODEC_CORRUPT_FRAME;
  }

  if (u_obu_size > UINT32_MAX) return AOM_CODEC_CORRUPT_FRAME;
  *obu_size = (size_t)u_obu_size;
  return AOM_CODEC_OK;
}

    // Parses OBU header and stores values in 'header'.
    private static aom_codec_err_t read_obu_header(aom_read_bit_buffer* rb, int is_annexb, ObuHeader* header)
    {
  if ((rb == null) || (header == null)) return AOM_CODEC_INVALID_PARAM;

  ptrdiff_t bit_buffer_byte_length = (nint)(rb->bit_buffer_end - rb->bit_buffer);
  if (bit_buffer_byte_length < 1) return AOM_CODEC_CORRUPT_FRAME;

  header->size = 1;

  if (aom_rb_read_bit(rb) != 0) {
    // Forbidden bit. Must not be set.
    return AOM_CODEC_CORRUPT_FRAME;
  }

  header->type = (OBU_TYPE)aom_rb_read_literal(rb, 4);
  header->has_extension = aom_rb_read_bit(rb);
  header->has_size_field = aom_rb_read_bit(rb);

  if (((header->has_size_field) == 0) && (is_annexb == 0)) {
    // section 5 obu streams must have obu_size field set.
    return AOM_CODEC_UNSUP_BITSTREAM;
  }

  // obu_reserved_1bit must be set to 0. The value is ignored by a decoder.
  aom_rb_read_bit(rb);

  if ((header->has_extension) != 0) {
    if (bit_buffer_byte_length == 1) return AOM_CODEC_CORRUPT_FRAME;

    header->size += 1;
    header->temporal_layer_id = aom_rb_read_literal(rb, 3);
    header->spatial_layer_id = aom_rb_read_literal(rb, 2);
    // extension_header_reserved_3bits must be set to 0. The value is ignored by
    // a decoder.
    aom_rb_read_literal(rb, 3);
  } else {
    header->temporal_layer_id = 0;
    header->spatial_layer_id = 0;
  }

  return AOM_CODEC_OK;
}

    internal static aom_codec_err_t aom_read_obu_header(uint8_t* buffer, size_t buffer_length, size_t* consumed, ObuHeader* header, int is_annexb)
    {
  if (buffer_length < 1 || (consumed == null) || (header == null)) return AOM_CODEC_INVALID_PARAM;

  // TODO(tomfinegan): Set the error handler here and throughout this file, and
  // confirm parsing work done via aom_read_bit_buffer is successful.
  aom_read_bit_buffer rb = new aom_read_bit_buffer { bit_buffer = buffer, bit_buffer_end = buffer+buffer_length, bit_offset = 0, error_handler_data = null, error_handler = null };
  aom_codec_err_t parse_result = read_obu_header(&rb, is_annexb, header);
  if (parse_result == AOM_CODEC_OK) *consumed = header->size;
  return parse_result;
}

    internal static aom_codec_err_t aom_read_obu_header_and_size(uint8_t* data, size_t bytes_available, int is_annexb, ObuHeader* obu_header, size_t* payload_size, size_t* bytes_read)
    {
  size_t length_field_size_obu = 0;
  size_t length_field_size_payload = 0;
  size_t obu_size = 0;
  aom_codec_err_t status;

  if (is_annexb != 0) {
    // Size field comes before the OBU header, and includes the OBU header
    status =
        read_obu_size(data, bytes_available, &obu_size, &length_field_size_obu);

    if (status != AOM_CODEC_OK) return status;
  }

  aom_read_bit_buffer rb = new aom_read_bit_buffer { bit_buffer = data+length_field_size_obu, bit_buffer_end = data+bytes_available, bit_offset = 0, error_handler_data = null, error_handler = null };

  status = read_obu_header(&rb, is_annexb, obu_header);
  if (status != AOM_CODEC_OK) return status;

  if ((obu_header->has_size_field) == 0) {
    Debug.Assert(is_annexb != 0);
    // Derive the payload size from the data we've already read
    if (obu_size < obu_header->size) return AOM_CODEC_CORRUPT_FRAME;

    *payload_size = obu_size - obu_header->size;
  } else {
    // Size field comes after the OBU header, and is just the payload size
    status = read_obu_size(
        data + length_field_size_obu + obu_header->size,
        bytes_available - length_field_size_obu - obu_header->size,
        payload_size, &length_field_size_payload);
    if (status != AOM_CODEC_OK) return status;
  }

  *bytes_read =
      length_field_size_obu + obu_header->size + length_field_size_payload;
  return AOM_CODEC_OK;
}
}

internal unsafe struct ObuHeader
{
    public size_t size;
    public OBU_TYPE type;
    public int has_size_field;
    public int has_extension;
    public int temporal_layer_id;
    public int spatial_layer_id;
}
