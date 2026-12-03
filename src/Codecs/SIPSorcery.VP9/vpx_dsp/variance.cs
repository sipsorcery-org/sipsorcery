//-----------------------------------------------------------------------------
// Filename: variance.cs
//
// Description: Port of:
//  - vpx_dsp/variance.h
//  - vpx_dsp/variance.c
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

internal static unsafe partial class vpx_variance
{
    // ---- variance.h ----

    // FILTER_BITS 7 comes from vpx_filter.h (variance.h repeats the same #define).
    internal const int FILTER_WEIGHT = 128;


    // ---- variance.c ----

    private static readonly A2<uint8_t>* bilinear_filters = Tab.Make<A2<uint8_t>, byte>(
        128, 0, 112, 16, 96, 32, 80, 48, 64, 64, 48, 80, 32, 96, 16, 112);

    internal static uint32_t vpx_get4x4sse_cs_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {
  int distortion = 0;
  int r; int c;

  for (r = 0; r < 4; ++r) {
    for (c = 0; c < 4; ++c) {
      int diff = src_ptr[c] - ref_ptr[c];
      distortion += diff * diff;
    }

    src_ptr += src_stride;
    ref_ptr += ref_stride;
  }

  return (uint)distortion;
}

    internal static uint32_t vpx_get_mb_ss_c(int16_t* src_ptr)
    {
  uint i; uint sum = 0;

  for (i = 0; i < 256; ++i) {
    sum += unchecked((uint)(src_ptr[i] * src_ptr[i]));
  }

  return sum;
}

    private static void variance(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, int w, int h, uint32_t* sse, int* sum)
    {
  int i; int j;

  *sum = 0;
  *sse = 0;

  for (i = 0; i < h; ++i) {
    for (j = 0; j < w; ++j) {
      int diff = src_ptr[j] - ref_ptr[j];
      *sum += diff;
      *sse += unchecked((uint)(diff * diff));
    }

    src_ptr += src_stride;
    ref_ptr += ref_stride;
  }
}

    // Applies a 1-D 2-tap bilinear filter to the source block in either horizontal
    // or vertical direction to produce the filtered output block. Used to implement
    // the first-pass of 2-D separable filter.
    //
    // Produces int16_t output to retain precision for the next pass. Two filter
    // taps should sum to FILTER_WEIGHT. pixel_step defines whether the filter is
    // applied horizontally (pixel_step = 1) or vertically (pixel_step = stride).
    // It defines the offset required to move from one input to the next.
    private static void var_filter_block2d_bil_first_pass(uint8_t* src_ptr, uint16_t* ref_ptr, uint src_pixels_per_line, int pixel_step, uint output_height, uint output_width, uint8_t* filter)
    {
  uint i; uint j;

  for (i = 0; i < output_height; ++i) {
    for (j = 0; j < output_width; ++j) {
      ref_ptr[j] = (ushort)(ROUND_POWER_OF_TWO(
          (int)src_ptr[0] * filter[0] + (int)src_ptr[pixel_step] * filter[1],
          FILTER_BITS));

      ++src_ptr;
    }

    src_ptr += src_pixels_per_line - output_width;
    ref_ptr += output_width;
  }
}

    // Applies a 1-D 2-tap bilinear filter to the source block in either horizontal
    // or vertical direction to produce the filtered output block. Used to implement
    // the second-pass of 2-D separable filter.
    //
    // Requires 16-bit input as produced by filter_block2d_bil_first_pass. Two
    // filter taps should sum to FILTER_WEIGHT. pixel_step defines whether the
    // filter is applied horizontally (pixel_step = 1) or vertically
    // (pixel_step = stride). It defines the offset required to move from one input
    // to the next. Output is 8-bit.
    private static void var_filter_block2d_bil_second_pass(uint16_t* src_ptr, uint8_t* ref_ptr, uint src_pixels_per_line, uint pixel_step, uint output_height, uint output_width, uint8_t* filter)
    {
  uint i; uint j;

  for (i = 0; i < output_height; ++i) {
    for (j = 0; j < output_width; ++j) {
      ref_ptr[j] = (byte)(ROUND_POWER_OF_TWO(
          (int)src_ptr[0] * filter[0] + (int)src_ptr[pixel_step] * filter[1],
          FILTER_BITS));
      ++src_ptr;
    }

    src_ptr += src_pixels_per_line - output_width;
    ref_ptr += output_width;
  }
}

    /* Identical to the variance call except it takes an additional parameter, sum,
     * and returns that value using pass-by-reference instead of returning
     * sse - sum^2 / w*h
     */

    /* Identical to the variance call except it does not calculate the
     * sse - sum^2 / w*h and returns sse in addition to modifying the passed in
     * variable.
     */

    /* All three forms of the variance are available in the same sizes. */

    internal static uint32_t vpx_variance64x64_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 64,   64, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (64 *   64));                
  }
    internal static uint32_t vpx_sub_pixel_variance64x64_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(64+1)*64];                                            
    uint8_t* temp2 = stackalloc uint8_t[64*64];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   64 + 1, 
                                      64, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 64, 64,   64, 64,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance64x64_c(temp2, 64, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance64x64_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(64+1)*64];                                            
    uint8_t* temp2 = stackalloc uint8_t[64*64];                                                    
    uint8_t* temp3 = stackalloc uint8_t[64*64];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   64 + 1, 
                                      64, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 64, 64,   64, 64,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 64,   64, temp2, 64);                 
                                                                             
    return vpx_variance64x64_c(temp3, 64, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance64x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 64,   32, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (64 *   32));                
  }
    internal static uint32_t vpx_sub_pixel_variance64x32_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(32+1)*64];                                            
    uint8_t* temp2 = stackalloc uint8_t[32*64];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   32 + 1, 
                                      64, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 64, 64,   32, 64,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance64x32_c(temp2, 64, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance64x32_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(32+1)*64];                                            
    uint8_t* temp2 = stackalloc uint8_t[32*64];                                                    
    uint8_t* temp3 = stackalloc uint8_t[32*64];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   32 + 1, 
                                      64, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 64, 64,   32, 64,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 64,   32, temp2, 64);                 
                                                                             
    return vpx_variance64x32_c(temp3, 64, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance32x64_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 32,   64, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (32 *   64));                
  }
    internal static uint32_t vpx_sub_pixel_variance32x64_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(64+1)*32];                                            
    uint8_t* temp2 = stackalloc uint8_t[64*32];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   64 + 1, 
                                      32, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 32, 32,   64, 32,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance32x64_c(temp2, 32, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance32x64_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(64+1)*32];                                            
    uint8_t* temp2 = stackalloc uint8_t[64*32];                                                    
    uint8_t* temp3 = stackalloc uint8_t[64*32];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   64 + 1, 
                                      32, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 32, 32,   64, 32,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 32,   64, temp2, 32);                 
                                                                             
    return vpx_variance32x64_c(temp3, 32, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance32x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 32,   32, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (32 *   32));                
  }
    internal static uint32_t vpx_sub_pixel_variance32x32_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(32+1)*32];                                            
    uint8_t* temp2 = stackalloc uint8_t[32*32];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   32 + 1, 
                                      32, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 32, 32,   32, 32,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance32x32_c(temp2, 32, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance32x32_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(32+1)*32];                                            
    uint8_t* temp2 = stackalloc uint8_t[32*32];                                                    
    uint8_t* temp3 = stackalloc uint8_t[32*32];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   32 + 1, 
                                      32, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 32, 32,   32, 32,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 32,   32, temp2, 32);                 
                                                                             
    return vpx_variance32x32_c(temp3, 32, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance32x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 32,   16, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (32 *   16));                
  }
    internal static uint32_t vpx_sub_pixel_variance32x16_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(16+1)*32];                                            
    uint8_t* temp2 = stackalloc uint8_t[16*32];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   16 + 1, 
                                      32, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 32, 32,   16, 32,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance32x16_c(temp2, 32, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance32x16_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(16+1)*32];                                            
    uint8_t* temp2 = stackalloc uint8_t[16*32];                                                    
    uint8_t* temp3 = stackalloc uint8_t[16*32];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   16 + 1, 
                                      32, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 32, 32,   16, 32,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 32,   16, temp2, 32);                 
                                                                             
    return vpx_variance32x16_c(temp3, 32, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance16x32_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 16,   32, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (16 *   32));                
  }
    internal static uint32_t vpx_sub_pixel_variance16x32_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(32+1)*16];                                            
    uint8_t* temp2 = stackalloc uint8_t[32*16];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   32 + 1, 
                                      16, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 16, 16,   32, 16,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance16x32_c(temp2, 16, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance16x32_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(32+1)*16];                                            
    uint8_t* temp2 = stackalloc uint8_t[32*16];                                                    
    uint8_t* temp3 = stackalloc uint8_t[32*16];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   32 + 1, 
                                      16, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 16, 16,   32, 16,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 16,   32, temp2, 16);                 
                                                                             
    return vpx_variance16x32_c(temp3, 16, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance16x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 16,   16, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (16 *   16));                
  }
    internal static uint32_t vpx_sub_pixel_variance16x16_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(16+1)*16];                                            
    uint8_t* temp2 = stackalloc uint8_t[16*16];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   16 + 1, 
                                      16, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 16, 16,   16, 16,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance16x16_c(temp2, 16, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance16x16_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(16+1)*16];                                            
    uint8_t* temp2 = stackalloc uint8_t[16*16];                                                    
    uint8_t* temp3 = stackalloc uint8_t[16*16];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   16 + 1, 
                                      16, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 16, 16,   16, 16,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 16,   16, temp2, 16);                 
                                                                             
    return vpx_variance16x16_c(temp3, 16, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance16x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 16,   8, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (16 *   8));                
  }
    internal static uint32_t vpx_sub_pixel_variance16x8_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(8+1)*16];                                            
    uint8_t* temp2 = stackalloc uint8_t[8*16];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   8 + 1, 
                                      16, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 16, 16,   8, 16,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance16x8_c(temp2, 16, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance16x8_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(8+1)*16];                                            
    uint8_t* temp2 = stackalloc uint8_t[8*16];                                                    
    uint8_t* temp3 = stackalloc uint8_t[8*16];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   8 + 1, 
                                      16, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 16, 16,   8, 16,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 16,   8, temp2, 16);                 
                                                                             
    return vpx_variance16x8_c(temp3, 16, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance8x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 8,   16, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (8 *   16));                
  }
    internal static uint32_t vpx_sub_pixel_variance8x16_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(16+1)*8];                                            
    uint8_t* temp2 = stackalloc uint8_t[16*8];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   16 + 1, 
                                      8, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 8, 8,   16, 8,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance8x16_c(temp2, 8, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance8x16_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(16+1)*8];                                            
    uint8_t* temp2 = stackalloc uint8_t[16*8];                                                    
    uint8_t* temp3 = stackalloc uint8_t[16*8];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   16 + 1, 
                                      8, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 8, 8,   16, 8,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 8,   16, temp2, 8);                 
                                                                             
    return vpx_variance8x16_c(temp3, 8, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance8x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 8,   8, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (8 *   8));                
  }
    internal static uint32_t vpx_sub_pixel_variance8x8_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(8+1)*8];                                            
    uint8_t* temp2 = stackalloc uint8_t[8*8];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   8 + 1, 
                                      8, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 8, 8,   8, 8,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance8x8_c(temp2, 8, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance8x8_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(8+1)*8];                                            
    uint8_t* temp2 = stackalloc uint8_t[8*8];                                                    
    uint8_t* temp3 = stackalloc uint8_t[8*8];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   8 + 1, 
                                      8, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 8, 8,   8, 8,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 8,   8, temp2, 8);                 
                                                                             
    return vpx_variance8x8_c(temp3, 8, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance8x4_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 8,   4, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (8 *   4));                
  }
    internal static uint32_t vpx_sub_pixel_variance8x4_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(4+1)*8];                                            
    uint8_t* temp2 = stackalloc uint8_t[4*8];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   4 + 1, 
                                      8, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 8, 8,   4, 8,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance8x4_c(temp2, 8, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance8x4_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(4+1)*8];                                            
    uint8_t* temp2 = stackalloc uint8_t[4*8];                                                    
    uint8_t* temp3 = stackalloc uint8_t[4*8];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   4 + 1, 
                                      8, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 8, 8,   4, 8,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 8,   4, temp2, 8);                 
                                                                             
    return vpx_variance8x4_c(temp3, 8, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance4x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 4,   8, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (4 *   8));                
  }
    internal static uint32_t vpx_sub_pixel_variance4x8_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(8+1)*4];                                            
    uint8_t* temp2 = stackalloc uint8_t[8*4];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   8 + 1, 
                                      4, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 4, 4,   8, 4,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance4x8_c(temp2, 4, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance4x8_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(8+1)*4];                                            
    uint8_t* temp2 = stackalloc uint8_t[8*4];                                                    
    uint8_t* temp3 = stackalloc uint8_t[8*4];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   8 + 1, 
                                      4, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 4, 4,   8, 4,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 4,   8, temp2, 4);                 
                                                                             
    return vpx_variance4x8_c(temp3, 4, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_variance4x4_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                        
    int sum;                                                                 
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 4,   4, sse, &sum);     
    return *sse - (uint32_t)(((int64_t)sum * sum) / (4 *   4));                
  }
    internal static uint32_t vpx_sub_pixel_variance4x4_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {               
    uint16_t* fdata3 = stackalloc uint16_t[(4+1)*4];                                            
    uint8_t* temp2 = stackalloc uint8_t[4*4];                                                    
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   4 + 1, 
                                      4, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 4, 4,   4, 4,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    return vpx_variance4x4_c(temp2, 4, ref_ptr, ref_stride, sse);    
  }
    internal static uint32_t vpx_sub_pixel_avg_variance4x4_c(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred)
    {                                          
    uint16_t* fdata3 = stackalloc uint16_t[(4+1)*4];                                            
    uint8_t* temp2 = stackalloc uint8_t[4*4];                                                    
    uint8_t* temp3 = stackalloc uint8_t[4*4];                              
                                                                             
    var_filter_block2d_bil_first_pass(src_ptr, fdata3, (uint)src_stride, 1,   4 + 1, 
                                      4, (byte*)&bilinear_filters[x_offset]);        
    var_filter_block2d_bil_second_pass(fdata3, temp2, 4, 4,   4, 4,            
                                       (byte*)&bilinear_filters[y_offset]);          
                                                                             
    vpx_comp_avg_pred_c(temp3, second_pred, 4,   4, temp2, 4);                 
                                                                             
    return vpx_variance4x4_c(temp3, 4, ref_ptr, ref_stride, sse);    
  }

    internal static void vpx_get16x16var_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, int* sum)
    {               
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 16,  16, sse, sum); 
  }
    internal static void vpx_get8x8var_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, int* sum)
    {               
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 8,  8, sse, sum); 
  }

    internal static uint32_t vpx_mse16x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                         
    int sum;                                                             
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 16,  16, sse, &sum); 
    return *sse;                                                         
  }
    internal static uint32_t vpx_mse16x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                         
    int sum;                                                             
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 16,  8, sse, &sum); 
    return *sse;                                                         
  }
    internal static uint32_t vpx_mse8x16_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                         
    int sum;                                                             
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 8,  16, sse, &sum); 
    return *sse;                                                         
  }
    internal static uint32_t vpx_mse8x8_c(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {                         
    int sum;                                                             
    variance(src_ptr, src_stride, ref_ptr, ref_stride, 8,  8, sse, &sum); 
    return *sse;                                                         
  }

    internal static void vpx_comp_avg_pred_c(uint8_t* comp_pred, uint8_t* pred, int width, int height, uint8_t* @ref, int ref_stride)
    {
  int i; int j;

  for (i = 0; i < height; ++i) {
    for (j = 0; j < width; ++j) {
      int tmp = pred[j] + @ref[j];
      comp_pred[j] = (byte)(ROUND_POWER_OF_TWO(tmp, 1));
    }
    comp_pred += width;
    pred += width;
    @ref += ref_stride;
  }
}

}

internal unsafe struct vp9_variance_fn_ptr_t
{
    public vpx_sad_fn_t sdf;
    public vpx_sad_fn_t sdsf;
    public vpx_sad_avg_fn_t sdaf;
    public vpx_variance_fn_t vf;
    public vpx_subpixvariance_fn_t svf;
    public vpx_subp_avg_variance_fn_t svaf;
    public vpx_sad_multi_d_fn_t sdx4df;
    public vpx_sad_multi_d_fn_t sdsx4df;
}
