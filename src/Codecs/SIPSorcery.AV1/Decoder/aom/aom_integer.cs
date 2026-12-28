//-----------------------------------------------------------------------------
// Filename: aom_integer.cs
//
// Description: Port of:
//  - aom/aom_integer.h
//  - aom/src/aom_integer.c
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

internal static unsafe partial class aom_integer
{
    // ---- aom_integer.h ----

    /* get ptrdiff_t, size_t, wchar_t, NULL */

    /* Assume platforms have the C99 standard integer types. */

    // Returns size of uint64_t when encoded using LEB128.

    // Returns 0 on success, -1 on decode failure.
    // On success, 'value' stores the decoded LEB128 value and 'length' stores
    // the number of bytes decoded.

    // Encodes LEB128 integer. Returns 0 when successful, and -1 upon failure.

    // Encodes LEB128 integer to size specified. Returns 0 when successful, and -1
    // upon failure.
    // Note: This will write exactly pad_to_size bytes; if the value cannot be
    // encoded in this many bytes, then this will fail.

    // ---- aom_integer.c ----

    private const size_t kMaximumLeb128Size = 8;
    private const uint8_t kLeb128ByteMask = 0x7f;
    // Binary: 01111111

    // Disallow values larger than 32-bits to ensure consistent behavior on 32 and
    // 64 bit targets: value is typically used to determine buffer allocation size
    // when decoded.
    private const uint64_t kMaximumLeb128Value = UINT32_MAX;

    internal static size_t aom_uleb_size_in_bytes(uint64_t value)
    {
  size_t size = 0;
  do {
    ++size;
  } while ((value >>= 7) != 0);
  return size;
}

    internal static int aom_uleb_decode(uint8_t* buffer, size_t available, uint64_t* value, size_t* length)
    {
  if ((buffer != null) && (value != null)) {
    *value = 0;
    for (size_t i = 0; i < kMaximumLeb128Size && i < available; ++i) {
      uint8_t decoded_byte = (byte)(*(buffer + i) & kLeb128ByteMask);
      *value |= ((uint64_t)decoded_byte) << (int)(i * 7);
      if ((*(buffer + i) >> 7) == 0) {
        if (length != null) {
          *length = i + 1;
        }

        // Fail on values larger than 32-bits to ensure consistent behavior on
        // 32 and 64 bit targets: value is typically used to determine buffer
        // allocation size.
        if (*value > UINT32_MAX) return -1;

        return 0;
      }
    }
  }

  // If we get here, either the buffer/value pointers were invalid,
  // or we ran over the available space
  return -1;
}

    internal static int aom_uleb_encode(uint64_t value, size_t available, uint8_t* coded_value, size_t* coded_size)
    {
  size_t leb_size = aom_uleb_size_in_bytes(value);
  if (value > kMaximumLeb128Value || leb_size > kMaximumLeb128Size ||
      leb_size > available || (coded_value == null) || (coded_size == null)) {
    return -1;
  }

  for (size_t i = 0; i < leb_size; ++i) {
    uint8_t @byte = (byte)(value & 0x7f);
    value >>= 7;

    if (value != 0) @byte |= 0x80;  // Signal that more bytes follow.

    *(coded_value + i) = @byte;
  }

  *coded_size = leb_size;
  return 0;
}

    internal static int aom_uleb_encode_fixed_size(uint64_t value, size_t available, size_t pad_to_size, uint8_t* coded_value, size_t* coded_size)
    {
  if (value > kMaximumLeb128Value || (coded_value == null) || (coded_size == null) ||
      available < pad_to_size || pad_to_size > kMaximumLeb128Size) {
    return -1;
  }
  uint64_t limit = 1UL << (int)(7 * pad_to_size);
  if (value >= limit) {
    // Can't encode 'value' within 'pad_to_size' bytes
    return -1;
  }

  for (size_t i = 0; i < pad_to_size; ++i) {
    uint8_t @byte = (byte)(value & 0x7f);
    value >>= 7;

    if (i < pad_to_size - 1) @byte |= 0x80;  // Signal that more bytes follow.

    *(coded_value + i) = @byte;
  }

  Debug.Assert(value == 0);

  *coded_size = pad_to_size;
  return 0;
}
}
