//-----------------------------------------------------------------------------
// Filename: PoseEvaluator.cs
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
using SIPSorcery.RealtimeAgents.Avatars.Scene;

namespace SIPSorcery.RealtimeAgents.Avatars.Animation;

/// <summary>
/// Turns a <see cref="SkinnedModel"/> + <see cref="Pose"/> into flat world-space
/// geometry (an <see cref="AvatarModel"/>) that the rasterizer consumes. The
/// render model is allocated once and its vertex arrays are overwritten in place
/// each frame, so per-frame evaluation does no allocation.
/// </summary>
internal sealed class PoseEvaluator
{
    private readonly SkinnedModel _model;
    private readonly AvatarModel _render = new();

    // Scratch for node global matrices, recomputed per Evaluate.
    private readonly Matrix4x4[] _global;
    private readonly bool[] _computed;
    // Reused per-frame skinning-matrix buffer, sized to the largest skin.
    private readonly Matrix4x4[] _skinMats;

    // Maps render primitives back to their source skinned primitives (same order).
    private readonly List<(int meshIndex, SkinnedPrimitive src, Primitive dst)> _map = new();

    // Each mesh's morph weights this frame, and the morphs among them that aren't zero.
    private readonly float[][] _morphWeights;
    private readonly int[][] _activeMorphs;
    private readonly int[] _activeCounts;

    public PoseEvaluator(SkinnedModel model)
    {
        _model = model;
        _global = new Matrix4x4[model.Nodes.Length];
        _computed = new bool[model.Nodes.Length];
        int maxJoints = 0;
        foreach (var m in model.Meshes)
            if (m.Skin is { } s) maxJoints = Math.Max(maxJoints, s.JointCount);
        _skinMats = new Matrix4x4[Math.Max(1, maxJoints)];
        _morphWeights = new float[model.Meshes.Count][];
        _activeMorphs = new int[model.Meshes.Count][];
        _activeCounts = new int[model.Meshes.Count];
        for (int i = 0; i < model.Meshes.Count; i++)
        {
            int count = model.Meshes[i].MorphTargetNames.Length;
            _morphWeights[i] = new float[count];
            _activeMorphs[i] = new int[count];
        }
        BuildRenderModel();
    }

    public AvatarModel RenderModel => _render;

    /// <summary>World-space position of a node after the most recent <see cref="Evaluate"/> (excludes ModelTransform).</summary>
    public Vector3 NodeWorldPosition(int nodeIndex) => _global[nodeIndex].Translation;

    private void BuildRenderModel()
    {
        for (int meshIndex = 0; meshIndex < _model.Meshes.Count; meshIndex++)
        {
            var mesh = _model.Meshes[meshIndex];
            var rMesh = new Mesh { Name = mesh.Name };
            foreach (var src in mesh.Primitives)
            {
                var dst = new Primitive
                {
                    Positions = new Vector3[src.VertexCount],
                    Normals = new Vector3[src.VertexCount],
                    TexCoords = src.TexCoords, // uv is static, share it
                    Indices = src.Indices,     // topology is static, share it
                    Material = src.Material,
                };
                rMesh.Primitives.Add(dst);
                _map.Add((meshIndex, src, dst));
            }
            _render.Meshes.Add(rMesh);
        }
    }

    public AvatarModel Evaluate(Pose pose)
    {
        ComputeGlobals(pose);
        ResolveMorphWeights(pose);

        _render.BoundsMin = new Vector3(float.MaxValue);
        _render.BoundsMax = new Vector3(float.MinValue);

        foreach (var (meshIndex, src, dst) in _map)
        {
            var mesh = _model.Meshes[meshIndex];
            if (src.IsSkinned && mesh.Skin is { } skin)
                EvaluateSkinned(meshIndex, skin, src, dst, pose);
            else
                EvaluateRigid(meshIndex, src, dst, pose);
        }

        return _render;
    }

    private void ComputeGlobals(Pose pose)
    {
        Array.Clear(_computed);
        for (int i = 0; i < _global.Length; i++)
            ResolveGlobal(i, pose);
    }

    private Matrix4x4 ResolveGlobal(int nodeIndex, Pose pose)
    {
        if (_computed[nodeIndex]) return _global[nodeIndex];

        ref readonly var node = ref _model.Nodes[nodeIndex];
        Matrix4x4 local = pose.NodeOverrides.TryGetValue(nodeIndex, out var ov)
            ? ov.Matrix
            : node.LocalMatrix;

        Matrix4x4 global = node.Parent >= 0
            ? local * ResolveGlobal(node.Parent, pose)
            : local;

        _global[nodeIndex] = global;
        _computed[nodeIndex] = true;
        return global;
    }

    private void EvaluateSkinned(int meshIndex, Skin skin, SkinnedPrimitive src, Primitive dst, Pose pose)
    {
        // Precompute skinning matrices: invBind * globalJoint (row-vector convention).
        int jc = skin.JointCount;
        var skinMats = _skinMats;
        for (int j = 0; j < jc; j++)
            skinMats[j] = skin.InverseBind[j] * _global[skin.JointNodeIndices[j]];

        var weightsByMorph = _morphWeights[meshIndex];
        var active = _activeMorphs[meshIndex].AsSpan(0, _activeCounts[meshIndex]);

        var joints = src.JointIndices!;
        var weights = src.Weights!;
        var basePos = src.BasePositions;
        var baseNrm = src.BaseNormals;

        for (int v = 0; v < src.VertexCount; v++)
        {
            Vector3 p = basePos[v];
            Vector3 n = baseNrm[v];
            ApplyMorphs(src, weightsByMorph, active, v, ref p, ref n);

            int b = v * 4;
            Vector3 sp = Vector3.Zero;
            Vector3 sn = Vector3.Zero;
            for (int k = 0; k < 4; k++)
            {
                float w = weights[b + k];
                if (w == 0f) continue;
                var m = skinMats[joints[b + k]];
                sp += Vector3.Transform(p, m) * w;
                sn += Vector3.TransformNormal(n, m) * w;
            }

            var wp = Vector3.Transform(sp, pose.ModelTransform);
            dst.Positions[v] = wp;
            dst.Normals[v] = Vector3.Normalize(Vector3.TransformNormal(sn, pose.ModelTransform));
            _render.GrowBounds(wp);
        }
    }

    private void EvaluateRigid(int meshIndex, SkinnedPrimitive src, Primitive dst, Pose pose)
    {
        Matrix4x4 world = _global[_model.Meshes[meshIndex].NodeIndex] * pose.ModelTransform;
        var weightsByMorph = _morphWeights[meshIndex];
        var active = _activeMorphs[meshIndex].AsSpan(0, _activeCounts[meshIndex]);

        for (int v = 0; v < src.VertexCount; v++)
        {
            Vector3 p = src.BasePositions[v];
            Vector3 n = src.BaseNormals[v];
            ApplyMorphs(src, weightsByMorph, active, v, ref p, ref n);

            var wp = Vector3.Transform(p, world);
            dst.Positions[v] = wp;
            dst.Normals[v] = Vector3.Normalize(Vector3.TransformNormal(n, world));
            _render.GrowBounds(wp);
        }
    }

    private static void ApplyMorphs(SkinnedPrimitive src, float[] weights, ReadOnlySpan<int> active, int v, ref Vector3 p, ref Vector3 n)
    {
        foreach (int idx in active)
        {
            if (idx >= src.Morphs.Length) continue;   // A primitive with fewer targets than its mesh.
            var mt = src.Morphs[idx];
            float w = weights[idx];
            p += mt.PositionDeltas[v] * w;
            if (mt.NormalDeltas is { } nd) n += nd[v] * w;
        }
    }

    // Each mesh's morph weights for the pose: those set by name, plus each expression's
    // weight times its binds' (VRM clamps the sum to 0..1). Only the non-zero ones are
    // kept active, so a frame with a closed mouth and open eyes applies none.
    private void ResolveMorphWeights(Pose pose)
    {
        for (int m = 0; m < _model.Meshes.Count; m++)
        {
            var weights = _morphWeights[m];
            Array.Clear(weights);
            if (pose.MorphWeights.Count > 0)
            {
                var names = _model.Meshes[m].MorphTargetNames;
                for (int i = 0; i < names.Length; i++)
                {
                    if (pose.MorphWeights.TryGetValue(names[i], out float w))
                        weights[i] = w;
                }
            }
        }

        foreach (var (name, weight) in pose.ExpressionWeights)
        {
            if (weight == 0f || !_model.Expressions.TryGetValue(name, out var expression)) continue;
            float w = expression.IsBinary ? (weight > 0.5f ? 1f : 0f) : weight;
            foreach (var bind in expression.Binds)
                _morphWeights[bind.Mesh][bind.Morph] += w * bind.Weight;
        }

        for (int m = 0; m < _model.Meshes.Count; m++)
        {
            var weights = _morphWeights[m];
            var active = _activeMorphs[m];
            int count = 0;
            for (int i = 0; i < weights.Length; i++)
            {
                if (weights[i] == 0f) continue;
                weights[i] = Math.Clamp(weights[i], 0f, 1f);
                active[count++] = i;
            }
            _activeCounts[m] = count;
        }
    }
}
