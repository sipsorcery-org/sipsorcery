//-----------------------------------------------------------------------------
// Filename: AvatarFace.cs
//
// Description: The avatar's face on a video call: a VRM, GLB or glTF model
// drawn on the CPU by SIPSorcery.RealtimeAgents.Avatars, or its cartoon face
// or voice meter. The model loads once and every call shares it; each call
// has a renderer of its own, with an encoder in the codec the call agreed
// (SIPSorcery's managed VP8, VP9 and H.264 encoders: no native libraries).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 19 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Microsoft.Extensions.Logging;
using SIPSorcery.H264;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.Avatars;
using SIPSorcery.VP9;
using SIPSorceryMedia.Abstractions;
using Vpx.Net;

namespace AgentAvatar;

public sealed class AvatarFace
{
    public const string Cartoon = "cartoon";
    public const string Meter = "meter";

    // A keyframe this often, whether asked for or not: some SIP phones never ask (no RTCP feedback).
    private const int KeyframeSeconds = 3;
    private const int VideoBitrateKbps = 1000;

    private readonly GlbAvatarModel? _model;
    private readonly string _kind;
    private readonly AvatarRendererOptions _options;

    private AvatarFace(GlbAvatarModel? model, string kind, string name, bool? female, AvatarRendererOptions options)
    {
        _model = model;
        _kind = kind;
        Name = name;
        Female = female;
        _options = options;
    }

    /// <summary>What it is, for the console and the call card.</summary>
    public string Name { get; }

    /// <summary>The model's gender, from a <c>female</c> or <c>male</c> folder on its path; null if neither.</summary>
    public bool? Female { get; }

    /// <summary>The model's VRM Animation actions, which the renderer can play.</summary>
    public IReadOnlyList<string> Actions => _model?.ActionNames ?? [];

    /// <summary>
    /// The face <paramref name="avatar"/> names: <see cref="Cartoon"/>, <see cref="Meter"/>, or a
    /// .vrm, .glb or .gltf file, whose actions are the .vrma clips in a <c>vrma</c> folder beside
    /// it or one up.
    /// </summary>
    /// <exception cref="FileNotFoundException">There's no such model.</exception>
    public static AvatarFace Load(string avatar, AvatarRendererOptions options, ILoggerFactory loggerFactory)
    {
        if (avatar.Equals(Cartoon, StringComparison.OrdinalIgnoreCase)) return new AvatarFace(null, Cartoon, "the cartoon face", null, options);
        if (avatar.Equals(Meter, StringComparison.OrdinalIgnoreCase)) return new AvatarFace(null, Meter, "the voice meter", null, options);

        var path = Path.GetFullPath(avatar);
        var model = GlbAvatarModel.Load(path, FindActions(path), loggerFactory: loggerFactory);
        return new AvatarFace(model, "model", model.Name, GenderFromPath(path), options);
    }

    /// <summary>
    /// A renderer for one call, encoding in <paramref name="codec"/>. The renderer owns the
    /// encoder; the session disposes the renderer when the call's over.
    /// </summary>
    public AvatarRendererBase CreateRenderer(VideoCodecsEnum codec)
    {
        var encoder = CreateEncoder(codec, _options.FrameRate);
        return _kind switch
        {
            Cartoon => new CartoonFaceRenderer(encoder, _options),
            Meter => new VoiceMeterRenderer(encoder, _options),
            _ => new GlbAvatarRenderer(_model!, encoder, _options),
        };
    }

    private static IVideoEncoder CreateEncoder(VideoCodecsEnum codec, int frameRate) => codec switch
    {
        VideoCodecsEnum.VP8 => new VP8Codec { TargetBitrateKbps = VideoBitrateKbps, KeyframeIntervalFrames = frameRate * KeyframeSeconds },
        VideoCodecsEnum.VP9 => new VP9Codec(VideoBitrateKbps, keyFrameInterval: frameRate * KeyframeSeconds),
        // SIPSorcery.H264 is for educational use (see its README): the softphone's iPhone app does only H.264.
        VideoCodecsEnum.H264 => new H264Codec
        {
            TargetBitrateKbps = VideoBitrateKbps,
            FrameRate = frameRate,
            KeyframeIntervalFrames = frameRate * KeyframeSeconds,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, "No encoder for it."),
    };

    /// <summary>A <c>vrma</c> folder beside the model or one up (models/male/X.vrm and models/vrma).</summary>
    private static string? FindActions(string modelPath)
    {
        var dir = Path.GetDirectoryName(modelPath);
        for (int up = 0; up < 2 && dir != null; up++, dir = Path.GetDirectoryName(dir))
        {
            var vrma = Path.Combine(dir, "vrma");
            if (Directory.Exists(vrma)) return vrma;
        }
        return null;
    }

    /// <summary>A <c>female</c> or <c>male</c> folder holding the model, or one up, as WebRTCVrmAvatar sorts its models.</summary>
    private static bool? GenderFromPath(string modelPath)
    {
        var dir = Path.GetDirectoryName(modelPath);
        for (int up = 0; up < 2 && dir != null; up++, dir = Path.GetDirectoryName(dir))
        {
            var name = Path.GetFileName(dir);
            if (name.Equals("female", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.Equals("male", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return null;
    }
}
