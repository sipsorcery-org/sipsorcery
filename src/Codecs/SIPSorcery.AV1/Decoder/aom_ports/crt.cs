//-----------------------------------------------------------------------------
// Filename: crt.cs
//
// Description: The C runtime functions the ported libaom code calls (memcpy,
// memset, memmove, memcmp, abs, the <math.h> functions), with the C names so
// call sites stay as in C. Overloads take the int / unsigned / size_t length
// arguments C passes without casts at every call site.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable disable

namespace SIPSorcery.AV1;

internal static unsafe class crt
{
    /// <summary>sizeof(*p), where p is more than a name (C# has sizeof(type) only).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int SIZEOF<T>(T* p) where T : unmanaged => sizeof(T);
    public static int SIZEOF<T>(T** p) where T : unmanaged => sizeof(T*);

    public const int INT_MAX = int.MaxValue;
    public const int SHRT_MIN = short.MinValue;
    public const int SHRT_MAX = short.MaxValue;
    public const int INT_MIN = int.MinValue;
    public const int INT32_MAX = int.MaxValue;
    public const int INT32_MIN = int.MinValue;
    public const uint UINT32_MAX = uint.MaxValue;
    public const uint UINT_MAX = uint.MaxValue;
    public const long INT64_MAX = long.MaxValue;
    public const long INT64_MIN = long.MinValue;
    public const ulong UINT64_MAX = ulong.MaxValue;
    public const int INT16_MAX = short.MaxValue;
    public const int INT16_MIN = short.MinValue;
    public const int UINT16_MAX = ushort.MaxValue;
    public const int INT8_MAX = sbyte.MaxValue;
    public const int INT8_MIN = sbyte.MinValue;
    public const int UINT8_MAX = byte.MaxValue;
    public const int CHAR_BIT = 8;
    public const double DBL_MAX = double.MaxValue;
    public const double DBL_EPSILON = 2.2204460492503131e-016;
    public const float FLT_MAX = float.MaxValue;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memcpy(void* dst, void* src, nuint n) { Buffer.MemoryCopy(src, dst, n, n); return dst; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memcpy(void* dst, void* src, int n) { Buffer.MemoryCopy(src, dst, n, n); return dst; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memcpy(void* dst, void* src, uint n) { Buffer.MemoryCopy(src, dst, n, n); return dst; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memcpy(void* dst, void* src, long n) { Buffer.MemoryCopy(src, dst, n, n); return dst; }

    // Buffer.MemoryCopy handles overlap correctly, so memmove is the same call.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memmove(void* dst, void* src, nuint n) { Buffer.MemoryCopy(src, dst, n, n); return dst; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memmove(void* dst, void* src, int n) { Buffer.MemoryCopy(src, dst, n, n); return dst; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memmove(void* dst, void* src, long n) { Buffer.MemoryCopy(src, dst, n, n); return dst; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memset(void* dst, int c, nuint n) { Unsafe.InitBlockUnaligned(dst, (byte)c, (uint)n); return dst; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memset(void* dst, int c, int n) { Unsafe.InitBlockUnaligned(dst, (byte)c, (uint)n); return dst; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memset(void* dst, int c, uint n) { Unsafe.InitBlockUnaligned(dst, (byte)c, n); return dst; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void* memset(void* dst, int c, long n) { Unsafe.InitBlockUnaligned(dst, (byte)c, (uint)n); return dst; }

    public static int memcmp(void* a, void* b, nuint n)
    {
        byte* pa = (byte*)a, pb = (byte*)b;
        for (nuint i = 0; i < n; i++)
        {
            if (pa[i] != pb[i]) return pa[i] < pb[i] ? -1 : 1;
        }
        return 0;
    }
    public static int memcmp(void* a, void* b, int n) => memcmp(a, b, (nuint)n);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int abs(int x) => x < 0 ? -x : x;   // INT_MIN wraps, as C's abs on two's complement
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long llabs(long x) => x < 0 ? -x : x;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long labs(long x) => x < 0 ? -x : x;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double fabs(double x) => Math.Abs(x);

    // <math.h>. .NET on Windows uses the same CRT implementations as MSVC.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double pow(double x, double y) => Math.Pow(x, y);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double exp(double x) => Math.Exp(x);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double log(double x) => Math.Log(x);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double log2(double x) => Math.Log2(x);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double log10(double x) => Math.Log10(x);
    /// <summary>MathF calls the CRT's float logf, as the C build does.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float logf(float x) => MathF.Log(x);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double sqrt(double x) => Math.Sqrt(x);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double floor(double x) => Math.Floor(x);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ceil(double x) => Math.Ceiling(x);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double fmin(double x, double y) => Math.Min(x, y);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double fmax(double x, double y) => Math.Max(x, y);
    /// <summary>C's lrint/rint use the current rounding mode, round half to even by default.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double rint(double x) => Math.Round(x, MidpointRounding.ToEven);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double round(double x) => Math.Round(x, MidpointRounding.AwayFromZero);

    // <stdlib.h> allocation, for the few places libaom uses it directly rather
    // than aom_mem (aom_image.c).
    public static void* calloc(nuint num, nuint size) => NativeMemory.AllocZeroed(num * size);

    public static void* calloc(int num, nuint size) => NativeMemory.AllocZeroed((nuint)num * size);

    public static void* calloc(int num, int size) => NativeMemory.AllocZeroed((nuint)num * (nuint)size);

    /// <summary>vpx_config.h: the port's build has no internal stats (PSNR/SSIM accounting).</summary>
    public const int CONFIG_INTERNAL_STATS = 0;

    public static void* malloc(nuint size) => NativeMemory.Alloc(size);

    /// <summary>
    /// C's &amp;x where x is an element of an inline array (or a member of one), as fixerr.py
    /// writes it. On .NET 8 and later &amp;s->a[i] is allowed as it is, but the netstandard2.1
    /// build's arrays (netstandard/inline_arrays.cs) are structs with an indexer, whose
    /// result C# won't take the address of. The port's structs live in unmanaged memory or
    /// on the stack, so the address is as stable as C's.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T* addr<T>(ref T x) where T : unmanaged => (T*)Unsafe.AsPointer(ref x);

    public static void* realloc(void* p, nuint size) => NativeMemory.Realloc(p, size);

    public static void free(void* p) => NativeMemory.Free(p);

    // <stdio.h>: only the external rate control's optional log file uses a FILE*,
    // and the port has no external rate control, so a log never opens.
    public static void* fopen(byte* path, string mode) => null;

    public static int fclose(void* f) => 0;

    /// <summary>qsort. Not stable, like most C library qsorts; libaom only
    /// sorts where equal elements are interchangeable.</summary>
    public static void qsort(void* @base, nuint num, nuint size, delegate*<void*, void*, int> compar)
    {
        // Insertion sort: the arrays libaom sorts are a few dozen elements at most.
        byte* b = (byte*)@base;
        byte* tmp = stackalloc byte[(int)size];
        for (nuint i = 1; i < num; i++)
        {
            nuint j = i;
            while (j > 0 && compar(b + (j - 1) * size, b + i * size) > 0)
            {
                j--;
            }
            if (j != i)
            {
                Buffer.MemoryCopy(b + i * size, tmp, size, size);
                Buffer.MemoryCopy(b + j * size, b + (j + 1) * size, (i - j) * size, (i - j) * size);
                Buffer.MemoryCopy(tmp, b + j * size, size, size);
            }
        }
    }

    public static void qsort(void* @base, int num, nuint size, delegate*<void*, void*, int> compar) => qsort(@base, (nuint)num, size, compar);

    public static void qsort(void* @base, int num, int size, delegate*<void*, void*, int> compar) => qsort(@base, (nuint)num, (nuint)size, compar);

    /// <summary>A C string literal: a NUL-terminated copy in native memory, one per
    /// distinct string, kept for the life of the process (C's string literals
    /// are static storage). Used where the C code stores or returns a literal
    /// through a const char*.</summary>
    public static byte* cstr(string s)
    {
        lock (s_cstrs)
        {
            if (!s_cstrs.TryGetValue(s, out nint p))
            {
                p = (nint)Tab.Str(s);
                s_cstrs.Add(s, p);
            }
            return (byte*)p;
        }
    }

    private static readonly System.Collections.Generic.Dictionary<string, nint> s_cstrs = new System.Collections.Generic.Dictionary<string, nint>();

    /// <summary>vsnprintf into a byte buffer: writes at most n - 1 characters and
    /// a NUL. The format is C printf's; only error details use it.</summary>
    public static int vsnprintf(byte* buf, int n, string fmt, object[] args)
    {
        string s = c_format(fmt, args);
        if (n > 0)
        {
            int len = Math.Min(s.Length, n - 1);
            for (int i = 0; i < len; i++)
            {
                buf[i] = (byte)s[i];
            }
            buf[len] = 0;
        }
        return s.Length;
    }

    public static int snprintf(byte* buf, int n, string fmt, params object[] args) => vsnprintf(buf, n, fmt, args);

    /// <summary>Formats a C printf format string: %[flags][width][.precision][length]
    /// conversion, for the d i u x X c s p f g e % conversions. A %s argument may
    /// be a string or a byte* passed as nint.</summary>
    public static string c_format(string fmt, object[] args)
    {
        var sb = new System.Text.StringBuilder();
        int ai = 0;
        for (int i = 0; i < fmt.Length; i++)
        {
            char c = fmt[i];
            if (c != '%')
            {
                sb.Append(c);
                continue;
            }
            int start = i++;
            if (i < fmt.Length && fmt[i] == '%')
            {
                sb.Append('%');
                continue;
            }
            bool left = false, zero = false, plus = false, space = false;
            for (; i < fmt.Length && "-0+ #".IndexOf(fmt[i]) >= 0; i++)
            {
                left |= fmt[i] == '-';
                zero |= fmt[i] == '0';
                plus |= fmt[i] == '+';
                space |= fmt[i] == ' ';
            }
            int width = 0;
            for (; i < fmt.Length && char.IsDigit(fmt[i]); i++)
            {
                width = width * 10 + (fmt[i] - '0');
            }
            int prec = -1;
            if (i < fmt.Length && fmt[i] == '.')
            {
                prec = 0;
                for (i++; i < fmt.Length && char.IsDigit(fmt[i]); i++)
                {
                    prec = prec * 10 + (fmt[i] - '0');
                }
            }
            while (i < fmt.Length && "hlLzjt".IndexOf(fmt[i]) >= 0)
            {
                i++;
            }
            if (i >= fmt.Length)
            {
                sb.Append(fmt, start, fmt.Length - start);
                break;
            }
            char conv = fmt[i];
            object a = ai < args.Length ? args[ai++] : null;
            string body;
            switch (conv)
            {
                case 'd':
                case 'i':
                    long v = Convert.ToInt64(a);
                    body = (v < 0 ? "-" : plus ? "+" : space ? " " : "") + Math.Abs((decimal)v).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case 'u':
                    body = (a is long l && l < 0 ? unchecked((ulong)l) : Convert.ToUInt64(a is int ii ? unchecked((uint)ii) : a)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case 'x':
                case 'X':
                case 'p':
                    ulong u = a is int xi ? unchecked((uint)xi) : a is long xl ? unchecked((ulong)xl) : a is nint xn ? unchecked((ulong)xn) : Convert.ToUInt64(a);
                    body = (conv == 'p' ? "0x" : "") + u.ToString(conv == 'X' ? "X" : "x");
                    break;
                case 'c':
                    body = ((char)Convert.ToInt32(a)).ToString();
                    break;
                case 's':
                    body = a is string str ? str : a is nint sp ? Tab.ToStr((byte*)sp) ?? "(null)" : a?.ToString() ?? "(null)";
                    if (prec >= 0 && body.Length > prec)
                    {
                        body = body.Substring(0, prec);
                    }
                    break;
                case 'f':
                case 'F':
                    body = Convert.ToDouble(a).ToString("F" + (prec < 0 ? 6 : prec), System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case 'e':
                case 'g':
                    body = Convert.ToDouble(a).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    break;
                default:
                    body = fmt.Substring(start, i - start + 1);
                    break;
            }
            if (body.Length < width)
            {
                if (left)
                {
                    body = body.PadRight(width);
                }
                else if (zero && "diuxX".IndexOf(conv) >= 0)
                {
                    int sign = body.Length > 0 && (body[0] == '-' || body[0] == '+') ? 1 : 0;
                    body = body.Substring(0, sign) + new string('0', width - body.Length) + body.Substring(sign);
                }
                else
                {
                    body = body.PadLeft(width);
                }
            }
            sb.Append(body);
        }
        return sb.ToString();
    }
}

/// <summary>C: the longjmp of vpx_internal_error. Thrown only when the
/// aom_internal_error_info it was raised on has setjmp set; caught by the
/// try/catch that replaced that info's setjmp.</summary>
internal sealed unsafe class AomInternalError : Exception
{
    public readonly aom_internal_error_info* Info;

    public AomInternalError(aom_internal_error_info* info)
        : base(info->has_detail != 0 ? Tab.ToStr(info->detail) : "aom internal error " + (int)info->error_code)
    {
        Info = info;
    }
}

/// <summary>C's T **x[3] in a struct.</summary>
internal unsafe struct PP3<T> where T : unmanaged
{
    private T** e0, e1, e2;
    public ref T** this[int i] { [MethodImpl(MethodImplOptions.AggressiveInlining)] get { Debug.Assert((uint)i < 3); fixed (T*** p = &e0) { return ref p[i]; } } }
}
