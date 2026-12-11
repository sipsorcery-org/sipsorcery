using System.Runtime.InteropServices;
using System.Text;

namespace SIPSorcery.Softphone;

/// <summary>
/// The desktop's <see cref="ISecretProtector"/>: DPAPI (CryptProtectData) for the current Windows
/// user, so a password or key in the data folder can only be read back by the same user on this PC.
/// P/Invoke rather than a package for two calls. The entropy is the one the account store has
/// always used, so files written before the shared host still read.
/// </summary>
internal sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SIPSorcery.Softphonev2.accounts");

    public string Protect(string plain) =>
        Convert.ToBase64String(Crypt(Encoding.UTF8.GetBytes(plain), protect: true));

    public string Unprotect(string protectedText) =>
        Encoding.UTF8.GetString(Crypt(Convert.FromBase64String(protectedText), protect: false));

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    private static byte[] Crypt(byte[] input, bool protect)
    {
        var inHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        var entHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var dataIn = new DataBlob { Size = input.Length, Data = inHandle.AddrOfPinnedObject() };
            var entropy = new DataBlob { Size = Entropy.Length, Data = entHandle.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref dataIn, "Softphone SIP password", ref entropy, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var dataOut)
                : CryptUnprotectData(ref dataIn, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out dataOut);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[dataOut.Size];
                Marshal.Copy(dataOut.Data, result, 0, dataOut.Size);
                return result;
            }
            finally { LocalFree(dataOut.Data); }
        }
        finally
        {
            inHandle.Free();
            entHandle.Free();
        }
    }
}
