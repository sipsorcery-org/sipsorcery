//-----------------------------------------------------------------------------
// Filename: vp9_mvref_common.cs
//
// Description: Port of:
//  - vp9/common/vp9_mvref_common.h
//  - vp9/common/vp9_mvref_common.c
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
 *  Copyright (c) 2012 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_mvref_common
{
    // ---- vp9_mvref_common.h ----

    internal const int LEFT_TOP_MARGIN = ((VP9_ENC_BORDER_IN_PIXELS - VP9_INTERP_EXTEND) << 3);
    internal const int RIGHT_BOTTOM_MARGIN = ((VP9_ENC_BORDER_IN_PIXELS - VP9_INTERP_EXTEND) << 3);

    internal const int MVREF_NEIGHBOURS = 8;


    // enum motion_vector_context
    internal const int BOTH_ZERO = 0;
    internal const int ZERO_PLUS_PREDICTED = 1;
    internal const int BOTH_PREDICTED = 2;
    internal const int NEW_PLUS_NON_INTRA = 3;
    internal const int BOTH_NEW = 4;
    internal const int INTRA_PLUS_NON_INTRA = 5;
    internal const int BOTH_INTRA = 6;
    internal const int INVALID_CASE = 9;

    // This is used to figure out a context for the ref blocks. The code flattens
    // an array that would have 3 possible counts (0, 1 & 2) for 3 choices by
    // adding 9 for each intra block, 3 for each zero mv and 1 for each new
    // motion vector. This single number is then converted into a context
    // with a single lookup ( counter_to_context ).
    internal static readonly int* mode_2_counter = Tab.I32(
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 0, 0, 3, 1);

    // There are 3^3 different combinations of 3 counts that can be either 0,1 or
    // 2. However the actual count can never be greater than 2 so the highest
    // counter we need is 18. 9 is an invalid counter that's never used.
    internal static readonly int* counter_to_context = Tab.I32(
        BOTH_PREDICTED, NEW_PLUS_NON_INTRA, BOTH_NEW, ZERO_PLUS_PREDICTED, NEW_PLUS_NON_INTRA, INVALID_CASE, BOTH_ZERO, INVALID_CASE, INVALID_CASE, INTRA_PLUS_NON_INTRA, INTRA_PLUS_NON_INTRA, INVALID_CASE, INTRA_PLUS_NON_INTRA, INVALID_CASE, INVALID_CASE, INVALID_CASE,
        INVALID_CASE, INVALID_CASE, BOTH_INTRA);

    internal static readonly A8<POSITION>* mv_ref_blocks = Tab.Make<A8<POSITION>, int>(
        -1, 0, 0, -1, -1, -1, -2, 0,
        0, -2, -2, -1, -1, -2, -2, -2,
        -1, 0, 0, -1, -1, -1, -2, 0,
        0, -2, -2, -1, -1, -2, -2, -2,
        -1, 0, 0, -1, -1, -1, -2, 0,
        0, -2, -2, -1, -1, -2, -2, -2,
        -1, 0, 0, -1, -1, -1, -2, 0,
        0, -2, -2, -1, -1, -2, -2, -2,
        0, -1, -1, 0, 1, -1, -1, -1,
        0, -2, -2, 0, -2, -1, -1, -2,
        -1, 0, 0, -1, -1, 1, -1, -1,
        -2, 0, 0, -2, -1, -2, -2, -1,
        -1, 0, 0, -1, -1, 1, 1, -1,
        -1, -1, -3, 0, 0, -3, -3, -3,
        0, -1, -1, 0, 2, -1, -1, -1,
        -1, 1, 0, -3, -3, 0, -3, -3,
        -1, 0, 0, -1, -1, 2, -1, -1,
        1, -1, -3, 0, 0, -3, -3, -3,
        -1, 1, 1, -1, -1, 2, 2, -1,
        -1, -1, -3, 0, 0, -3, -3, -3,
        0, -1, -1, 0, 4, -1, -1, 2,
        -1, -1, 0, -3, -3, 0, 2, -1,
        -1, 0, 0, -1, -1, 4, 2, -1,
        -1, -1, -3, 0, 0, -3, -1, 2,
        -1, 3, 3, -1, -1, 4, 4, -1,
        -1, -1, -1, 0, 0, -1, -1, 6);

    internal static readonly A2<int>* idx_n_column_to_subblock = Tab.Make<A2<int>, int>(
        1, 2, 1, 3, 3, 2, 3, 3);

    // clamp_mv_ref
    internal const int MV_BORDER = (16 << 3);

    internal static void clamp_mv_ref(MV* mv, MACROBLOCKD* xd)
    {
  clamp_mv(mv, xd->mb_to_left_edge - MV_BORDER,
           xd->mb_to_right_edge + MV_BORDER, xd->mb_to_top_edge - MV_BORDER,
           xd->mb_to_bottom_edge + MV_BORDER);
}

    // This function returns either the appropriate sub block or block's mv
    // on whether the block_size < 8x8 and we have check_sub_blocks set.
    internal static int_mv get_sub_block_mv(MODE_INFO* candidate, int which_mv, int search_col, int block_idx)
    {
  return block_idx >= 0 && candidate->sb_type < BLOCK_8X8
             ? candidate
                   ->bmi[idx_n_column_to_subblock[block_idx][search_col == 0 ? 1 : 0]]
                   .as_mv[which_mv]
             : candidate->mv[which_mv];
}

    // Performs mv sign inversion if indicated by the reference frame combination.
    internal static int_mv scale_mv(MODE_INFO* mi, int @ref, MV_REFERENCE_FRAME this_ref_frame, int* ref_sign_bias)
    {
  int_mv mv = mi->mv[@ref];
  if (ref_sign_bias[mi->ref_frame[@ref]] != ref_sign_bias[this_ref_frame]) {
    mv.as_mv.row *= -1;
    mv.as_mv.col *= -1;
  }
  return mv;
}

    // This macro is used to add a motion vector mv_ref list if it isn't
    // already in the list.  If it's the second motion vector it will also
    // skip all additional processing and jump to Done!

    // If either reference frame is different, not INTRA, and they
    // are different from each other scale and add the mv to our list.

    // Checks that the given mi_row, mi_col and search point
    // are inside the borders of the tile.
    internal static int is_inside(TileInfo* tile, int mi_col, int mi_row, int mi_rows, POSITION* mi_pos)
    {
  return ((!(mi_row + mi_pos->row < 0 ||
           mi_col + mi_pos->col < tile->mi_col_start ||
           mi_row + mi_pos->row >= mi_rows ||
           mi_col + mi_pos->col >= tile->mi_col_end)) ? 1 : 0);
}

    // TODO(jingning): this mv clamping function should be block size dependent.
    internal static void clamp_mv2(MV* mv, MACROBLOCKD* xd)
    {
  clamp_mv(mv, xd->mb_to_left_edge - LEFT_TOP_MARGIN,
           xd->mb_to_right_edge + RIGHT_BOTTOM_MARGIN,
           xd->mb_to_top_edge - LEFT_TOP_MARGIN,
           xd->mb_to_bottom_edge + RIGHT_BOTTOM_MARGIN);
}

    internal static void lower_mv_precision(MV* mv, int allow_hp)
    {
  int use_hp = (((allow_hp != 0) && ((use_mv_hp(mv)) != 0)) ? 1 : 0);
  if (use_hp == 0) {
    if ((mv->row & 1) != 0) mv->row += unchecked((short)(mv->row > 0 ? -1 : 1));
    if ((mv->col & 1) != 0) mv->col += unchecked((short)(mv->col > 0 ? -1 : 1));
  }
}

    // check a list of motion vectors by sad score using a number rows of pixels
    // above and a number cols of pixels in the left to select the one with best
    // score to use as ref motion vector

    // ---- vp9_mvref_common.c ----

    // This function searches the neighborhood of a given MB/SB
    // to try and find candidate reference vectors.
    private static void find_mv_refs_idx(VP9_COMMON* cm, MACROBLOCKD* xd, MODE_INFO* mi, MV_REFERENCE_FRAME ref_frame, int_mv* mv_ref_list, int block, int mi_row, int mi_col, uint8_t* mode_context)
    {
  int* ref_sign_bias = cm->ref_frame_sign_bias;
  int i; int refmv_count = 0;
  POSITION* mv_ref_search = (POSITION*)&mv_ref_blocks[mi->sb_type];
  int different_ref_found = 0;
  int context_counter = 0;
  MV_REF* prev_frame_mvs = ((cm->use_prev_frame_mvs) != 0)
          ? cm->prev_frame->mvs + mi_row * cm->mi_cols + mi_col
          : null;
  TileInfo* tile = &xd->tile;

  // Blank the reference vector list
  memset(mv_ref_list, 0, sizeof(int_mv) * MAX_MV_REF_CANDIDATES);

  // The nearest 2 blocks are treated differently
  // if the size < 8x8 we get the mv from the bmi substructure,
  // and we also need to keep a mode count.
  for (i = 0; i < 2; ++i) {
    POSITION* mv_ref = &mv_ref_search[i];
    if ((is_inside(tile, mi_col, mi_row, cm->mi_rows, mv_ref)) != 0) {
      MODE_INFO* candidate_mi = xd->mi[mv_ref->col + mv_ref->row * xd->mi_stride];
      // Keep counts for entropy encoding.
      context_counter += mode_2_counter[candidate_mi->mode];
      different_ref_found = 1;

      if (candidate_mi->ref_frame[0] == ref_frame)
        do {                                                      
    if (
                        (refmv_count != 0)) {                                      
      if ((get_sub_block_mv(candidate_mi, 0, mv_ref->col, block)).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[(
                        refmv_count)] = (get_sub_block_mv(candidate_mi, 0, mv_ref->col, block));                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[(
                        refmv_count)++] = (get_sub_block_mv(candidate_mi, 0, mv_ref->col, block));                
    }                                                       
  } while (0 != 0);
      else if (candidate_mi->ref_frame[1] == ref_frame)
        do {                                                      
    if (
                        (refmv_count != 0)) {                                      
      if ((get_sub_block_mv(candidate_mi, 1, mv_ref->col, block)).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[(
                        refmv_count)] = (get_sub_block_mv(candidate_mi, 1, mv_ref->col, block));                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[(
                        refmv_count)++] = (get_sub_block_mv(candidate_mi, 1, mv_ref->col, block));                
    }                                                       
  } while (0 != 0);
    }
  }

  // Check the rest of the neighbors in much the same way
  // as before except we don't need to keep track of sub blocks or
  // mode counts.
  for (; i < MVREF_NEIGHBOURS; ++i) {
    POSITION* mv_ref = &mv_ref_search[i];
    if ((is_inside(tile, mi_col, mi_row, cm->mi_rows, mv_ref)) != 0) {
      MODE_INFO* candidate_mi = xd->mi[mv_ref->col + mv_ref->row * xd->mi_stride];
      different_ref_found = 1;

      if (candidate_mi->ref_frame[0] == ref_frame)
        do {                                                      
    if ( (refmv_count != 0)) {                                      
      if ((candidate_mi->mv[0]).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[( refmv_count)] = (candidate_mi->mv[0]);                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[( refmv_count)++] = (candidate_mi->mv[0]);                
    }                                                       
  } while (0 != 0);
      else if (candidate_mi->ref_frame[1] == ref_frame)
        do {                                                      
    if ( (refmv_count != 0)) {                                      
      if ((candidate_mi->mv[1]).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[( refmv_count)] = (candidate_mi->mv[1]);                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[( refmv_count)++] = (candidate_mi->mv[1]);                
    }                                                       
  } while (0 != 0);
    }
  }

  // Check the last frame's mode and mv info.
  if ((cm->use_prev_frame_mvs) != 0) {
    if (prev_frame_mvs->ref_frame[0] == ref_frame) {
      do {                                                      
    if ( (refmv_count != 0)) {                                      
      if ((prev_frame_mvs->mv[0]).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[( refmv_count)] = (prev_frame_mvs->mv[0]);                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[( refmv_count)++] = (prev_frame_mvs->mv[0]);                
    }                                                       
  } while (0 != 0);
    } else if (prev_frame_mvs->ref_frame[1] == ref_frame) {
      do {                                                      
    if ( (refmv_count != 0)) {                                      
      if ((prev_frame_mvs->mv[1]).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[( refmv_count)] = (prev_frame_mvs->mv[1]);                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[( refmv_count)++] = (prev_frame_mvs->mv[1]);                
    }                                                       
  } while (0 != 0);
    }
  }

  // Since we couldn't find 2 mvs from the same reference frame
  // go back through the neighbors and find motion vectors from
  // different reference frames.
  if (different_ref_found != 0) {
    for (i = 0; i < MVREF_NEIGHBOURS; ++i) {
      POSITION* mv_ref = &mv_ref_search[i];
      if ((is_inside(tile, mi_col, mi_row, cm->mi_rows, mv_ref)) != 0) {
        MODE_INFO* candidate_mi = xd->mi[mv_ref->col + mv_ref->row * xd->mi_stride];

        // If the candidate is INTRA we don't want to consider its mv.
        do {                                                                        
    if ((is_inter_block(candidate_mi)) != 0) {                                               
      if ((candidate_mi)-> ref_frame[0] != ( ref_frame))                                
        do {                                                      
    if (        
                        
                                 (refmv_count != 0)) {                                      
      if ((scale_mv((candidate_mi), 0,  ref_frame,  ref_sign_bias)).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[(        
                        
                                 refmv_count)] = (scale_mv((candidate_mi), 0,  ref_frame,  ref_sign_bias));                
        goto   Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[(        
                        
                                 refmv_count)++] = (scale_mv((candidate_mi), 0,  ref_frame,  ref_sign_bias));                
    }                                                       
  } while (0 != 0);                      
      if (((has_second_ref(candidate_mi)) != 0) && (candidate_mi)-> ref_frame[1] != ( ref_frame) &&      
          (candidate_mi)->mv[1].as_int != (candidate_mi)->mv[0].as_int)                       
        do {                                                      
    if (        
                        
                                 (refmv_count != 0)) {                                      
      if ((scale_mv((candidate_mi), 1,  ref_frame,  ref_sign_bias)).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[(        
                        
                                 refmv_count)] = (scale_mv((candidate_mi), 1,  ref_frame,  ref_sign_bias));                
        goto   Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[(        
                        
                                 refmv_count)++] = (scale_mv((candidate_mi), 1,  ref_frame,  ref_sign_bias));                
    }                                                       
  } while (0 != 0);                      
    }                                                                         
  } while (0 != 0);
      }
    }
  }

  // Since we still don't have a candidate we'll try the last frame.
  if ((cm->use_prev_frame_mvs) != 0) {
    if (prev_frame_mvs->ref_frame[0] != ref_frame &&
        prev_frame_mvs->ref_frame[0] > INTRA_FRAME) {
      int_mv mv = prev_frame_mvs->mv[0];
      if (ref_sign_bias[prev_frame_mvs->ref_frame[0]] !=
          ref_sign_bias[ref_frame]) {
        mv.as_mv.row *= -1;
        mv.as_mv.col *= -1;
      }
      do {                                                      
    if ( (refmv_count != 0)) {                                      
      if ((mv).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[( refmv_count)] = (mv);                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[( refmv_count)++] = (mv);                
    }                                                       
  } while (0 != 0);
    }

    if (prev_frame_mvs->ref_frame[1] > INTRA_FRAME &&
        prev_frame_mvs->ref_frame[1] != ref_frame &&
        prev_frame_mvs->mv[1].as_int != prev_frame_mvs->mv[0].as_int) {
      int_mv mv = prev_frame_mvs->mv[1];
      if (ref_sign_bias[prev_frame_mvs->ref_frame[1]] !=
          ref_sign_bias[ref_frame]) {
        mv.as_mv.row *= -1;
        mv.as_mv.col *= -1;
      }
      do {                                                      
    if ( (refmv_count != 0)) {                                      
      if ((mv).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[( refmv_count)] = (mv);                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[( refmv_count)++] = (mv);                
    }                                                       
  } while (0 != 0);
    }
  }

Done:

  mode_context[ref_frame] = (byte)counter_to_context[context_counter];

  // Clamp vectors
  for (i = 0; i < MAX_MV_REF_CANDIDATES; ++i)
    clamp_mv_ref(&mv_ref_list[i].as_mv, xd);
}

    internal static void vp9_find_mv_refs(VP9_COMMON* cm, MACROBLOCKD* xd, MODE_INFO* mi, MV_REFERENCE_FRAME ref_frame, int_mv* mv_ref_list, int mi_row, int mi_col, uint8_t* mode_context)
    {
  find_mv_refs_idx(cm, xd, mi, ref_frame, mv_ref_list, -1, mi_row, mi_col,
                   mode_context);
}

    internal static void vp9_find_best_ref_mvs(MACROBLOCKD* xd, int allow_hp, int_mv* mvlist, int_mv* nearest_mv, int_mv* near_mv)
    {
  int i;
  // Make sure all the candidates are properly clamped etc
  for (i = 0; i < MAX_MV_REF_CANDIDATES; ++i) {
    lower_mv_precision(&mvlist[i].as_mv, allow_hp);
    clamp_mv2(&mvlist[i].as_mv, xd);
  }
  *nearest_mv = mvlist[0];
  *near_mv = mvlist[1];
}

    internal static void vp9_append_sub8x8_mvs_for_idx(VP9_COMMON* cm, MACROBLOCKD* xd, int block, int @ref, int mi_row, int mi_col, int_mv* nearest_mv, int_mv* near_mv, uint8_t* mode_context)
    {
  int_mv* mv_list = stackalloc int_mv[MAX_MV_REF_CANDIDATES];
  MODE_INFO* mi = xd->mi[0];
  b_mode_info* bmi = (b_mode_info*)&(mi->bmi);
  int n;

  Debug.Assert(MAX_MV_REF_CANDIDATES == 2);

  find_mv_refs_idx(cm, xd, mi, mi->ref_frame[@ref], mv_list, block, mi_row,
                   mi_col, mode_context);

  near_mv->as_int = 0;
  switch (block) {
    case 0:
      nearest_mv->as_int = mv_list[0].as_int;
      near_mv->as_int = mv_list[1].as_int;
      break;
    case 1:
    case 2:
      nearest_mv->as_int = bmi[0].as_mv[@ref].as_int;
      for (n = 0; n < MAX_MV_REF_CANDIDATES; ++n)
        if (nearest_mv->as_int != mv_list[n].as_int) {
          near_mv->as_int = mv_list[n].as_int;
          break;
        }
      break;
    case 3: {
      int_mv* candidates = stackalloc int_mv[2+MAX_MV_REF_CANDIDATES];
      candidates[0] = bmi[1].as_mv[@ref];
      candidates[1] = bmi[0].as_mv[@ref];
      candidates[2] = mv_list[0];
      candidates[3] = mv_list[1];

      nearest_mv->as_int = bmi[2].as_mv[@ref].as_int;
      for (n = 0; n < 2 + MAX_MV_REF_CANDIDATES; ++n)
        if (nearest_mv->as_int != candidates[n].as_int) {
          near_mv->as_int = candidates[n].as_int;
          break;
        }
      break;
    }
    default: Debug.Assert(false, "Invalid block index.");
  break; }
}
}

internal unsafe struct POSITION
{
    public int row;
    public int col;
}
