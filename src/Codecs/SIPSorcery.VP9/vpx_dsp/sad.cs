//-----------------------------------------------------------------------------
// Filename: sad.cs
//
// Description: Port of:
//  - vpx_dsp/sad.c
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
 *  Copyright (c) 2015 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vpx_sad
{
    // ---- sad.c ----

    /* Sum the difference between every corresponding element of the buffers. */
    private static uint sad(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, int width, int height)
    {
  int y; int x;
  uint sad = 0;

  for (y = 0; y < height; y++) {
    for (x = 0; x < width; x++) sad += unchecked((uint)(abs(src_ptr[x] - ref_ptr[x])));

    src_ptr += src_stride;
    ref_ptr += ref_stride;
  }
  return sad;
}

    // Compare |src_ptr| to 4 distinct references in |ref_array[4]|

    /* clang-format off */
    // 64x64
    internal static uint vpx_sad64x64_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 64,  64);               
  }
    internal static uint vpx_sad64x64_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[64*64];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 64,  64, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 64, 64,  64);                      
  }
    internal static uint vpx_sad_skip_64x64_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (64),     
                   ( 64 / 2));                                                  
  }
    internal static void vpx_sad64x64x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad64x64_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_64x64x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (64), ( 64 / 2));                    
    }                                                                          
  }

    // 64x32
    internal static uint vpx_sad64x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 64,  32);               
  }
    internal static uint vpx_sad64x32_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[64*32];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 64,  32, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 64, 64,  32);                      
  }
    internal static uint vpx_sad_skip_64x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (64),     
                   ( 32 / 2));                                                  
  }
    internal static void vpx_sad64x32x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad64x32_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_64x32x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (64), ( 32 / 2));                    
    }                                                                          
  }

    // 32x64
    internal static uint vpx_sad32x64_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 32,  64);               
  }
    internal static uint vpx_sad32x64_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[32*64];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 32,  64, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 32, 32,  64);                      
  }
    internal static uint vpx_sad_skip_32x64_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (32),     
                   ( 64 / 2));                                                  
  }
    internal static void vpx_sad32x64x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad32x64_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_32x64x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (32), ( 64 / 2));                    
    }                                                                          
  }

    // 32x32
    internal static uint vpx_sad32x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 32,  32);               
  }
    internal static uint vpx_sad32x32_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[32*32];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 32,  32, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 32, 32,  32);                      
  }
    internal static uint vpx_sad_skip_32x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (32),     
                   ( 32 / 2));                                                  
  }
    internal static void vpx_sad32x32x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad32x32_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_32x32x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (32), ( 32 / 2));                    
    }                                                                          
  }

    // 32x16
    internal static uint vpx_sad32x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 32,  16);               
  }
    internal static uint vpx_sad32x16_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[32*16];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 32,  16, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 32, 32,  16);                      
  }
    internal static uint vpx_sad_skip_32x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (32),     
                   ( 16 / 2));                                                  
  }
    internal static void vpx_sad32x16x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad32x16_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_32x16x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (32), ( 16 / 2));                    
    }                                                                          
  }

    // 16x32
    internal static uint vpx_sad16x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 16,  32);               
  }
    internal static uint vpx_sad16x32_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[16*32];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 16,  32, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 16, 16,  32);                      
  }
    internal static uint vpx_sad_skip_16x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (16),     
                   ( 32 / 2));                                                  
  }
    internal static void vpx_sad16x32x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad16x32_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_16x32x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (16), ( 32 / 2));                    
    }                                                                          
  }

    // 16x16
    internal static uint vpx_sad16x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 16,  16);               
  }
    internal static uint vpx_sad16x16_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[16*16];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 16,  16, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 16, 16,  16);                      
  }
    internal static uint vpx_sad_skip_16x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (16),     
                   ( 16 / 2));                                                  
  }
    internal static void vpx_sad16x16x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad16x16_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_16x16x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (16), ( 16 / 2));                    
    }                                                                          
  }

    // 16x8
    internal static uint vpx_sad16x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 16,  8);               
  }
    internal static uint vpx_sad16x8_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[16*8];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 16,  8, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 16, 16,  8);                      
  }
    internal static uint vpx_sad_skip_16x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (16),     
                   ( 8 / 2));                                                  
  }
    internal static void vpx_sad16x8x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad16x8_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_16x8x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (16), ( 8 / 2));                    
    }                                                                          
  }

    // 8x16
    internal static uint vpx_sad8x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 8,  16);               
  }
    internal static uint vpx_sad8x16_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[8*16];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 8,  16, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 8, 8,  16);                      
  }
    internal static uint vpx_sad_skip_8x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (8),     
                   ( 16 / 2));                                                  
  }
    internal static void vpx_sad8x16x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad8x16_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_8x16x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (8), ( 16 / 2));                    
    }                                                                          
  }

    // 8x8
    internal static uint vpx_sad8x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 8,  8);               
  }
    internal static uint vpx_sad8x8_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[8*8];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 8,  8, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 8, 8,  8);                      
  }
    internal static uint vpx_sad_skip_8x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (8),     
                   ( 8 / 2));                                                  
  }
    internal static void vpx_sad8x8x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad8x8_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_8x8x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (8), ( 8 / 2));                    
    }                                                                          
  }

    // 8x4
    internal static uint vpx_sad8x4_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 8,  4);               
  }
    internal static uint vpx_sad8x4_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[8*4];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 8,  4, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 8, 8,  4);                      
  }
    internal static uint vpx_sad_skip_8x4_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (8),     
                   ( 4 / 2));                                                  
  }
    internal static void vpx_sad8x4x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad8x4_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_8x4x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (8), ( 4 / 2));                    
    }                                                                          
  }

    // 4x8
    internal static uint vpx_sad4x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 4,  8);               
  }
    internal static uint vpx_sad4x8_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[4*8];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 4,  8, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 4, 4,  8);                      
  }
    internal static uint vpx_sad_skip_4x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (4),     
                   ( 8 / 2));                                                  
  }
    internal static void vpx_sad4x8x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad4x8_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_4x8x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (4), ( 8 / 2));                    
    }                                                                          
  }

    // 4x4
    internal static uint vpx_sad4x4_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    { 
    return sad(src_ptr, src_stride, ref_ptr, ref_stride, 4,  4);               
  }
    internal static uint vpx_sad4x4_avg_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred)
    {                           
    uint8_t* comp_pred = stackalloc uint8_t[4*4];                           
    vpx_comp_avg_pred_c(comp_pred, second_pred, 4,  4, ref_ptr, ref_stride);   
    return sad(src_ptr, src_stride, comp_pred, 4, 4,  4);                      
  }
    internal static uint vpx_sad_skip_4x4_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {                                                       
    return 2 * sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, (4),     
                   ( 4 / 2));                                                  
  }
    internal static void vpx_sad4x4x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {        
    int i;                                                                     
    for (i = 0; i < 4; ++i)                                                    
      sad_array[i] =                                                           
          vpx_sad4x4_c(src_ptr, src_stride, ref_array[i], ref_stride); 
  }
    internal static void vpx_sad_skip_4x4x4d_c(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {  
    int i;                                                                     
    for (i = 0; i < 4; ++i) {                                                  
      sad_array[i] = 2 * sad(src_ptr, 2 * src_stride, ref_array[i],            
                             2 * ref_stride, (4), ( 4 / 2));                    
    }                                                                          
  }
    /* clang-format on */

}
