//-----------------------------------------------------------------------------
// Filename: GlbAvatarModel.cs
//
// Description: A glTF/GLB/VRM avatar loaded once, with its VRM Animation actions,
// for any number of GlbAvatarRenderers to draw at the same time.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from maxheadroom's FastGlbAvatarRenderer.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.RealtimeAgents.Avatars.Animation;
using SIPSorcery.RealtimeAgents.Avatars.LipSync;
using SIPSorcery.RealtimeAgents.Avatars.Loading;
using SIPSorcery.RealtimeAgents.Avatars.Scene;

namespace SIPSorcery.RealtimeAgents.Avatars;

/// <summary>
/// An avatar model: a glTF 2.0 (.gltf, .glb) or VRM (.vrm, 0.x or 1.0) file and,
/// optionally, a folder of VRM Animation (.vrma) clips it can act out. Loading
/// decodes the meshes, skeleton, morph targets and textures, which takes a moment
/// for a full VRM, so load it once and share it: renderers only read it.
/// </summary>
/// <remarks>
/// <para>
/// The mouth is driven through a VRM's five vowel expressions (<c>aa</c>,
/// <c>ih</c>, <c>ou</c>, <c>ee</c>, <c>oh</c>, or VRM 0.x's <c>a</c> to <c>o</c>),
/// else through morph targets of those names or the common VRoid and VRChat names
/// for them; the eyes blink through the VRM blink expression, else a morph named
/// for a blink. A model with neither still renders, with a still face.
/// </para>
/// <para>
/// Actions need a VRM model, whose humanoid bone map the clips are retargeted
/// onto; a plain glTF has none and loads with no actions.
/// </para>
/// </remarks>
public sealed class GlbAvatarModel
{
    private readonly Dictionary<string, VrmaPlayer> _actions;

    private GlbAvatarModel(
        string name,
        SkinnedModel skinned,
        bool facesAway,
        Dictionary<int, NodeTransform> restPose,
        Dictionary<string, VrmaPlayer> actions)
    {
        Name = name;
        Skinned = skinned;
        FacesAway = facesAway;
        RestPose = restPose;
        _actions = actions;
        ActionNames = actions.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        TriangleCount = skinned.Meshes.Sum(m => m.Primitives.Sum(p => p.Indices.Length / 3));
        LipSyncMorphs = new VisemeMapper(skinned).Resolved.Values.ToArray();
    }

    /// <summary>The model's file name, without its extension.</summary>
    public string Name { get; }

    /// <summary>The actions <see cref="GlbAvatarRenderer.TriggerAction"/> can play: the .vrma file names, without the extension.</summary>
    public IReadOnlyList<string> ActionNames { get; }

    /// <summary>How many triangles each frame draws.</summary>
    public int TriangleCount { get; }

    /// <summary>
    /// What the voice moves, one per vowel viseme the model has: the VRM expressions
    /// (<c>aa</c>, <c>ih</c>, …) where it has them, else the morph targets found by
    /// name. Empty when the model has neither, and so can't lip sync.
    /// </summary>
    public IReadOnlyList<string> LipSyncMorphs { get; }

    /// <summary>The meshes, skeleton and morph targets; read-only once loaded.</summary>
    internal SkinnedModel Skinned { get; }

    /// <summary>True for a VRM 0.x model, which faces -Z and is turned round to face the camera.</summary>
    internal bool FacesAway { get; }

    /// <summary>The arms lowered from the authored T-pose, the pose every frame starts from.</summary>
    internal IReadOnlyDictionary<int, NodeTransform> RestPose { get; }

    /// <summary>
    /// Loads a model, and the actions in <paramref name="actionsDirectory"/> if given.
    /// </summary>
    /// <param name="modelPath">A .gltf, .glb or .vrm file.</param>
    /// <param name="actionsDirectory">A folder of .vrma clips, or null for none. A clip that fails to load is skipped, with a warning.</param>
    /// <param name="faceAway">
    /// Whether the model faces -Z and needs turning round to face the camera. Null
    /// works it out: VRM 0.x models face -Z, VRM 1.0 and plain glTF face +Z.
    /// </param>
    /// <param name="loggerFactory">Logging; none if null.</param>
    /// <exception cref="FileNotFoundException">The model file doesn't exist.</exception>
    public static GlbAvatarModel Load(
        string modelPath,
        string? actionsDirectory = null,
        bool? faceAway = null,
        ILoggerFactory? loggerFactory = null)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            throw new ArgumentException("A model path is required.", nameof(modelPath));
        }
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("The avatar model doesn't exist.", modelPath);
        }

        var logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<GlbAvatarModel>();

        var skinned = GltfLoader.Load(modelPath, warning => logger.LogWarning("Avatar model {Path}: {Warning}", modelPath, warning));
        bool facesAway = faceAway ?? VrmHumanoid.IsVrm0(modelPath);

        var pose = new Pose();
        var relaxed = RestPoseBuilder.RelaxArms(skinned, pose);
        var restPose = new Dictionary<int, NodeTransform>(pose.NodeOverrides);

        var actions = LoadActions(skinned, actionsDirectory, facesAway, logger);

        var model = new GlbAvatarModel(Path.GetFileNameWithoutExtension(modelPath), skinned, facesAway, restPose, actions);

        logger.LogInformation(
            "Avatar model {Name} loaded: {Triangles} triangles, lip sync on [{Visemes}], arms relaxed [{Arms}], {Count} actions [{Actions}].",
            model.Name, model.TriangleCount, string.Join(", ", model.LipSyncMorphs), string.Join(", ", relaxed),
            model.ActionNames.Count, string.Join(", ", model.ActionNames));

        return model;
    }

    /// <summary>The action a word names: an exact match, else the first whose name starts with it (so "clap" finds "Clapping").</summary>
    internal bool TryFindAction(string? word, [NotNullWhen(true)] out string? name, [NotNullWhen(true)] out VrmaPlayer? action)
    {
        (name, action) = (null, null);
        word = word?.Trim();
        if (string.IsNullOrEmpty(word))
        {
            return false;
        }

        name = ActionNames.FirstOrDefault(n => n.Equals(word, StringComparison.OrdinalIgnoreCase))
            ?? ActionNames.FirstOrDefault(n => n.StartsWith(word, StringComparison.OrdinalIgnoreCase));
        action = name is null ? null : _actions[name];
        return action is not null;
    }

    // A player only reads its clip and the model, and writes the pose it's given, so
    // one per clip serves every renderer.
    private static Dictionary<string, VrmaPlayer> LoadActions(
        SkinnedModel skinned,
        string? actionsDirectory,
        bool facesAway,
        ILogger logger)
    {
        var actions = new Dictionary<string, VrmaPlayer>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(actionsDirectory))
        {
            return actions;
        }
        if (!Directory.Exists(actionsDirectory))
        {
            logger.LogWarning("The avatar actions folder {Folder} doesn't exist; the avatar has no actions.", actionsDirectory);
            return actions;
        }

        var bones = skinned.HumanoidBones;
        if (bones.Count == 0)
        {
            logger.LogWarning("The avatar model has no VRM humanoid bone map to retarget actions onto; it has no actions.");
            return actions;
        }

        foreach (var file in Directory.EnumerateFiles(actionsDirectory, "*.vrma"))
        {
            try
            {
                // The clips are authored VRM 1.0 (+Z); a model facing -Z mirrors them to match.
                actions[Path.GetFileNameWithoutExtension(file)] = new VrmaPlayer(skinned, bones, new VrmaClip(file), reversedFacing: facesAway);
            }
            catch (Exception excp)
            {
                logger.LogWarning(excp, "The avatar action {File} failed to load; skipping it.", file);
            }
        }

        return actions;
    }
}
