using System.Reflection;
using SIPSorcery.SIP;

namespace SIPSorcery.Softphone.iOS;

/// <summary>The app's version (Info.plist's) and the library's, for the log and the foot of Settings.</summary>
public static class AppInfo
{
    public static string Info(string key) => NSBundle.MainBundle.ObjectForInfoDictionary(key)?.ToString() ?? "?";

    /// <summary>0.0.1 (42.1): the version, and the build number the workflow gave it.</summary>
    public static string Version => $"{Info("CFBundleShortVersionString")} ({Info("CFBundleVersion")})";

    public static string LibraryVersion()
    {
        var assembly = typeof(SIPTransport).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "?";
        // Drop the commit hash SourceLink appends.
        int plus = version.IndexOf('+');
        return plus > 0 ? version[..plus] : version;
    }
}
