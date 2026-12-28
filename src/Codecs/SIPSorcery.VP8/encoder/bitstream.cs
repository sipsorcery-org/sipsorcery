//-----------------------------------------------------------------------------
// Filename: bitstream.cs
//
// Description: Port of:
//  - vp8/encoder/bitstream.h
//  - vp8/encoder/bitstream.c
// libvpx commit d1186e5b1.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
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

namespace SIPSorcery.VP8;

internal static unsafe partial class bitstream
{
    // ---- bitstream.h ----

    // ---- bitstream.c ----

    internal static readonly int* vp8cx_base_skip_false_prob = Tab.I32(
        255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 255, 255, 255, 251, 248, 244, 240, 236, 232, 229, 225,
        221, 217, 213, 208, 204, 199, 194, 190, 187, 183, 179, 175, 172, 168, 164, 160,
        157, 153, 149, 145, 142, 138, 134, 130, 127, 124, 120, 117, 114, 110, 107, 104,
        101, 98, 95, 92, 89, 86, 83, 80, 77, 74, 71, 68, 65, 62, 59, 56,
        53, 50, 47, 44, 41, 38, 35, 32, 30, 28, 26, 24, 22, 20, 18, 16);

    private static void update_mode(vp8_writer* w, int n, vp8_token* tok, vp8_tree tree, vp8_prob* Pnew, vp8_prob* Pcur, A2<uint>* bct, uint* num_events)
    {
  uint new_b = 0; uint old_b = 0;
  int i = 0;

  vp8_tree_probs_from_distribution(n--, tok, tree, Pnew, bct, num_events, 256,
                                   1);

  do {
    new_b += vp8_cost_branch((uint*)&bct[i], Pnew[i]);
    old_b += vp8_cost_branch((uint*)&bct[i], Pcur[i]);
  } while (++i < n);

  if (new_b + (n << 8) < old_b) {
    int j = 0;

    vp8_encode_bool(w,  1, ((vp8_prob)128));

    do {
      vp8_prob p = Pnew[j];

      vp8_encode_value(w, Pcur[j] = (byte)((p != 0) ? p : 1), 8);
    } while (++j < n);
  } else
    vp8_encode_bool(w,  0, ((vp8_prob)128));
}

    private static void update_mbintra_mode_probs(VP8_COMP* cpi)
    {
  VP8_COMMON* x = &cpi->common;

  vp8_writer* w = (BOOL_CODER*)&(cpi->bc);

  {
    vp8_prob* Pnew = stackalloc vp8_prob[VP8_YMODES-1];
    A2<uint>* bct = stackalloc A2<uint>[VP8_YMODES-1];

    update_mode(w, VP8_YMODES, vp8_ymode_encodings, vp8_ymode_tree, Pnew,
                x->fc.ymode_prob, bct, (uint *)cpi->mb.ymode_count);
  }
  {
    vp8_prob* Pnew = stackalloc vp8_prob[VP8_UV_MODES-1];
    A2<uint>* bct = stackalloc A2<uint>[VP8_UV_MODES-1];

    update_mode(w, VP8_UV_MODES, vp8_uv_mode_encodings, vp8_uv_mode_tree, Pnew,
                x->fc.uv_mode_prob, bct, (uint *)cpi->mb.uv_mode_count);
  }
}

    private static void write_ymode(vp8_writer* bc, int m, vp8_prob* p)
    {
  vp8_write_token(bc, vp8_ymode_tree, p, vp8_ymode_encodings + m);
}

    private static void kfwrite_ymode(vp8_writer* bc, int m, vp8_prob* p)
    {
  vp8_write_token(bc, vp8_kf_ymode_tree, p, vp8_kf_ymode_encodings + m);
}

    private static void write_uv_mode(vp8_writer* bc, int m, vp8_prob* p)
    {
  vp8_write_token(bc, vp8_uv_mode_tree, p, vp8_uv_mode_encodings + m);
}

    private static void write_bmode(vp8_writer* bc, int m, vp8_prob* p)
    {
  vp8_write_token(bc, vp8_bmode_tree, p, vp8_bmode_encodings + m);
}

    private static void write_split(vp8_writer* bc, int x)
    {
  vp8_write_token(bc, vp8_mbsplit_tree, vp8_mbsplit_probs,
                  vp8_mbsplit_encodings + x);
}

    internal static void vp8_pack_tokens(vp8_writer* w, TOKENEXTRA* p, int xcount)
    {
  TOKENEXTRA* stop = p + xcount;
  uint split;
  int shift;
  int count = w->count;
  uint range = w->range;
  uint lowvalue = w->lowvalue;

  while (p < stop) {
    int t = p->Token;
    vp8_token* a = vp8_coef_encodings + t;
    vp8_extra_bit_struct* b = vp8_extra_bits + t;
    int i = 0;
    byte* pp = p->context_tree;
    int v = a->value;
    int n = a->Len;

    if ((p->skip_eob_node) != 0) {
      n--;
      i = 2;
    }

    do {
      int bb = (v >> --n) & 1;
      split = 1 + (((range - 1) * pp[i >> 1]) >> 8);
      i = vp8_coef_tree[i + bb];

      if (bb != 0) {
        lowvalue += split;
        range = range - split;
      } else {
        range = split;
      }

      shift = vp8_norm[range];
      range <<= shift;
      count += shift;

      if (count >= 0) {
        int offset = shift - count;

        if (((lowvalue << (offset - 1)) & 0x80000000) != 0) {
          int x = (int)(w->pos - 1);

          while (x >= 0 && w->buffer[x] == 0xff) {
            w->buffer[x] = (byte)0;
            x--;
          }

          w->buffer[x] += 1;
        }

        validate_buffer(w->buffer + w->pos, 1, w->buffer_end, w->error);

        w->buffer[w->pos++] = (byte)((lowvalue >> (24 - offset)) & 0xff);
        shift = count;
        lowvalue = (uint)((int)(((uint64_t)lowvalue << offset) & 0xffffff));
        count -= 8;
      }

      lowvalue <<= shift;
    } while (n != 0);

    if ((b->base_val) != 0) {
      int e = p->Extra; int L = b->Len;

      if (L != 0) {
        byte* proba = b->prob;
        int v2 = e >> 1;
        int n2 = L; /* number of bits in v2, assumed nonzero */
        i = 0;

        do {
          int bb = (v2 >> --n2) & 1;
          split = 1 + (((range - 1) * proba[i >> 1]) >> 8);
          i = b->tree[i + bb];

          if (bb != 0) {
            lowvalue += split;
            range = range - split;
          } else {
            range = split;
          }

          shift = vp8_norm[range];
          range <<= shift;
          count += shift;

          if (count >= 0) {
            int offset = shift - count;

            if (((lowvalue << (offset - 1)) & 0x80000000) != 0) {
              int x = (int)(w->pos - 1);

              while (x >= 0 && w->buffer[x] == 0xff) {
                w->buffer[x] = (byte)0;
                x--;
              }

              w->buffer[x] += 1;
            }

            validate_buffer(w->buffer + w->pos, 1, w->buffer_end, w->error);

            w->buffer[w->pos++] = (byte)((lowvalue >> (24 - offset)) & 0xff);
            shift = count;
            lowvalue = (uint)((int)(((uint64_t)lowvalue << offset) & 0xffffff));
            count -= 8;
          }

          lowvalue <<= shift;
        } while (n2 != 0);
      }

      {
        split = (range + 1) >> 1;

        if ((e & 1) != 0) {
          lowvalue += split;
          range = range - split;
        } else {
          range = split;
        }

        range <<= 1;

        if ((lowvalue & 0x80000000) != 0) {
          int x = (int)(w->pos - 1);

          while (x >= 0 && w->buffer[x] == 0xff) {
            w->buffer[x] = (byte)0;
            x--;
          }

          w->buffer[x] += 1;
        }

        lowvalue <<= 1;

        if ((++count) == 0) {
          count = -8;

          validate_buffer(w->buffer + w->pos, 1, w->buffer_end, w->error);

          w->buffer[w->pos++] = ((byte)(lowvalue >> 24));
          lowvalue &= 0xffffff;
        }
      }
    }

    ++p;
  }

  w->count = count;
  w->lowvalue = lowvalue;
  w->range = range;
}

    private static void write_partition_size(byte* cx_data, int size)
    {
  sbyte csize;

  csize = (sbyte)(size & 0xff);
  *cx_data = (byte)csize;
  csize = (sbyte)((size >> 8) & 0xff);
  *(cx_data + 1) = (byte)csize;
  csize = (sbyte)((size >> 16) & 0xff);
  *(cx_data + 2) = (byte)csize;
}

    private static void pack_tokens_into_partitions(VP8_COMP* cpi, byte* cx_data, byte* cx_data_end, int num_part)
    {
  int i;
  byte* ptr = cx_data;
  byte* ptr_end = cx_data_end;
  vp8_writer* w;

  for (i = 0; i < num_part; ++i) {
    int mb_row;

    w = ((BOOL_CODER*)&(cpi->bc)) + i + 1;

    vp8_start_encode(w, ptr, ptr_end);

    for (mb_row = i; mb_row < cpi->common.mb_rows; mb_row += num_part) {
      TOKENEXTRA* p = cpi->tplist[mb_row].start;
      TOKENEXTRA* stop = cpi->tplist[mb_row].stop;
      int tokens = (int)(stop - p);

      vp8_pack_tokens(w, p, tokens);
    }

    vp8_stop_encode(w);
    ptr += w->pos;
  }
}

    private static void pack_mb_row_tokens(VP8_COMP* cpi, vp8_writer* w)
    {
  int mb_row;

  for (mb_row = 0; mb_row < cpi->common.mb_rows; ++mb_row) {
    TOKENEXTRA* p = cpi->tplist[mb_row].start;
    TOKENEXTRA* stop = cpi->tplist[mb_row].stop;
    int tokens = (int)(stop - p);

    vp8_pack_tokens(w, p, tokens);
  }
}

    private static void write_mv_ref(vp8_writer* w, MB_PREDICTION_MODE m, vp8_prob* p)
    {
  Debug.Assert(NEARESTMV <= m && m <= SPLITMV);
  vp8_write_token(w, vp8_mv_ref_tree, p,
                  vp8_mv_ref_encoding_array + (m - NEARESTMV));
}

    private static void write_sub_mv_ref(vp8_writer* w, B_PREDICTION_MODE m, vp8_prob* p)
    {
  Debug.Assert(LEFT4X4 <= m && m <= NEW4X4);
  vp8_write_token(w, vp8_sub_mv_ref_tree, p,
                  vp8_sub_mv_ref_encoding_array + (m - LEFT4X4));
}

    private static void write_mv(vp8_writer* w, MV* mv, int_mv* @ref, MV_CONTEXT* mvc)
    {
  MV e;
  e.row = (short)(mv->row - @ref->as_mv.row);
  e.col = (short)(mv->col - @ref->as_mv.col);

  vp8_encode_motion_vector(w, &e, mvc);
}

    private static void write_mb_features(vp8_writer* w, MB_MODE_INFO* mi, MACROBLOCKD* x)
    {
  /* Encode the MB segment id. */
  if (((x->segmentation_enabled) != 0) && ((x->update_mb_segmentation_map) != 0)) {
    switch (mi->segment_id) {
      case 0:
        vp8_encode_bool(w, 0, x->mb_segment_tree_probs[0]);
        vp8_encode_bool(w, 0, x->mb_segment_tree_probs[1]);
        break;
      case 1:
        vp8_encode_bool(w, 0, x->mb_segment_tree_probs[0]);
        vp8_encode_bool(w, 1, x->mb_segment_tree_probs[1]);
        break;
      case 2:
        vp8_encode_bool(w, 1, x->mb_segment_tree_probs[0]);
        vp8_encode_bool(w, 0, x->mb_segment_tree_probs[2]);
        break;
      case 3:
        vp8_encode_bool(w, 1, x->mb_segment_tree_probs[0]);
        vp8_encode_bool(w, 1, x->mb_segment_tree_probs[2]);
        break;

      /* TRAP.. This should not happen */
      default:
        vp8_encode_bool(w, 0, x->mb_segment_tree_probs[0]);
        vp8_encode_bool(w, 0, x->mb_segment_tree_probs[1]);
        break;
    }
  }
}
    internal static void vp8_convert_rfct_to_prob(VP8_COMP* cpi)
    {
  int* rfct = cpi->mb.count_mb_ref_frame_usage;
  int rf_intra = rfct[INTRA_FRAME];
  int rf_inter = rfct[LAST_FRAME] + rfct[GOLDEN_FRAME] + rfct[ALTREF_FRAME];

  /* Calculate the probabilities used to code the ref frame based on usage */
  if ((cpi->prob_intra_coded = rf_intra * 255 / (rf_intra + rf_inter)) == 0) {
    cpi->prob_intra_coded = 1;
  }

  cpi->prob_last_coded = (rf_inter != 0) ? (rfct[LAST_FRAME] * 255) / rf_inter : 128;

  if ((cpi->prob_last_coded) == 0) cpi->prob_last_coded = 1;

  cpi->prob_gf_coded = ((rfct[GOLDEN_FRAME] + rfct[ALTREF_FRAME]) != 0)
                           ? (rfct[GOLDEN_FRAME] * 255) /
                                 (rfct[GOLDEN_FRAME] + rfct[ALTREF_FRAME])
                           : 128;

  if ((cpi->prob_gf_coded) == 0) cpi->prob_gf_coded = 1;
}

    private static void pack_inter_mode_mvs(VP8_COMP* cpi)
    {
  vp8_prob* mv_ref_p = stackalloc vp8_prob[VP8_MVREFS-1];
  int* ct = stackalloc int[4];
  VP8_COMMON* pc = &cpi->common;
  vp8_writer* w = (BOOL_CODER*)&(cpi->bc);
  MV_CONTEXT* mvc = (MV_CONTEXT*)&(pc->fc.mvc);

  MODE_INFO* m = pc->mi;
  int mis = pc->mode_info_stride;
  int mb_row = -1;

  int prob_skip_false = 0;

  cpi->mb.partition_info = cpi->mb.pi;

  vp8_convert_rfct_to_prob(cpi);

  if ((pc->mb_no_coeff_skip) != 0) {
    int total_mbs = pc->mb_rows * pc->mb_cols;

    prob_skip_false = (total_mbs - cpi->mb.skip_true_count) * 256 / total_mbs;

    if (prob_skip_false <= 1) prob_skip_false = 1;

    if (prob_skip_false > 255) prob_skip_false = 255;

    cpi->prob_skip_false = prob_skip_false;
    vp8_encode_value(w, prob_skip_false, 8);
  }

  vp8_encode_value(w, cpi->prob_intra_coded, 8);
  vp8_encode_value(w, cpi->prob_last_coded, 8);
  vp8_encode_value(w, cpi->prob_gf_coded, 8);

  update_mbintra_mode_probs(cpi);

  vp8_write_mvprobs(cpi);

  while (++mb_row < pc->mb_rows) {
    int mb_col = -1;

    while (++mb_col < pc->mb_cols) {
      MB_MODE_INFO* mi = &m->mbmi;
      MV_REFERENCE_FRAME rf = mi->ref_frame;
      MB_PREDICTION_MODE mode = mi->mode;

      MACROBLOCKD* xd = &cpi->mb.e_mbd;

      /* Distance of Mb to the various image edges.
       * These specified to 8th pel as they are always compared to MV
       * values that are in 1/8th pel units
       */
      xd->mb_to_left_edge = -((mb_col * 16) << 3);
      xd->mb_to_right_edge = ((pc->mb_cols - 1 - mb_col) * 16) << 3;
      xd->mb_to_top_edge = -((mb_row * 16) << 3);
      xd->mb_to_bottom_edge = ((pc->mb_rows - 1 - mb_row) * 16) << 3;

      if ((cpi->mb.e_mbd.update_mb_segmentation_map) != 0) {
        write_mb_features(w, mi, &cpi->mb.e_mbd);
      }

      if ((pc->mb_no_coeff_skip) != 0) {
        vp8_encode_bool(w, m->mbmi.mb_skip_coeff, prob_skip_false);
      }

      if (rf == INTRA_FRAME) {
        vp8_encode_bool(w, 0, cpi->prob_intra_coded);
        write_ymode(w, mode, pc->fc.ymode_prob);

        if (mode == B_PRED) {
          int j = 0;

          do {
            write_bmode(w, m->bmi[j].as_mode, pc->fc.bmode_prob);
          } while (++j < 16);
        }

        write_uv_mode(w, mi->uv_mode, pc->fc.uv_mode_prob);
      } else { /* inter coded */
        int_mv best_mv;
        

        vp8_encode_bool(w, 1, cpi->prob_intra_coded);

        if (rf == LAST_FRAME)
          vp8_encode_bool(w, 0, cpi->prob_last_coded);
        else {
          vp8_encode_bool(w, 1, cpi->prob_last_coded);
          vp8_encode_bool(w, (rf == GOLDEN_FRAME) ? 0 : 1, cpi->prob_gf_coded);
        }

        {
          int_mv n1; int_mv n2;
          

          vp8_find_near_mvs(xd, m, &n1, &n2, &best_mv, ct, rf,
                            pc->ref_frame_sign_bias);
          vp8_clamp_mv2(&best_mv, xd);

          vp8_mv_ref_probs(mv_ref_p, ct);
        }

        write_mv_ref(w, mode, mv_ref_p);

        switch (mode) /* new, split require MVs */
        {
          case NEWMV: write_mv(w, &mi->mv.as_mv, &best_mv, mvc); break;

          case SPLITMV: {
            int j = 0;

            write_split(w, mi->partitioning);

            do {
              B_PREDICTION_MODE blockmode;
              int_mv blockmv;
              int* L = (int*)&vp8_mbsplits[mi->partitioning];
              int k = -1; /* first block in subset j */
              int mv_contz;
              int_mv leftmv; int_mv abovemv;

              blockmode = cpi->mb.partition_info->bmi[j].mode;
              blockmv = cpi->mb.partition_info->bmi[j].mv;
              while (j != L[++k]) {
                Debug.Assert(k < 16);
              }
              leftmv.as_int = left_block_mv(m, k);
              abovemv.as_int = above_block_mv(m, k, mis);
              mv_contz = vp8_mv_cont(&leftmv, &abovemv);

              write_sub_mv_ref(w, blockmode, (byte*)&vp8_sub_mv_ref_prob2[mv_contz]);

              if (blockmode == NEW4X4) {
                write_mv(w, &blockmv.as_mv, &best_mv, ( MV_CONTEXT *)mvc);
              }
            } while (++j < cpi->mb.partition_info->count);
            break;
          }
          default: break;
        }
      }

      ++m;
      cpi->mb.partition_info++;
    }

    ++m; /* skip L prediction border */
    cpi->mb.partition_info++;
  }
}

    private static void write_kfmodes(VP8_COMP* cpi)
    {
  vp8_writer* bc = (BOOL_CODER*)&(cpi->bc);
  VP8_COMMON* c = &cpi->common;
  /* const */
  MODE_INFO* m = c->mi;

  int mb_row = -1;
  int prob_skip_false = 0;

  if ((c->mb_no_coeff_skip) != 0) {
    int total_mbs = c->mb_rows * c->mb_cols;

    prob_skip_false = (total_mbs - cpi->mb.skip_true_count) * 256 / total_mbs;

    if (prob_skip_false <= 1) prob_skip_false = 1;

    if (prob_skip_false >= 255) prob_skip_false = 255;

    cpi->prob_skip_false = prob_skip_false;
    vp8_encode_value(bc, prob_skip_false, 8);
  }

  while (++mb_row < c->mb_rows) {
    int mb_col = -1;

    while (++mb_col < c->mb_cols) {
      int ym = m->mbmi.mode;

      if ((cpi->mb.e_mbd.update_mb_segmentation_map) != 0) {
        write_mb_features(bc, &m->mbmi, &cpi->mb.e_mbd);
      }

      if ((c->mb_no_coeff_skip) != 0) {
        vp8_encode_bool(bc, m->mbmi.mb_skip_coeff, prob_skip_false);
      }

      kfwrite_ymode(bc, ym, vp8_kf_ymode_prob);

      if (ym == B_PRED) {
        int mis = c->mode_info_stride;
        int i = 0;

        do {
          B_PREDICTION_MODE A = above_block_mode(m, i, mis);
          B_PREDICTION_MODE L = left_block_mode(m, i);
          int bm = m->bmi[i].as_mode;

          write_bmode(bc, bm, (byte*)&vp8_kf_bmode_prob[A][L]);
        } while (++i < 16);
      }

      write_uv_mode(bc, (m++)->mbmi.uv_mode, vp8_kf_uv_mode_prob);
    }

    m++; /* skip L prediction border */
  }
}

    private static void sum_probs_over_prev_coef_context(A12<uint>* probs, uint* @out)
    {
  int i; int j;
  for (i = 0; i < MAX_ENTROPY_TOKENS; ++i) {
    for (j = 0; j < PREV_COEF_CONTEXTS; ++j) {
      uint tmp = @out[i];
      @out[i] += probs[j][i];
      /* check for wrap */
      if (@out[i] < tmp) @out[i] = UINT_MAX;
    }
  }
}

    private static int prob_update_savings(uint* ct, vp8_prob oldp, vp8_prob newp, vp8_prob upd)
    {
  int old_b = (int)(vp8_cost_branch(ct, oldp));
  int new_b = (int)(vp8_cost_branch(ct, newp));
  int update_b = (int)(8 + (((vp8_prob_cost[(255 - (upd))]) - (vp8_prob_cost[upd])) >> 8));

  return old_b - new_b - update_b;
}

    private static int independent_coef_context_savings(VP8_COMP* cpi)
    {
  uint* prev_coef_count_sum = stackalloc uint[MAX_ENTROPY_TOKENS];
  int* prev_coef_savings = stackalloc int[MAX_ENTROPY_TOKENS];
  MACROBLOCK* x = &cpi->mb;
  int savings = 0;
  int i = 0;
  do {
    int j = 0;
    do {
      int k = 0;
      memset(prev_coef_count_sum, 0, 12 * sizeof(uint));
      memset(prev_coef_savings, 0, 12 * sizeof(int));
      A12<uint>* probs;
      /* Calculate new probabilities given the constraint that
       * they must be equal over the prev coef contexts
       */

      probs = (A12<uint>*)&x->coef_counts[i][j];

      /* Reset to default probabilities at key frames */
      if (cpi->common.frame_type == KEY_FRAME) {
        probs = (A12<uint>*)&default_coef_counts[i][j];
      }

      sum_probs_over_prev_coef_context(probs, prev_coef_count_sum);

      do {
        /* at every context */

        /* calc probs and branch cts for this frame only */
        int t = 0; /* token/prob index */

        vp8_tree_probs_from_distribution(
            MAX_ENTROPY_TOKENS, vp8_coef_encodings, vp8_coef_tree,
            (byte*)&(cpi->frame_coef_probs[i][j][k]), (A2<uint>*)&(cpi->frame_branch_ct[i][j][k]),
            prev_coef_count_sum, 256, 1);

        do {
          uint* ct = (uint*)&(cpi->frame_branch_ct[i][j][k][t]);
          vp8_prob newp = cpi->frame_coef_probs[i][j][k][t];
          vp8_prob oldp = cpi->common.fc.coef_probs[i][j][k][t];
          vp8_prob upd = vp8_coef_update_probs[i][j][k][t];
          int s = prob_update_savings(ct, oldp, newp, upd);

          if (cpi->common.frame_type != KEY_FRAME ||
              (cpi->common.frame_type == KEY_FRAME && newp != oldp)) {
            prev_coef_savings[t] += s;
          }
        } while (++t < ENTROPY_NODES);
      } while (++k < PREV_COEF_CONTEXTS);
      k = 0;
      do {
        /* We only update probabilities if we can save bits, except
         * for key frames where we have to update all probabilities
         * to get the equal probabilities across the prev coef
         * contexts.
         */
        if (prev_coef_savings[k] > 0 || cpi->common.frame_type == KEY_FRAME) {
          savings += prev_coef_savings[k];
        }
      } while (++k < ENTROPY_NODES);
    } while (++j < COEF_BANDS);
  } while (++i < BLOCK_TYPES);
  return savings;
}

    private static int default_coef_context_savings(VP8_COMP* cpi)
    {
  MACROBLOCK* x = &cpi->mb;
  int savings = 0;
  int i = 0;
  do {
    int j = 0;
    do {
      int k = 0;
      do {
        /* at every context */

        /* calc probs and branch cts for this frame only */
        int t = 0; /* token/prob index */

        vp8_tree_probs_from_distribution(
            MAX_ENTROPY_TOKENS, vp8_coef_encodings, vp8_coef_tree,
            (byte*)&(cpi->frame_coef_probs[i][j][k]), (A2<uint>*)&(cpi->frame_branch_ct[i][j][k]),
            (uint*)&(x->coef_counts[i][j][k]), 256, 1);

        do {
          uint* ct = (uint*)&(cpi->frame_branch_ct[i][j][k][t]);
          vp8_prob newp = cpi->frame_coef_probs[i][j][k][t];
          vp8_prob oldp = cpi->common.fc.coef_probs[i][j][k][t];
          vp8_prob upd = vp8_coef_update_probs[i][j][k][t];
          int s = prob_update_savings(ct, oldp, newp, upd);

          if (s > 0) {
            savings += s;
          }
        } while (++t < ENTROPY_NODES);
      } while (++k < PREV_COEF_CONTEXTS);
    } while (++j < COEF_BANDS);
  } while (++i < BLOCK_TYPES);
  return savings;
}

    internal static void vp8_calc_ref_frame_costs(int* ref_frame_cost, int prob_intra, int prob_last, int prob_garf)
    {
  Debug.Assert(prob_intra >= 0);
  Debug.Assert(prob_intra <= 255);
  Debug.Assert(prob_last >= 0);
  Debug.Assert(prob_last <= 255);
  Debug.Assert(prob_garf >= 0);
  Debug.Assert(prob_garf <= 255);
  ref_frame_cost[INTRA_FRAME] = ((int)vp8_prob_cost[prob_intra]);
  ref_frame_cost[LAST_FRAME] =
      (int)((vp8_prob_cost[(255 - (prob_intra))]) + (vp8_prob_cost[prob_last]));
  ref_frame_cost[GOLDEN_FRAME] = (int)((vp8_prob_cost[(255 - (prob_intra))]) +
                                 (vp8_prob_cost[(255 - (prob_last))]) +
                                 (vp8_prob_cost[prob_garf]));
  ref_frame_cost[ALTREF_FRAME] = (int)((vp8_prob_cost[(255 - (prob_intra))]) +
                                 (vp8_prob_cost[(255 - (prob_last))]) +
                                 (vp8_prob_cost[(255 - (prob_garf))]));
}

    internal static int vp8_estimate_entropy_savings(VP8_COMP* cpi)
    {
  int savings = 0;

  int* rfct = cpi->mb.count_mb_ref_frame_usage;
  int rf_intra = rfct[INTRA_FRAME];
  int rf_inter = rfct[LAST_FRAME] + rfct[GOLDEN_FRAME] + rfct[ALTREF_FRAME];
  int new_intra; int new_last; int new_garf; int oldtotal; int newtotal;
  int* ref_frame_cost = stackalloc int[MAX_REF_FRAMES];

  ;

  if (cpi->common.frame_type != KEY_FRAME) {
    if ((new_intra = rf_intra * 255 / (rf_intra + rf_inter)) == 0) new_intra = 1;

    new_last = (rf_inter != 0) ? (rfct[LAST_FRAME] * 255) / rf_inter : 128;

    new_garf = ((rfct[GOLDEN_FRAME] + rfct[ALTREF_FRAME]) != 0)
                   ? (rfct[GOLDEN_FRAME] * 255) /
                         (rfct[GOLDEN_FRAME] + rfct[ALTREF_FRAME])
                   : 128;

    vp8_calc_ref_frame_costs(ref_frame_cost, new_intra, new_last, new_garf);

    newtotal = rfct[INTRA_FRAME] * ref_frame_cost[INTRA_FRAME] +
               rfct[LAST_FRAME] * ref_frame_cost[LAST_FRAME] +
               rfct[GOLDEN_FRAME] * ref_frame_cost[GOLDEN_FRAME] +
               rfct[ALTREF_FRAME] * ref_frame_cost[ALTREF_FRAME];

    /* old costs */
    vp8_calc_ref_frame_costs(ref_frame_cost, cpi->prob_intra_coded,
                             cpi->prob_last_coded, cpi->prob_gf_coded);

    oldtotal = rfct[INTRA_FRAME] * ref_frame_cost[INTRA_FRAME] +
               rfct[LAST_FRAME] * ref_frame_cost[LAST_FRAME] +
               rfct[GOLDEN_FRAME] * ref_frame_cost[GOLDEN_FRAME] +
               rfct[ALTREF_FRAME] * ref_frame_cost[ALTREF_FRAME];

    savings += (oldtotal - newtotal) / 256;
  }

  if ((cpi->oxcf.error_resilient_mode & VPX_ERROR_RESILIENT_PARTITIONS) != 0) {
    savings += independent_coef_context_savings(cpi);
  } else {
    savings += default_coef_context_savings(cpi);
  }

  return savings;
}

    internal static void vp8_update_coef_probs(VP8_COMP* cpi)
    {
  int* prev_coef_savings = stackalloc int[ENTROPY_NODES];
  int i = 0;
  vp8_writer* w = (BOOL_CODER*)&(cpi->bc);

  ;

  do {
    int j = 0;

    do {
      int k = 0;
      memset(prev_coef_savings, 0, 11 * sizeof(int));
      if ((cpi->oxcf.error_resilient_mode & VPX_ERROR_RESILIENT_PARTITIONS) != 0) {
        for (k = 0; k < PREV_COEF_CONTEXTS; ++k) {
          int t; /* token/prob index */
          for (t = 0; t < ENTROPY_NODES; ++t) {
            uint* ct = (uint*)&(cpi->frame_branch_ct[i][j][k][t]);
            vp8_prob newp = cpi->frame_coef_probs[i][j][k][t];
            vp8_prob oldp = cpi->common.fc.coef_probs[i][j][k][t];
            vp8_prob upd = vp8_coef_update_probs[i][j][k][t];

            prev_coef_savings[t] += prob_update_savings(ct, oldp, newp, upd);
          }
        }
        k = 0;
      }
      do {
        /* note: use result from vp8_estimate_entropy_savings, so no
         * need to call vp8_tree_probs_from_distribution here.
         */

        /* at every context */

        /* calc probs and branch cts for this frame only */
        int t = 0; /* token/prob index */

        do {
          vp8_prob newp = cpi->frame_coef_probs[i][j][k][t];

          vp8_prob* Pold = ((byte*)&(cpi->common.fc.coef_probs[i][j][k])) + t;
          vp8_prob upd = vp8_coef_update_probs[i][j][k][t];

          int s = prev_coef_savings[t];
          int u = 0;

          if ((cpi->oxcf.error_resilient_mode &
                VPX_ERROR_RESILIENT_PARTITIONS) == 0) {
            s = prob_update_savings((uint*)&(cpi->frame_branch_ct[i][j][k][t]), *Pold,
                                    newp, upd);
          }

          if (s > 0) u = 1;

          /* Force updates on key frames if the new is different,
           * so that we can be sure we end up with equal probabilities
           * over the prev coef contexts.
           */
          if (((cpi->oxcf.error_resilient_mode &
               VPX_ERROR_RESILIENT_PARTITIONS) != 0) &&
              cpi->common.frame_type == KEY_FRAME && newp != *Pold) {
            u = 1;
          }

          vp8_encode_bool(w, u, upd);

          if (u != 0) {
            /* send/use new probability */

            *Pold = newp;
            vp8_encode_value(w, newp, 8);
          }

        } while (++t < ENTROPY_NODES);

      } while (++k < PREV_COEF_CONTEXTS);
    } while (++j < COEF_BANDS);
  } while (++i < BLOCK_TYPES);
}

    private static void put_delta_q(vp8_writer* bc, int delta_q)
    {
  if (delta_q != 0) {
    vp8_encode_bool(bc,  1, ((vp8_prob)128));
    vp8_encode_value(bc, abs(delta_q), 4);

    if (delta_q < 0)
      vp8_encode_bool(bc,  1, ((vp8_prob)128));
    else
      vp8_encode_bool(bc,  0, ((vp8_prob)128));
  } else
    vp8_encode_bool(bc,  0, ((vp8_prob)128));
}

    internal static void vp8_pack_bitstream(VP8_COMP* cpi, byte* dest, byte* dest_end, size_t* size)
    {
  int i; int j;
  VP8_HEADER oh;
  VP8_COMMON* pc = &cpi->common;
  vp8_writer* bc = (BOOL_CODER*)&(cpi->bc);
  MACROBLOCKD* xd = &cpi->mb.e_mbd;
  int extra_bytes_packed = 0;

  byte* cx_data = dest;
  byte* cx_data_end = dest_end;
  int* mb_feature_data_bits;

  oh.show_frame = (uint)((int)pc->show_frame);
  oh.type = (uint)((int)pc->frame_type);
  oh.version = (uint)(pc->version);
  oh.first_partition_length_in_bytes = 0;

  mb_feature_data_bits = vp8_mb_feature_data_bits;

  bc[0].error = &pc->error;

  validate_buffer(cx_data, 3, cx_data_end, &pc->error);
  cx_data += 3;

  /* every keyframe send startcode, width, height, scale factor, clamp
   * and color type
   */
  if (oh.type == KEY_FRAME) {
    int v;

    validate_buffer(cx_data, 7, cx_data_end, &pc->error);

    /* Start / synch code */
    cx_data[0] = 0x9D;
    cx_data[1] = 0x01;
    cx_data[2] = 0x2a;

    /* Pack scale and frame size into 16 bits. Store it 8 bits at a time.
     * https://tools.ietf.org/html/rfc6386
     * 9.1. Uncompressed Data Chunk
     * 16 bits      :     (2 bits Horizontal Scale << 14) | Width (14 bits)
     * 16 bits      :     (2 bits Vertical Scale << 14) | Height (14 bits)
     */
    v = (pc->horiz_scale << 14) | pc->Width;
    cx_data[3] = (byte)(v & 0xff);
    cx_data[4] = (byte)(v >> 8);

    v = (pc->vert_scale << 14) | pc->Height;
    cx_data[5] = (byte)(v & 0xff);
    cx_data[6] = (byte)(v >> 8);

    extra_bytes_packed = 7;
    cx_data += extra_bytes_packed;

    vp8_start_encode(bc, cx_data, cx_data_end);

    /* signal clr type */
    vp8_encode_bool(bc,  0, ((vp8_prob)128));
    vp8_encode_bool(bc,  pc->clamp_type, ((vp8_prob)128));

  } else {
    vp8_start_encode(bc, cx_data, cx_data_end);
  }

  /* Signal whether or not Segmentation is enabled */
  vp8_encode_bool(bc,  xd->segmentation_enabled, ((vp8_prob)128));

  /*  Indicate which features are enabled */
  if ((xd->segmentation_enabled) != 0) {
    /* Signal whether or not the segmentation map is being updated. */
    vp8_encode_bool(bc,  xd->update_mb_segmentation_map, ((vp8_prob)128));
    vp8_encode_bool(bc,  xd->update_mb_segmentation_data, ((vp8_prob)128));

    if ((xd->update_mb_segmentation_data) != 0) {
      sbyte Data;

      vp8_encode_bool(bc,  xd->mb_segment_abs_delta, ((vp8_prob)128));

      /* For each segmentation feature (Quant and loop filter level) */
      for (i = 0; i < MB_LVL_MAX; ++i) {
        /* For each of the segments */
        for (j = 0; j < MAX_MB_SEGMENTS; ++j) {
          Data = xd->segment_feature_data[i][j];

          /* Frame level data */
          if (Data != 0) {
            vp8_encode_bool(bc,  1, ((vp8_prob)128));

            if (Data < 0) {
              Data = (sbyte)(-Data);
              vp8_encode_value(bc, Data, mb_feature_data_bits[i]);
              vp8_encode_bool(bc,  1, ((vp8_prob)128));
            } else {
              vp8_encode_value(bc, Data, mb_feature_data_bits[i]);
              vp8_encode_bool(bc,  0, ((vp8_prob)128));
            }
          } else
            vp8_encode_bool(bc,  0, ((vp8_prob)128));
        }
      }
    }

    if ((xd->update_mb_segmentation_map) != 0) {
      /* Write the probs used to decode the segment id for each mb */
      for (i = 0; i < MB_FEATURE_TREE_PROBS; ++i) {
        int Data = xd->mb_segment_tree_probs[i];

        if (Data != 255) {
          vp8_encode_bool(bc,  1, ((vp8_prob)128));
          vp8_encode_value(bc, Data, 8);
        } else
          vp8_encode_bool(bc,  0, ((vp8_prob)128));
      }
    }
  }

  vp8_encode_bool(bc,  pc->filter_type, ((vp8_prob)128));
  vp8_encode_value(bc, pc->filter_level, 6);
  vp8_encode_value(bc, pc->sharpness_level, 3);

  /* Write out loop filter deltas applied at the MB level based on mode
   * or ref frame (if they are enabled).
   */
  vp8_encode_bool(bc,  xd->mode_ref_lf_delta_enabled, ((vp8_prob)128));

  if ((xd->mode_ref_lf_delta_enabled) != 0) {
    /* Do the deltas need to be updated */
    int send_update = ((((xd->mode_ref_lf_delta_update) != 0) || ((cpi->oxcf.error_resilient_mode) != 0)) ? 1 : 0);

    vp8_encode_bool(bc,  send_update, ((vp8_prob)128));
    if (send_update != 0) {
      int Data;

      /* Send update */
      for (i = 0; i < MAX_REF_LF_DELTAS; ++i) {
        Data = xd->ref_lf_deltas[i];

        /* Frame level data */
        if (xd->ref_lf_deltas[i] != xd->last_ref_lf_deltas[i] ||
            ((cpi->oxcf.error_resilient_mode) != 0)) {
          xd->last_ref_lf_deltas[i] = xd->ref_lf_deltas[i];
          vp8_encode_bool(bc,  1, ((vp8_prob)128));

          if (Data > 0) {
            vp8_encode_value(bc, (Data & 0x3F), 6);
            vp8_encode_bool(bc,  0, ((vp8_prob)128)); /* sign */
          } else {
            Data = -Data;
            vp8_encode_value(bc, (Data & 0x3F), 6);
            vp8_encode_bool(bc,  1, ((vp8_prob)128)); /* sign */
          }
        } else
          vp8_encode_bool(bc,  0, ((vp8_prob)128));
      }

      /* Send update */
      for (i = 0; i < MAX_MODE_LF_DELTAS; ++i) {
        Data = xd->mode_lf_deltas[i];

        if (xd->mode_lf_deltas[i] != xd->last_mode_lf_deltas[i] ||
            ((cpi->oxcf.error_resilient_mode) != 0)) {
          xd->last_mode_lf_deltas[i] = xd->mode_lf_deltas[i];
          vp8_encode_bool(bc,  1, ((vp8_prob)128));

          if (Data > 0) {
            vp8_encode_value(bc, (Data & 0x3F), 6);
            vp8_encode_bool(bc,  0, ((vp8_prob)128)); /* sign */
          } else {
            Data = -Data;
            vp8_encode_value(bc, (Data & 0x3F), 6);
            vp8_encode_bool(bc,  1, ((vp8_prob)128)); /* sign */
          }
        } else
          vp8_encode_bool(bc,  0, ((vp8_prob)128));
      }
    }
  }

  /* signal here is multi token partition is enabled */
  vp8_encode_value(bc, pc->multi_token_partition, 2);

  /* Frame Qbaseline quantizer index */
  vp8_encode_value(bc, pc->base_qindex, 7);

  /* Transmit Dc, Second order and Uv quantizer delta information */
  put_delta_q(bc, pc->y1dc_delta_q);
  put_delta_q(bc, pc->y2dc_delta_q);
  put_delta_q(bc, pc->y2ac_delta_q);
  put_delta_q(bc, pc->uvdc_delta_q);
  put_delta_q(bc, pc->uvac_delta_q);

  /* When there is a key frame all reference buffers are updated using
   * the new key frame
   */
  if (pc->frame_type != KEY_FRAME) {
    /* Should the GF or ARF be updated using the transmitted frame
     * or buffer
     */
    vp8_encode_bool(bc,  pc->refresh_golden_frame, ((vp8_prob)128));
    vp8_encode_bool(bc,  pc->refresh_alt_ref_frame, ((vp8_prob)128));

    /* If not being updated from current frame should either GF or ARF
     * be updated from another buffer
     */
    if ((pc->refresh_golden_frame) == 0)
      vp8_encode_value(bc, pc->copy_buffer_to_gf, 2);

    if ((pc->refresh_alt_ref_frame) == 0)
      vp8_encode_value(bc, pc->copy_buffer_to_arf, 2);

    /* Indicate reference frame sign bias for Golden and ARF frames
     * (always 0 for last frame buffer)
     */
    vp8_encode_bool(bc,  pc->ref_frame_sign_bias[GOLDEN_FRAME], ((vp8_prob)128));
    vp8_encode_bool(bc,  pc->ref_frame_sign_bias[ALTREF_FRAME], ((vp8_prob)128));
  }

  if ((cpi->oxcf.error_resilient_mode & VPX_ERROR_RESILIENT_PARTITIONS) != 0) {
    if (pc->frame_type == KEY_FRAME) {
      pc->refresh_entropy_probs = 1;
    } else {
      pc->refresh_entropy_probs = 0;
    }
  }

  vp8_encode_bool(bc,  pc->refresh_entropy_probs, ((vp8_prob)128));

  if (pc->frame_type != KEY_FRAME) vp8_encode_bool(bc,  pc->refresh_last_frame, ((vp8_prob)128));

  ;

  if (pc->refresh_entropy_probs == 0) {
    /* save a copy for later refresh */
    pc->lfc = pc->fc;
  }

  vp8_update_coef_probs(cpi);

  /* Write out the mb_no_coeff_skip flag */
  vp8_encode_bool(bc,  pc->mb_no_coeff_skip, ((vp8_prob)128));

  if (pc->frame_type == KEY_FRAME) {
    write_kfmodes(cpi);
  } else {
    pack_inter_mode_mvs(cpi);
  }

  vp8_stop_encode(bc);

  cx_data += bc->pos;

  oh.first_partition_length_in_bytes = cpi->bc[0].pos;

  /* update frame tag */
  {
    /* Pack partition size, show frame, version and frame type into to 24 bits.
     * Store it 8 bits at a time.
     * https://tools.ietf.org/html/rfc6386
     * 9.1. Uncompressed Data Chunk
     *    The uncompressed data chunk comprises a common (for key frames and
     *    interframes) 3-byte frame tag that contains four fields, as follows:
     *
     *    1.  A 1-bit frame type (0 for key frames, 1 for interframes).
     *
     *    2.  A 3-bit version number (0 - 3 are defined as four different
     *        profiles with different decoding complexity; other values may be
     *        defined for future variants of the VP8 data format).
     *
     *    3.  A 1-bit show_frame flag (0 when current frame is not for display,
     *        1 when current frame is for display).
     *
     *    4.  A 19-bit field containing the size of the first data partition in
     *        bytes
     */
    int v = (int)((oh.first_partition_length_in_bytes << 5) | (oh.show_frame << 4) |
            (oh.version << 1) | oh.type);

    dest[0] = (byte)(v & 0xff);
    dest[1] = (byte)((v >> 8) & 0xff);
    dest[2] = (byte)(v >> 16);
  }

  *size = (nuint)(VP8_HEADER_SIZE + extra_bytes_packed + cpi->bc[0].pos);

  cpi->partition_sz[0] = (uint)*size;

  if (pc->multi_token_partition != ONE_PARTITION) {
    int num_part = 1 << pc->multi_token_partition;

    /* partition size table at the end of first partition */
    cpi->partition_sz[0] += unchecked((uint)(3 * (num_part - 1)));
    *size += unchecked((nuint)(3 * (num_part - 1)));

    validate_buffer(cx_data, (nuint)(3 * (num_part - 1)), cx_data_end, &pc->error);

    for (i = 1; i < num_part + 1; ++i) {
      cpi->bc[i].error = &pc->error;
    }

    pack_tokens_into_partitions(cpi, cx_data + 3 * (num_part - 1), cx_data_end,
                                num_part);

    for (i = 1; i < num_part; ++i) {
      cpi->partition_sz[i] = cpi->bc[i].pos;
      write_partition_size(cx_data, (int)(cpi->partition_sz[i]));
      cx_data += 3;
      *size += cpi->partition_sz[i]; /* add to total */
    }

    /* add last partition to total size */
    cpi->partition_sz[i] = cpi->bc[i].pos;
    *size += cpi->partition_sz[i];
  } else {
    bc[1].error = &pc->error;

    vp8_start_encode(&cpi->bc[1], cx_data, cx_data_end);

    if ((vpx_atomic_load_acquire(&cpi->b_multi_threaded)) != 0) {
      pack_mb_row_tokens(cpi, &cpi->bc[1]);
    } else {
      vp8_pack_tokens(&cpi->bc[1], cpi->tok, (int)(cpi->tok_count));
    }

    vp8_stop_encode(&cpi->bc[1]);

    *size += cpi->bc[1].pos;
    cpi->partition_sz[1] = cpi->bc[1].pos;
  }
}
}
