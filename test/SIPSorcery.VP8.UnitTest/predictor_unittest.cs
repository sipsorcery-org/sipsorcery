//-----------------------------------------------------------------------------
// Filename: predictor_unittest.cs
//
// Description: Unit tests for predictor functions in reconintra.cs and 
// reconintra4x4.cs.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 13 Nov 2020	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using Xunit;

namespace Vpx.Net.UnitTest
{
    public unsafe class predictor_unittest
    {
        /// <summary>
        /// Tests that the vertical 16x16 predictor copies the row above to each of the block's rows.
        /// </summary>
        [Fact]
        public unsafe void Predictor16x16Test()
        {
            reconintra.vp8_init_intra_predictors();

            const int stride = 640;
            byte[] dst = new byte[stride * 16];
            byte[] above = new byte[16];
            new Random(1).NextBytes(above);

            fixed (byte* pDst = dst, pAbove = above)
            {
                reconintra.pred[(int)MB_PREDICTION_MODE.V_PRED, (int)reconintra.PredictionSizes.SIZE_16](pDst, stride, pAbove, null);
            }

            for (int row = 0; row < 16; row++)
            {
                Assert.Equal(above, dst.AsSpan(row * stride, 16).ToArray());
            }
        }
    }
}
