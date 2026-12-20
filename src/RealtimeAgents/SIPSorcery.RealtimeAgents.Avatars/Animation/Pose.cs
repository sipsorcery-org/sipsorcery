//-----------------------------------------------------------------------------
// Filename: Pose.cs
//
// Description: Part of the pure-managed CPU glTF/GLB/VRM avatar renderer,
// ported from the maxheadroom repo's FastAvatar (AvatarRenderer.Core).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Ported from maxheadroom (src/Max/FastAvatar).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Numerics;

namespace SIPSorcery.RealtimeAgents.Avatars.Animation;

/// <summary>
/// Describes how to deform a <see cref="Scene.SkinnedModel"/> for one frame:
/// per-node local-transform overrides (bone posing) and morph-target weights
/// (blendshapes / expressions), plus an overall model transform.
/// </summary>
internal sealed class Pose
{
    /// <summary>Overrides a node's local transform (e.g. rotate a shoulder). Keyed by node index.</summary>
    public Dictionary<int, NodeTransform> NodeOverrides { get; } = new();

    /// <summary>Morph-target weights by target name (0..1), applied to any mesh with a matching target.</summary>
    public Dictionary<string, float> MorphWeights { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// VRM expression weights (0..1) by expression name, as <see cref="Scene.SkinnedModel.Expressions"/>
    /// names them. Each moves the morph targets it binds, added to any <see cref="MorphWeights"/>.
    /// </summary>
    public Dictionary<string, float> ExpressionWeights { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Applied to all geometry after skinning (e.g. root rotation to face the camera).</summary>
    public Matrix4x4 ModelTransform { get; set; } = Matrix4x4.Identity;

    public void SetMorph(string name, float weight) => MorphWeights[name] = weight;

    public void RotateNode(int nodeIndex, Quaternion rotation, NodeTransform bind)
    {
        var t = NodeOverrides.TryGetValue(nodeIndex, out var existing) ? existing : bind;
        t.Rotation = rotation;
        NodeOverrides[nodeIndex] = t;
    }
}

internal struct NodeTransform
{
    public Vector3 Translation;
    public Quaternion Rotation;
    public Vector3 Scale;

    public readonly Matrix4x4 Matrix =>
        Matrix4x4.CreateScale(Scale) *
        Matrix4x4.CreateFromQuaternion(Rotation) *
        Matrix4x4.CreateTranslation(Translation);
}
