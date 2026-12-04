//-----------------------------------------------------------------------------
// Filename: AgentAvatar.cs
//
// Description: Builds an agent's optional video face (--avatar) as a
// SIPSorcery.RealtimeAgents IAvatarRenderer. The agent's AgentSession drives
// its mouth from the voice and puts its video on the call. The faces:
//
//   wav2lip - the default: the photoreal Max Headroom head (MaxWav2LipAvatarRenderer).
//             The Wav2Lip model redraws the mouth from the voice.
//   max     - the SkiaSharp Max Headroom cartoon (CartoonAvatarRenderer), its mouth
//             following the voice's loudness.
//   cartoon - the RealtimeAgents.Avatars flat cartoon face: pure managed, no native
//             libraries.
//   meter   - the RealtimeAgents.Avatars voice meter: the voice's level as an opening
//             bar, a near-free baseline.
//   <file>  - a glTF, GLB or VRM model (.gltf, .glb, .vrm) drawn by the
//             RealtimeAgents.Avatars renderer.
//
// Every face is encoded as H264 with FFmpeg, the bridge's video codec.
//
// Wav2Lip needs its model and persona files (see MaxWav2LipAvatarRenderer) and the
// DirectML onnxruntime build, which is Windows only. A plain --avatar falls back to
// max with a warning when either is missing; --avatar wav2lip insists.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 25 Oct 2026	Aaron Clauson	Created, Wexford, Ireland.
// 04 Dec 2026  Aaron Clauson   The faces are RealtimeAgents avatar renderers, driven by
//                              the agent's AgentSession; cartoon, meter and model files
//                              from the RealtimeAgents.Avatars package.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.IO;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Route;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.Avatars;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.FFmpeg;

namespace SIPSorcery.Cli.Commands.Bridge;

public static class AgentAvatar
{
    public const string WAV2LIP = "wav2lip";
    public const string MAX = "max";
    public const string CARTOON = "cartoon";
    public const string METER = "meter";

    /// <summary>The value meaning "the default avatar": --avatar given without a name.</summary>
    public const string DEFAULT = "";

    /// <summary>The accepted --avatar names; a model file's path is accepted too.</summary>
    public static readonly string[] Names = { WAV2LIP, MAX, CARTOON, METER };

    /// <summary>The model files the glTF renderer draws.</summary>
    private static readonly string[] ModelExtensions = { ".vrm", ".glb", ".gltf" };

    /// <summary>
    /// Checks an --avatar value and resolves the default, without building anything. Returns one of
    /// <see cref="Names"/>, or the path of a model file. Throws <see cref="EdgeException"/> for an
    /// unknown name or a missing model file, or for wav2lip asked for explicitly when it cannot run here.
    /// </summary>
    public static string Resolve(string requested, ILogger logger)
    {
        string trimmed = requested.Trim();
        string name = trimmed.ToLowerInvariant();

        if (name is MAX or CARTOON or METER)
        {
            return name;
        }

        if (IsModelPath(trimmed))
        {
            if (!File.Exists(trimmed))
            {
                throw new EdgeException($"The avatar model '{trimmed}' was not found.");
            }
            return trimmed;
        }

        if (name != WAV2LIP && name != DEFAULT)
        {
            throw new EdgeException(
                $"Unknown avatar '{requested}'. Choose one of: {string.Join(", ", Names)} (default {WAV2LIP}), " +
                "or give the path of a .vrm, .glb or .gltf model.");
        }

        string? unavailable = Wav2LipUnavailableReason();
        if (unavailable == null)
        {
            return WAV2LIP;
        }

        if (name == WAV2LIP)
        {
            throw new EdgeException($"The wav2lip avatar cannot run: {unavailable} Use --avatar max for the cartoon face.");
        }

        logger.LogWarning("The default wav2lip avatar cannot run ({Reason}) Using the max avatar instead; pass --avatar max to choose it explicitly.",
            unavailable.TrimEnd('.'));
        return MAX;
    }

    /// <summary>
    /// Builds the face for an --avatar value (see <see cref="Resolve"/>). The renderer owns its encoder;
    /// the agent's session disposes the renderer.
    /// </summary>
    /// <returns>The renderer, and a short name for it (the avatar's name, or the model's file name).</returns>
    public static (IAvatarRenderer Renderer, string Name) Create(string requested, ILoggerFactory loggerFactory, ILogger logger)
    {
        string name = Resolve(requested, logger);

        if (name == WAV2LIP)
        {
            try
            {
                return (Build(encoder => new MaxWav2LipAvatarRenderer(encoder, loggerFactory)), WAV2LIP);
            }
            catch (Exception excp) when (requested.Trim().Length == 0)
            {
                logger.LogWarning("The default wav2lip avatar failed to load ({Error}). Using the max avatar instead.", excp.Message);
                name = MAX;
            }
            catch (Exception excp)
            {
                throw new EdgeException($"The wav2lip avatar failed to load: {excp.Message}");
            }
        }

        var options = new AvatarRendererOptions { LoggerFactory = loggerFactory };

        switch (name)
        {
            case MAX:
                return (Build(encoder => new CartoonAvatarRenderer(encoder, loggerFactory)), MAX);

            case CARTOON:
                return (Build(encoder => new CartoonFaceRenderer(encoder, options)), CARTOON);

            case METER:
                return (Build(encoder => new VoiceMeterRenderer(encoder, options)), METER);

            default:
                GlbAvatarModel model;
                try
                {
                    model = GlbAvatarModel.Load(name, loggerFactory: loggerFactory);
                }
                catch (Exception excp)
                {
                    throw new EdgeException($"The avatar model '{name}' failed to load: {excp.Message}");
                }
                return (Build(encoder => new GlbAvatarRenderer(model, encoder, options)), Path.GetFileName(name));
        }
    }

    /// <summary>Why the Wav2Lip head cannot run on this machine, or null if it can.</summary>
    public static string? Wav2LipUnavailableReason()
    {
        if (!OperatingSystem.IsWindows())
        {
            return "it needs the DirectML onnxruntime build, which is Windows only.";
        }

        if (!File.Exists(MaxWav2LipAvatarRenderer.ModelPath()))
        {
            return $"its model was not found at {MaxWav2LipAvatarRenderer.ModelPath()} (set WAV2LIP_ONNX or WAV2LIP_DIR).";
        }

        if (!File.Exists(MaxWav2LipAvatarRenderer.PersonaPath()))
        {
            return $"its persona image was not found at {MaxWav2LipAvatarRenderer.PersonaPath()} (set NEURAL_PERSONA or WAV2LIP_DIR).";
        }

        return null;
    }

    private static bool IsModelPath(string value) =>
        ModelExtensions.Any(ext => value.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    /// <summary>Makes a renderer with an H264 encoder, which it owns once made; disposes the encoder if it fails.</summary>
    private static IAvatarRenderer Build(Func<IVideoEncoder, IAvatarRenderer> create)
    {
        var encoder = new FFmpegVideoEncoder();
        try
        {
            return create(encoder);
        }
        catch
        {
            encoder.Dispose();
            throw;
        }
    }
}
