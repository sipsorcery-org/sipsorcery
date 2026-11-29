// DEBUG-TRACE: writes the decoder trace of VP9_TRACE_STREAM to VP9_TRACE_OUT, in the
// format of refharness/src/vp9trace.c, for diffing while bringing the port up.
using System;
using System.IO;
using Xunit;

namespace SIPSorcery.VP9.TestVectors;

public unsafe class TraceTests
{
    [Fact]
    public void WriteTrace()
    {
        string name = Environment.GetEnvironmentVariable("VP9_TRACE_STREAM");
        string outPath = Environment.GetEnvironmentVariable("VP9_TRACE_OUT");
        if (name == null || outPath == null)
        {
            return;
        }
        int max = int.TryParse(Environment.GetEnvironmentVariable("VP9_TRACE_PACKETS"), out int m) ? m : int.MaxValue;
        var (_, _, frames) = Ivf.Read(Path.Combine(AppContext.BaseDirectory, "TestVectors", name));
        vpx_codec_ctx_t codec = default;
        vpx_codec_dec_cfg_t cfg = new vpx_codec_dec_cfg_t { threads = 1 };
        Assert.Equal(0, (int)vpx_decoder.vpx_codec_dec_init_ver(&codec, vp9_dx_iface.vpx_codec_vp9_dx(), &cfg, 0, vpx_decoder.VPX_DECODER_ABI_VERSION));
        dbg.open(outPath);
        try
        {
            for (int packet = 0; packet < frames.Count && packet < max; packet++)
            {
                dbg.trace("f " + packet);
                fixed (byte* p = frames[packet])
                {
                    if (vpx_decoder.vpx_codec_decode(&codec, p, (uint)frames[packet].Length, null, 0) != 0)
                    {
                        dbg.trace("err " + (int)codec.err);
                    }
                }
                void* iter = null;
                while (vpx_decoder.vpx_codec_get_frame(&codec, &iter) != null)
                {
                }
            }
        }
        finally
        {
            dbg.close();
            vpx_codec.vpx_codec_destroy(&codec);
        }
    }
}
