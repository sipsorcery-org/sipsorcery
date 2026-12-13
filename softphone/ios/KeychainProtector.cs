using System.Security.Cryptography;
using System.Text;
using Security;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Passwords and keys in the data folder (<see cref="AppData"/>), as the desktop keeps them with
/// DPAPI: encrypted here with a key of the app's own, kept in the Keychain. AES-256-CBC, with an
/// HMAC-SHA256 over the IV and the ciphertext. The key stays on this phone (not in backups, so
/// a backup restored elsewhere needs the passwords typed again) and can be read once the phone's
/// been unlocked after a restart, so the app can register while it's locked.
/// </summary>
internal sealed class KeychainProtector : ISecretProtector
{
    private const string Service = "SIPSorcery.Softphone";
    private const string Account = "data-key";
    private byte[]? _key;   // 32 bytes for AES, then 32 for the HMAC.

    private byte[] Key => _key ??= Load();

    private static SecRecord Query() => new(SecKind.GenericPassword) { Service = Service, Account = Account };

    // The key, or a new one the first time. Any other failure throws rather than making a new
    // key, which would leave every password already saved unreadable.
    private static byte[] Load()
    {
        var data = SecKeyChain.QueryAsData(Query(), false, out var status);
        if (status == SecStatusCode.Success && data is { Length: 64 }) return data.ToArray();
        if (status != SecStatusCode.ItemNotFound)
            throw new CryptographicException($"the Keychain didn't give the data key ({status})");

        var key = RandomNumberGenerator.GetBytes(64);
        var record = Query();
        record.ValueData = NSData.FromArray(key);
        record.Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly;
        var added = SecKeyChain.Add(record);
        if (added != SecStatusCode.Success) throw new CryptographicException($"the Keychain didn't keep the data key ({added})");
        AppLog.Write("keychain: made the key for passwords");
        return key;
    }

    /// <summary>
    /// Whether the Keychain can be read: not after a restart until the phone's first unlock, which
    /// a launch for a push can come before (PLAN.md section 3). The passwords can't be read then.
    /// </summary>
    public bool Readable
    {
        get
        {
            try { _ = Key; return true; }
            catch (CryptographicException) { return false; }
        }
    }

    /// <summary>
    /// The App ID prefix (the team ID, for any app made since 2011), from the access group the
    /// Keychain gives the app's items: there's no other way to read it on iOS. Null if the Keychain
    /// can't be read.
    /// </summary>
    public static string? AppIdPrefix()
    {
        if (AppData.Secrets is not KeychainProtector { Readable: true }) return null;
        var record = SecKeyChain.QueryAsRecord(Query(), out var status);
        var group = status == SecStatusCode.Success ? record?.AccessGroup : null;
        int dot = group?.IndexOf('.') ?? -1;
        return dot > 0 ? group![..dot] : null;
    }

    public string Protect(string plain)
    {
        var key = Key;
        using var aes = Aes.Create();
        aes.Key = key[..32];
        var iv = RandomNumberGenerator.GetBytes(16);
        byte[] body = [.. iv, .. aes.EncryptCbc(Encoding.UTF8.GetBytes(plain), iv)];
        return Convert.ToBase64String([.. body, .. HMACSHA256.HashData(key[32..], body)]);
    }

    public string Unprotect(string protectedText)
    {
        var key = Key;
        var all = Convert.FromBase64String(protectedText);
        if (all.Length < 16 + 16 + 32) throw new CryptographicException("not a password this app saved");
        var body = all[..^32];
        if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key[32..], body), all[^32..]))
            throw new CryptographicException("saved with another key (another phone's, or from before a reinstall)");
        using var aes = Aes.Create();
        aes.Key = key[..32];
        return Encoding.UTF8.GetString(aes.DecryptCbc(body[16..], body[..16]));
    }
}
