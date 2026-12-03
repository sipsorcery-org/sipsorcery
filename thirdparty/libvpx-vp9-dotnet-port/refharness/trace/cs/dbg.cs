// DEBUG-TRACE: the C# side of refharness/src/vp9trace.c. regen.py --trace copies this into
// src/Codecs/SIPSorcery.VP9/vpx_ports and adds the hooks (patches.dbg_hooks); never committed there.
namespace SIPSorcery.VP9;

internal static class dbg
{
    private static System.IO.StreamWriter s_w;

    public static bool on;

    public static void open(string path)
    {
        s_w = new System.IO.StreamWriter(path, false, new System.Text.UTF8Encoding(false), 1 << 20) { NewLine = "\n" };
        on = true;
        s_n = 0;
    }

    public static void close()
    {
        on = false;
        s_w?.Dispose();
        s_w = null;
    }

    /// <summary>"fc tag h..": refharness trace/vp9_decodeframe.c vp9_trace_fc.</summary>
    public static unsafe void fc(string tag, FRAME_CONTEXT* fc)
    {
        if (!on)
        {
            return;
        }
        byte* b = (byte*)fc;
        long[] off =
        {
            (byte*)&fc->y_mode_prob - b, (byte*)&fc->uv_mode_prob - b, (byte*)&fc->partition_prob - b,
            (byte*)&fc->coef_probs - b, (byte*)&fc->switchable_interp_prob - b, (byte*)&fc->inter_mode_probs - b,
            (byte*)fc->intra_inter_prob - b, (byte*)fc->comp_inter_prob - b, (byte*)&fc->single_ref_prob - b,
            (byte*)fc->comp_ref_prob - b, (byte*)&fc->tx_probs - b, (byte*)fc->skip_probs - b,
            (byte*)&fc->nmvc - b, (byte*)&fc->initialized - b,
        };
        var sb = new System.Text.StringBuilder("fc " + tag);
        for (int k = 0; k + 1 < off.Length; k++)
        {
            uint h = 0;
            for (long i = off[k]; i < off[k + 1]; i++)
            {
                h = unchecked(h * 31u + b[i]);
            }
            sb.Append(' ').Append(h);
        }
        trace(sb.ToString());
    }

    private static long s_n;
    private static readonly long s_stackAt = long.TryParse(Environment.GetEnvironmentVariable("VP9_TRACE_STACK_AT"), out long v) ? v : -1;

    public static void trace(string s)
    {
        if (on)
        {
            s_w.WriteLine(s);
            if (++s_n >= s_stackAt - 2 && s_n <= s_stackAt && s_stackAt > 0)
            {
                s_w.WriteLine("STACK " + s_n + " " + Environment.StackTrace.Replace(Environment.NewLine, " | "));
            }
        }
    }
}
