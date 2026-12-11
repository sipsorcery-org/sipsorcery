namespace SIPSorcery.Softphone;

/// <summary>
/// Keeps secrets (account passwords, go live's and network input's keys) in a form only this
/// user on this device can read back: DPAPI on Windows, the Keychain on iOS.
/// </summary>
public interface ISecretProtector
{
    /// <summary>The secret as it's written to a file.</summary>
    string Protect(string plain);

    /// <summary>The secret again; throws if it can't be read here (another user's, or another device's).</summary>
    string Unprotect(string protectedText);
}

/// <summary>
/// Where the shared host keeps its files, and how it protects secrets in them. Each app sets both
/// before it makes the stores (<see cref="AccountStore"/>, <see cref="CallHistory"/>,
/// <see cref="ContactStore"/>, <see cref="LiveStreams"/>, <see cref="PluginHost"/>).
/// </summary>
public static class AppData
{
    private static string? _directory;
    private static ISecretProtector? _secrets;

    /// <summary>
    /// The data folder: the desktop's <c>%LOCALAPPDATA%\SIPSorcery\Softphonev2</c> unless the app
    /// sets another (the iPhone's Application Support). Made if it isn't there.
    /// </summary>
    public static string Directory
    {
        get
        {
            var dir = _directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SIPSorcery", "Softphonev2");
            System.IO.Directory.CreateDirectory(dir);
            return dir;
        }
        set => _directory = value;
    }

    /// <summary>How secrets are protected; the app sets it before anything reads or writes one.</summary>
    public static ISecretProtector Secrets
    {
        get => _secrets ?? throw new InvalidOperationException("AppData.Secrets isn't set: the app sets it as it starts.");
        set => _secrets = value;
    }

    public static string Protect(string plain) => Secrets.Protect(plain);

    public static string Unprotect(string protectedText) => Secrets.Unprotect(protectedText);
}
