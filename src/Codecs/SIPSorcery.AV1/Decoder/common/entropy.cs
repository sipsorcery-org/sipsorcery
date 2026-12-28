//-----------------------------------------------------------------------------
// Filename: entropy.cs
//
// Description: Port of:
//  - av1/common/entropy.h
//  - av1/common/entropy.c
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

internal static unsafe partial class entropy
{
    // ---- entropy.h ----

    internal const int TOKEN_CDF_Q_CTXS = 4;

    internal const int TXB_SKIP_CONTEXTS = 13;

    internal const int EOB_COEF_CONTEXTS = 9;

    internal const int SIG_COEF_CONTEXTS_2D = 26;
    internal const int SIG_COEF_CONTEXTS_1D = 16;
    internal const int SIG_COEF_CONTEXTS_EOB = 4;
    internal const int SIG_COEF_CONTEXTS = (SIG_COEF_CONTEXTS_2D + SIG_COEF_CONTEXTS_1D);

    internal const int COEFF_BASE_CONTEXTS = (SIG_COEF_CONTEXTS);
    internal const int DC_SIGN_CONTEXTS = 3;

    internal const int BR_TMP_OFFSET = 12;
    internal const int BR_REF_CAT = 4;
    internal const int LEVEL_CONTEXTS = 21;

    internal const int NUM_BASE_LEVELS = 2;

    internal const int BR_CDF_SIZE = (4);
    internal const int COEFF_BASE_RANGE = (4 * (BR_CDF_SIZE - 1));

    internal const int COEFF_CONTEXT_BITS = 3;
    internal const int COEFF_CONTEXT_MASK = ((1 << COEFF_CONTEXT_BITS) - 1);
    internal const int MAX_BASE_BR_RANGE = (COEFF_BASE_RANGE + NUM_BASE_LEVELS + 1);

    internal const int BASE_CONTEXT_POSITION_NUM = 12;

    // enum (anonymous)
    internal const int TX_CLASS_2D = 0;
    internal const int TX_CLASS_HORIZ = 1;
    internal const int TX_CLASS_VERT = 2;
    internal const int TX_CLASSES = 3;

    internal const int DCT_MAX_VALUE = 16384;
    internal const int DCT_MAX_VALUE_HIGH10 = 65536;
    internal const int DCT_MAX_VALUE_HIGH12 = 262144;

    /* Coefficients are predicted via a 3-dimensional probability table indexed on
     * REF_TYPES, COEF_BANDS and COEF_CONTEXTS. */
    internal const int REF_TYPES = 2;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int combine_entropy_contexts(ENTROPY_CONTEXT a, ENTROPY_CONTEXT b)
    {
  return ((a != 0) ? 1 : 0) + ((b != 0) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_entropy_context(TX_SIZE tx_size, ENTROPY_CONTEXT* a, ENTROPY_CONTEXT* l)
    {
  ENTROPY_CONTEXT above_ec = 0; ENTROPY_CONTEXT left_ec = 0;

  switch (tx_size) {
    case TX_4X4:
      above_ec = (byte)((a[0] != 0) ? 1 : 0);
      left_ec = (byte)((l[0] != 0) ? 1 : 0);
      break;
    case TX_4X8:
      above_ec = (byte)((a[0] != 0) ? 1 : 0);
      left_ec = (byte)((!((*( uint16_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_8X4:
      above_ec = (byte)((!((*( uint16_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((l[0] != 0) ? 1 : 0);
      break;
    case TX_8X16:
      above_ec = (byte)((!((*( uint16_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint32_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_16X8:
      above_ec = (byte)((!((*( uint32_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint16_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_16X32:
      above_ec = (byte)((!((*( uint32_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint64_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_32X16:
      above_ec = (byte)((!((*( uint64_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint32_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_8X8:
      above_ec = (byte)((!((*( uint16_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint16_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_16X16:
      above_ec = (byte)((!((*( uint32_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint32_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_32X32:
      above_ec = (byte)((!((*( uint64_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint64_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_64X64:
      above_ec = (byte)((!((*(uint64_t *)a | *(uint64_t *)(a + 8)) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*(uint64_t *)l | *(uint64_t *)(l + 8)) == 0)) ? 1 : 0);
      break;
    case TX_32X64:
      above_ec = (byte)((!((*( uint64_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*(uint64_t *)l | *(uint64_t *)(l + 8)) == 0)) ? 1 : 0);
      break;
    case TX_64X32:
      above_ec = (byte)((!((*(uint64_t *)a | *(uint64_t *)(a + 8)) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint64_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_4X16:
      above_ec = (byte)((a[0] != 0) ? 1 : 0);
      left_ec = (byte)((!((*( uint32_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_16X4:
      above_ec = (byte)((!((*( uint32_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((l[0] != 0) ? 1 : 0);
      break;
    case TX_8X32:
      above_ec = (byte)((!((*( uint16_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint64_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_32X8:
      above_ec = (byte)((!((*( uint64_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint16_t *)l) == 0)) ? 1 : 0);
      break;
    case TX_16X64:
      above_ec = (byte)((!((*( uint32_t *)a) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*(uint64_t *)l | *(uint64_t *)(l + 8)) == 0)) ? 1 : 0);
      break;
    case TX_64X16:
      above_ec = (byte)((!((*(uint64_t *)a | *(uint64_t *)(a + 8)) == 0)) ? 1 : 0);
      left_ec = (byte)((!((*( uint32_t *)l) == 0)) ? 1 : 0);
      break;
    default: Debug.Assert(false, "Invalid transform size."); break;
  }
  return combine_entropy_contexts(above_ec, left_ec);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_SIZE get_txsize_entropy_ctx(TX_SIZE txsize)
    {
  return (TX_SIZE)((txsize_sqr_map[txsize] + txsize_sqr_up_map[txsize] + 1) >>
                   1);
}

    // ---- entropy.c ----

    private static int get_q_ctx(int q)
    {
  if (q <= 20) return 0;
  if (q <= 60) return 1;
  if (q <= 120) return 2;
  return 3;
}

    internal static void av1_default_coef_probs(AV1_COMMON* cm)
    {
  int index = get_q_ctx(cm->quant_params.base_qindex);

  do {                                              
        memcpy((void*)&(cm->fc->txb_skip_cdf),  (void*)&av1_default_txb_skip_cdfs[index], (195 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->eob_extra_cdf),  (void*)&av1_default_eob_extra_cdfs[index], (270 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->dc_sign_cdf),  (void*)&av1_default_dc_sign_cdfs[index], (18 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->coeff_br_cdf),  (void*)&av1_default_coeff_lps_multi_cdfs[index], (1050 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->coeff_base_cdf),  (void*)&av1_default_coeff_base_multi_cdfs[index], (2100 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->coeff_base_eob_cdf), 
           (void*)&av1_default_coeff_base_eob_multi_cdfs[index], (160 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->eob_flag_cdf16),  (void*)&av1_default_eob_multi16_cdfs[index], (24 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->eob_flag_cdf32),  (void*)&av1_default_eob_multi32_cdfs[index], (28 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->eob_flag_cdf64),  (void*)&av1_default_eob_multi64_cdfs[index], (32 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->eob_flag_cdf128),  (void*)&av1_default_eob_multi128_cdfs[index], (36 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->eob_flag_cdf256),  (void*)&av1_default_eob_multi256_cdfs[index], (40 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->eob_flag_cdf512),  (void*)&av1_default_eob_multi512_cdfs[index], (44 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
  do {                                              
        memcpy((void*)&(cm->fc->eob_flag_cdf1024),  (void*)&av1_default_eob_multi1024_cdfs[index], (48 * sizeof(aom_cdf_prob)));                 
  } while (0 != 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void reset_cdf_symbol_counter(aom_cdf_prob* cdf_ptr, int num_cdfs, int cdf_stride, int nsymbs)
    {
  for (int i = 0; i < num_cdfs; i++) {
    cdf_ptr[i * cdf_stride + nsymbs] = 0;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void reset_nmv_counter(nmv_context* nmv)
    {
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)nmv->joints_cdf;                   
    int array_size = (int)(5 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 4) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 4) + 1),   4); 
  } while (0 != 0);
  for (int i = 0; i < 2; i++) {
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)nmv->comps[i].classes_cdf;                   
    int array_size = (int)(12 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MV_CLASSES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MV_CLASSES) + 1),   MV_CLASSES); 
  } while (0 != 0);
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(nmv->comps[i].class0_fp_cdf);                   
    int array_size = (int)(10 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MV_FP_SIZE) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MV_FP_SIZE) + 1),   MV_FP_SIZE); 
  } while (0 != 0);
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)nmv->comps[i].fp_cdf;                   
    int array_size = (int)(5 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MV_FP_SIZE) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MV_FP_SIZE) + 1),   MV_FP_SIZE); 
  } while (0 != 0);
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)nmv->comps[i].sign_cdf;                   
    int array_size = (int)(3 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)nmv->comps[i].class0_hp_cdf;                   
    int array_size = (int)(3 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)nmv->comps[i].hp_cdf;                   
    int array_size = (int)(3 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)nmv->comps[i].class0_cdf;                   
    int array_size = (int)(3 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( CLASS0_SIZE) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( CLASS0_SIZE) + 1),   CLASS0_SIZE); 
  } while (0 != 0);
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(nmv->comps[i].bits_cdf);                   
    int array_size = (int)(30 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  }
}

    internal static void av1_reset_cdf_symbol_counters(FRAME_CONTEXT* fc)
    {
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->txb_skip_cdf);                   
    int array_size = (int)(195 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->eob_extra_cdf);                   
    int array_size = (int)(270 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->dc_sign_cdf);                   
    int array_size = (int)(18 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->eob_flag_cdf16);                   
    int array_size = (int)(24 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 5) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 5) + 1),   5); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->eob_flag_cdf32);                   
    int array_size = (int)(28 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 6) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 6) + 1),   6); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->eob_flag_cdf64);                   
    int array_size = (int)(32 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 7) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 7) + 1),   7); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->eob_flag_cdf128);                   
    int array_size = (int)(36 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 8) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 8) + 1),   8); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->eob_flag_cdf256);                   
    int array_size = (int)(40 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 9) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 9) + 1),   9); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->eob_flag_cdf512);                   
    int array_size = (int)(44 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 10) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 10) + 1),   10); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->eob_flag_cdf1024);                   
    int array_size = (int)(48 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 11) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 11) + 1),   11); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->coeff_base_eob_cdf);                   
    int array_size = (int)(160 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 3) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 3) + 1),   3); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->coeff_base_cdf);                   
    int array_size = (int)(2100 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 4) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 4) + 1),   4); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->coeff_br_cdf);                   
    int array_size = (int)(1050 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( BR_CDF_SIZE) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( BR_CDF_SIZE) + 1),   BR_CDF_SIZE); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->newmv_cdf);                   
    int array_size = (int)(18 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->zeromv_cdf);                   
    int array_size = (int)(6 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->refmv_cdf);                   
    int array_size = (int)(18 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->drl_cdf);                   
    int array_size = (int)(9 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->inter_compound_mode_cdf);                   
    int array_size = (int)(72 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( INTER_COMPOUND_MODES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( INTER_COMPOUND_MODES) + 1),   INTER_COMPOUND_MODES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->compound_type_cdf);                   
    int array_size = (int)(66 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MASKED_COMPOUND_TYPES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MASKED_COMPOUND_TYPES) + 1),   MASKED_COMPOUND_TYPES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->wedge_idx_cdf);                   
    int array_size = (int)(374 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 16) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 16) + 1),   16); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->interintra_cdf);                   
    int array_size = (int)(12 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->wedge_interintra_cdf);                   
    int array_size = (int)(66 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->interintra_mode_cdf);                   
    int array_size = (int)(20 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( INTERINTRA_MODES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( INTERINTRA_MODES) + 1),   INTERINTRA_MODES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->motion_mode_cdf);                   
    int array_size = (int)(88 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MOTION_MODES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MOTION_MODES) + 1),   MOTION_MODES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->obmc_cdf);                   
    int array_size = (int)(66 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->palette_y_size_cdf);                   
    int array_size = (int)(56 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( PALETTE_SIZES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( PALETTE_SIZES) + 1),   PALETTE_SIZES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->palette_uv_size_cdf);                   
    int array_size = (int)(56 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( PALETTE_SIZES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( PALETTE_SIZES) + 1),   PALETTE_SIZES); 
  } while (0 != 0);
  for (int j = 0; j < PALETTE_SIZES; j++) {
    int nsymbs = j + PALETTE_MIN_SIZE;
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->palette_y_color_index_cdf[j]);                   
    int array_size = (int)(45 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size / 
                             ((PALETTE_COLORS) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs, 
                             ((PALETTE_COLORS) + 1),  nsymbs); 
  } while (0 != 0);
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->palette_uv_color_index_cdf[j]);                   
    int array_size = (int)(45 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size / 
                             ((PALETTE_COLORS) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs, 
                             ((PALETTE_COLORS) + 1),  nsymbs); 
  } while (0 != 0);
  }
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->palette_y_mode_cdf);                   
    int array_size = (int)(63 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->palette_uv_mode_cdf);                   
    int array_size = (int)(6 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->comp_inter_cdf);                   
    int array_size = (int)(15 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->single_ref_cdf);                   
    int array_size = (int)(54 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->comp_ref_type_cdf);                   
    int array_size = (int)(15 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->uni_comp_ref_cdf);                   
    int array_size = (int)(27 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->comp_ref_cdf);                   
    int array_size = (int)(27 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->comp_bwdref_cdf);                   
    int array_size = (int)(18 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->txfm_partition_cdf);                   
    int array_size = (int)(63 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->compound_index_cdf);                   
    int array_size = (int)(18 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->comp_group_idx_cdf);                   
    int array_size = (int)(18 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->skip_mode_cdfs);                   
    int array_size = (int)(9 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->skip_txfm_cdfs);                   
    int array_size = (int)(9 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->intra_inter_cdf);                   
    int array_size = (int)(12 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  reset_nmv_counter(&fc->nmvc);
  reset_nmv_counter(&fc->ndvc);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)fc->intrabc_cdf;                   
    int array_size = (int)(3 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->seg.pred_cdf);                   
    int array_size = (int)(9 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->seg.spatial_pred_seg_cdf);                   
    int array_size = (int)(27 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MAX_SEGMENTS) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MAX_SEGMENTS) + 1),   MAX_SEGMENTS); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->filter_intra_cdfs);                   
    int array_size = (int)(66 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)fc->filter_intra_mode_cdf;                   
    int array_size = (int)(6 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( FILTER_INTRA_MODES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( FILTER_INTRA_MODES) + 1),   FILTER_INTRA_MODES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)fc->switchable_restore_cdf;                   
    int array_size = (int)(4 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( RESTORE_SWITCHABLE_TYPES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( RESTORE_SWITCHABLE_TYPES) + 1),   RESTORE_SWITCHABLE_TYPES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)fc->wiener_restore_cdf;                   
    int array_size = (int)(3 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)fc->sgrproj_restore_cdf;                   
    int array_size = (int)(3 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2) + 1),   2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->y_mode_cdf);                   
    int array_size = (int)(56 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( INTRA_MODES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( INTRA_MODES) + 1),   INTRA_MODES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->uv_mode_cdf[0]);                   
    int array_size = (int)(195 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size / 
                           ((UV_INTRA_MODES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs, 
                           ((UV_INTRA_MODES) + 1),  UV_INTRA_MODES - 1); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->uv_mode_cdf[1]);                   
    int array_size = (int)(195 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( UV_INTRA_MODES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( UV_INTRA_MODES) + 1),   UV_INTRA_MODES); 
  } while (0 != 0);
  for (int i = 0; i < PARTITION_CONTEXTS; i++) {
    if (i < 4) {
      do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->partition_cdf[i]);                   
    int array_size = (int)(11 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  ((10) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  ((10) + 1),  4); 
  } while (0 != 0);
    } else if (i < 16) {
      do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->partition_cdf[i]);                   
    int array_size = (int)(11 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 10) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 10) + 1),   10); 
  } while (0 != 0);
    } else {
      do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->partition_cdf[i]);                   
    int array_size = (int)(11 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  ((10) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  ((10) + 1),  8); 
  } while (0 != 0);
    }
  }
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->switchable_interp_cdf);                   
    int array_size = (int)(64 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( SWITCHABLE_FILTERS) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( SWITCHABLE_FILTERS) + 1),   SWITCHABLE_FILTERS); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->kf_y_cdf);                   
    int array_size = (int)(350 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( INTRA_MODES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( INTRA_MODES) + 1),   INTRA_MODES); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->angle_delta_cdf);                   
    int array_size = (int)(64 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( 2 * MAX_ANGLE_DELTA + 1) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( 2 * MAX_ANGLE_DELTA + 1) + 1),   2 * MAX_ANGLE_DELTA + 1); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->tx_size_cdf[0]);                   
    int array_size = (int)(12 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size / 
                           ((MAX_TX_DEPTH + 1) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs, 
                           ((MAX_TX_DEPTH + 1) + 1),  MAX_TX_DEPTH); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->tx_size_cdf[1]);                   
    int array_size = (int)(12 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MAX_TX_DEPTH + 1) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MAX_TX_DEPTH + 1) + 1),   MAX_TX_DEPTH + 1); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->tx_size_cdf[2]);                   
    int array_size = (int)(12 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MAX_TX_DEPTH + 1) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MAX_TX_DEPTH + 1) + 1),   MAX_TX_DEPTH + 1); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->tx_size_cdf[3]);                   
    int array_size = (int)(12 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( MAX_TX_DEPTH + 1) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( MAX_TX_DEPTH + 1) + 1),   MAX_TX_DEPTH + 1); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)fc->delta_q_cdf;                   
    int array_size = (int)(5 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( DELTA_Q_PROBS + 1) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( DELTA_Q_PROBS + 1) + 1),   DELTA_Q_PROBS + 1); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)fc->delta_lf_cdf;                   
    int array_size = (int)(5 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( DELTA_LF_PROBS + 1) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( DELTA_LF_PROBS + 1) + 1),   DELTA_LF_PROBS + 1); 
  } while (0 != 0);
  for (int i = 0; i < FRAME_LF_COUNT; i++) {
    do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->delta_lf_multi_cdf[i]);                   
    int array_size = (int)(5 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( DELTA_LF_PROBS + 1) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( DELTA_LF_PROBS + 1) + 1),   DELTA_LF_PROBS + 1); 
  } while (0 != 0);
  }
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->intra_ext_tx_cdf[1]);                   
    int array_size = (int)(884 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  ((TX_TYPES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  ((TX_TYPES) + 1),  7); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->intra_ext_tx_cdf[2]);                   
    int array_size = (int)(884 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  ((TX_TYPES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  ((TX_TYPES) + 1),  5); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->inter_ext_tx_cdf[1]);                   
    int array_size = (int)(68 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  ((TX_TYPES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  ((TX_TYPES) + 1),  16); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->inter_ext_tx_cdf[2]);                   
    int array_size = (int)(68 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  ((TX_TYPES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  ((TX_TYPES) + 1),  12); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->inter_ext_tx_cdf[3]);                   
    int array_size = (int)(68 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  ((TX_TYPES) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  ((TX_TYPES) + 1),  2); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)fc->cfl_sign_cdf;                   
    int array_size = (int)(9 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( CFL_JOINT_SIGNS) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( CFL_JOINT_SIGNS) + 1),   CFL_JOINT_SIGNS); 
  } while (0 != 0);
  do {                                                               
    aom_cdf_prob* cdf_ptr = (aom_cdf_prob *)&(fc->cfl_alpha_cdf);                   
    int array_size = (int)(102 * sizeof(aom_cdf_prob)) / sizeof(aom_cdf_prob);      
    int num_cdfs = array_size /  (( CFL_ALPHABET_SIZE) + 1);                          
    reset_cdf_symbol_counter(cdf_ptr, num_cdfs,  (( CFL_ALPHABET_SIZE) + 1),   CFL_ALPHABET_SIZE); 
  } while (0 != 0);
}
}
