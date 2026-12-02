//-----------------------------------------------------------------------------
// Filename: AppDiagnostics.cs
//
// Description: GET /diagnostics for the bench: the avatar and encoder on the
// call, the canned voice, the call and the runtime, in the shape the realtime
// agent demos use. The bench has no speech recognition or model, so those show
// as not used.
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
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.Sherpa;

namespace AvatarBench;

/// <summary>What the bench is running with. None of it is secret.</summary>
public static class AppDiagnostics
{
    /// <summary>The diagnostics, as JSON for the page's Diagnostics panel.</summary>
    /// <param name="stunUrl">The STUN server the calls use, or null for none.</param>
    public static object Report(Bench bench, IReadOnlyList<AvatarOption> avatars, IReadOnlyList<VideoOption> videos,
        SherpaSpeechSynthesizer? voice, string? stunUrl)
    {
        var call = bench.Call;
        var renderer = call?.Avatar?.Inner as AvatarRendererBase;

        object avatar = call == null
            ? new { status = "no call", choices = Choices(avatars.Select(a => (a.Name, a.Unavailable))) }
            : call.Avatar == null
                ? new { status = "none", engine = call.AvatarOption.Name, about = call.AvatarOption.Description }
                : new
                {
                    status = "ready",
                    engine = call.AvatarOption.Name,
                    where = "in process",
                    renderer = call.Avatar.Inner.GetType().Name,
                    pacesItself = call.Avatar.PacesAudioInternally,
                    about = call.AvatarOption.Description,
                };

        object video = call?.VideoOption is { } chosen
            ? new { status = "ready", engine = chosen.Name, codec = chosen.Codec.ToString() }
            : new { status = call == null ? "no call" : "none", choices = Choices(videos.Select(v => (v.Name, v.Unavailable))) };

        return new
        {
            app = "AvatarBench",
            avatar,
            video,
            stt = new { status = "not used", reason = "The bench plays canned lines: nothing listens." },
            llm = new { status = "not used", reason = "The bench says canned lines and typed text: there's no model." },
            tts = new
            {
                status = "ready",
                engine = "Canned lines (WAV)",
                lines = bench.Lines.Count,
                speech = $"{bench.Lines.Sum(l => l.DurationMs) / 1000.0:0} s",
                typedText = voice == null ? "babble: no local voice" : $"sherpa-onnx, {voice.VoiceName} ({voice.SampleRateHz} Hz)",
            },
            call = Call(call, renderer, bench.Lead, stunUrl),
            runtime = Runtime(),
        };
    }

    /// <summary>The choices, each with why it can't be picked when it can't.</summary>
    private static string Choices(IEnumerable<(string Name, string? Unavailable)> choices) =>
        string.Join(", ", choices.Select(c => c.Unavailable == null ? c.Name : $"{c.Name} (unavailable)"));

    /// <summary>The call: its connection, the agent's state and the media it settled on; or that there's none.</summary>
    private static object Call(BenchCall? call, AvatarRendererBase? avatar, TimeSpan lead, string? stunUrl)
    {
        var stun = string.IsNullOrWhiteSpace(stunUrl) ? "none" : stunUrl;
        if (call == null)
        {
            return new { status = "no call", lead = $"{lead.TotalMilliseconds:0} ms", stun };
        }

        var audio = call.Stream.SendFormat;
        return new
        {
            status = call.PeerConnection.connectionState.ToString(),
            agent = call.Session.State.ToString(),
            audio = audio.FormatName == null ? null : $"{audio.FormatName} at {audio.ClockRate} Hz",
            video = call.Stream.VideoFormat?.FormatName,
            frame = avatar == null ? null : $"{avatar.Width}x{avatar.Height} at {avatar.FrameRate} fps",
            lead = $"{call.Session.AvatarLead.TotalMilliseconds:0} ms",
            stun,
        };
    }

    /// <summary>The process: .NET, the OS, the machine, memory, uptime and the SIPSorcery versions.</summary>
    private static object Runtime()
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
    private static string? Version(Type type) =>
        type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? type.Assembly.GetName().Version?.ToString();
}
