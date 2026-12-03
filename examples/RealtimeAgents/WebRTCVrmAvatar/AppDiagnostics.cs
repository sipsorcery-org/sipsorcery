//-----------------------------------------------------------------------------
// Filename: AppDiagnostics.cs
//
// Description: The parts of GET /diagnostics that any of the realtime agent demos
// would report the same way: an engine that's loading or off, the call, and the
// runtime. Program.Diagnostics and AgentEngines add this app's own engines.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents;

namespace WebRTCVrmAvatar;

/// <summary>
/// Diagnostics shared by the demos. None of it is secret: no API keys, and no STUN or
/// endpoint credentials.
/// </summary>
internal static class AppDiagnostics
{
    /// <summary>An engine that's still loading.</summary>
    public static object Loading { get; } = new { status = "loading" };

    /// <summary>An engine that isn't there, and why.</summary>
    public static object Off(string reason) => new { status = "off", reason };

    /// <summary>
    /// The call: its connection, the agent's state and the media it settled on; or, with no
    /// call, that there's none. Either way, how ICE is set up.
    /// </summary>
    public static object Call(RTCPeerConnection? pc, PeerConnectionMediaStream? stream, AvatarRendererBase? avatar,
        IAgentSession? session, string? stunUrl, bool waitForIceGathering)
    {
        var stun = StunServer(stunUrl);
        if (pc == null || stream == null)
        {
            return new { status = "no call", stun, waitForIceGathering };
        }

        var audio = stream.SendFormat;
        return new
        {
            status = pc.connectionState.ToString(),
            agent = session?.State.ToString() ?? "none: no voice",
            audio = audio.FormatName == null ? null : $"{audio.FormatName} at {audio.ClockRate} Hz",
            video = stream.VideoFormat?.FormatName,
            frame = avatar == null ? null : $"{avatar.Width}x{avatar.Height} at {avatar.FrameRate} fps",
            stun,
            waitForIceGathering,
        };
    }

    /// <summary>The process: .NET, the OS, the machine, memory, uptime and the SIPSorcery versions.</summary>
    public static object Runtime()
    {
        using var process = Process.GetCurrentProcess();
        var uptime = DateTime.Now - process.StartTime;
        return new
        {
            dotnet = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            processors = Environment.ProcessorCount,
            memory = $"{process.WorkingSet64 / (1024 * 1024)} MB",
            uptime = $"{(int)uptime.TotalHours}:{uptime:mm\\:ss}",
            sipsorcery = Version(typeof(RTCPeerConnection)),
            realtimeAgents = Version(typeof(AgentSession)),
        };
    }

    /// <summary>An assembly's version, without the commit hash a build may add to it.</summary>
    public static string? Version(Type type) =>
        type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? type.Assembly.GetName().Version?.ToString();

    /// <summary>The STUN or TURN server, without the username and password STUN_URL can carry.</summary>
    public static string StunServer(string? stunUrl) =>
        string.IsNullOrWhiteSpace(stunUrl) ? "none" : stunUrl.Split(';')[0];

    /// <summary>An endpoint's address, without any username, password or query string in it.</summary>
    public static string? Endpoint(Uri? uri) =>
        uri == null ? null : new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.ToString();
}
