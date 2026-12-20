//-----------------------------------------------------------------------------
// Filename: GltfLoader.cs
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
using System.Text.Json;
using SIPSorcery.RealtimeAgents.Avatars.Animation;
using SIPSorcery.RealtimeAgents.Avatars.Scene;
using SharpGLTF.Schema2;
using SIPSorcery.RealtimeAgents.Avatars.Rendering;
using Texture = SIPSorcery.RealtimeAgents.Avatars.Rendering.Texture;
using SceneMaterial = SIPSorcery.RealtimeAgents.Avatars.Scene.Material;
using SceneMesh = SIPSorcery.RealtimeAgents.Avatars.Scene.SkinnedMesh;
using SceneNode = SIPSorcery.RealtimeAgents.Avatars.Scene.Node;
using SceneSkin = SIPSorcery.RealtimeAgents.Avatars.Scene.Skin;

namespace SIPSorcery.RealtimeAgents.Avatars.Loading;

/// <summary>
/// Loads a glTF/GLB/VRM file into a <see cref="SkinnedModel"/> (skeleton, skin
/// bindings, morph targets, and for a VRM its humanoid bones and expressions).
/// VRM is glTF 2.0 under the hood; spring bones aren't read.
/// </summary>
internal static class GltfLoader
{
    /// <param name="path">A .gltf, .glb or .vrm file.</param>
    /// <param name="warn">Told of anything skipped, such as a texture that won't decode.</param>
    public static SkinnedModel Load(string path, Action<string>? warn = null)
    {
        var settings = new ReadSettings
        {
            Validation = SharpGLTF.Validation.ValidationMode.TryFix,
        };

        var root = ModelRoot.Load(path, settings);
        var textureCache = new Dictionary<int, Texture?>();

        var nodes = BuildNodes(root, warn);
        var meshes = new List<SceneMesh>();

        foreach (var node in root.LogicalNodes)
        {
            if (node.Mesh is null) continue;

            SceneSkin? skin = node.Skin is { } gltfSkin ? BuildSkin(gltfSkin) : null;
            var morphNames = ReadMorphTargetNames(node.Mesh);

            var mesh = new SceneMesh
            {
                Name = node.Mesh.Name ?? node.Name ?? "mesh",
                NodeIndex = node.LogicalIndex,
                GltfMeshIndex = node.Mesh.LogicalIndex,
                Skin = skin,
                MorphTargetNames = morphNames,
            };

            foreach (var prim in node.Mesh.Primitives)
            {
                if (prim.DrawPrimitiveType != PrimitiveType.TRIANGLES) continue;

                var posAccessor = prim.GetVertexAccessor("POSITION");
                if (posAccessor is null) continue;

                var positions = posAccessor.AsVector3Array().ToArray();

                Vector3[] normals = new Vector3[positions.Length];
                var normAccessor = prim.GetVertexAccessor("NORMAL");
                if (normAccessor is not null)
                {
                    var src = normAccessor.AsVector3Array();
                    for (int i = 0; i < normals.Length; i++) normals[i] = src[i];
                }

                Vector2[]? uvs = null;
                var uvAccessor = prim.GetVertexAccessor("TEXCOORD_0");
                if (uvAccessor is not null)
                {
                    var src = uvAccessor.AsVector2Array();
                    uvs = new Vector2[src.Count];
                    for (int i = 0; i < uvs.Length; i++) uvs[i] = src[i];
                }

                int[]? jointIdx = null;
                float[]? weights = null;
                if (skin is not null)
                    ReadSkinBindings(prim, positions.Length, out jointIdx, out weights);

                var indices = prim.GetIndices();
                var idx = new int[indices.Count];
                for (int i = 0; i < idx.Length; i++) idx[i] = (int)indices[i];

                var morphs = ReadMorphTargets(prim, positions.Length);
                var material = BuildMaterial(prim.Material, textureCache, warn);

                mesh.Primitives.Add(new SkinnedPrimitive
                {
                    BasePositions = positions,
                    BaseNormals = normals,
                    TexCoords = uvs,
                    Indices = idx,
                    Material = material,
                    JointIndices = jointIdx,
                    Weights = weights,
                    Morphs = morphs,
                });
            }

            if (mesh.Primitives.Count > 0) meshes.Add(mesh);
        }

        // The VRM blocks SharpGLTF doesn't model: read from the JSON itself.
        using var json = JsonDocument.Parse(VrmHumanoid.ReadJsonChunk(path));
        return new SkinnedModel
        {
            Nodes = nodes,
            Meshes = meshes,
            HumanoidBones = VrmHumanoid.Parse(json.RootElement),
            Expressions = VrmExpressions.Parse(json.RootElement, meshes),
        };
    }

    /// <summary>Convenience: load and evaluate at the rest (bind) pose.</summary>
    public static AvatarModel LoadBindPose(string path)
    {
        var model = Load(path);
        return new PoseEvaluator(model).Evaluate(new Pose());
    }

    private static SceneNode[] BuildNodes(ModelRoot root, Action<string>? warn)
    {
        var nodes = new SceneNode[root.LogicalNodes.Count];
        foreach (var n in root.LogicalNodes)
        {
            string name = n.Name ?? $"node{n.LogicalIndex}";
            var (translation, rotation, scale) = Decompose(n.LocalTransform, name, warn);
            nodes[n.LogicalIndex] = new SceneNode
            {
                Parent = n.VisualParent?.LogicalIndex ?? -1,
                Name = name,
                Translation = translation,
                Rotation = rotation,
                Scale = scale,
            };
        }
        return nodes;
    }

    // A node's transform as translation, rotation and scale. A node may give a matrix
    // instead (an FBX export often does). SharpGLTF refuses one that isn't a rotation
    // and scale, such as a shear; one it lets through that still won't decompose here
    // keeps only its translation.
    private static (Vector3 Translation, Quaternion Rotation, Vector3 Scale) Decompose(
        SharpGLTF.Transforms.AffineTransform transform, string name, Action<string>? warn)
    {
        if (transform.IsSRT)
        {
            return (transform.Translation, transform.Rotation, transform.Scale);
        }

        var matrix = transform.Matrix;
        if (Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation))
        {
            return (translation, Quaternion.Normalize(rotation), scale);
        }
        warn?.Invoke($"Node {name} has a matrix that isn't a rotation and scale; only its translation is used.");
        return (matrix.Translation, Quaternion.Identity, Vector3.One);
    }

    private static SceneSkin BuildSkin(SharpGLTF.Schema2.Skin gltfSkin)
    {
        int count = gltfSkin.JointsCount;
        var jointNodes = new int[count];
        var invBind = new Matrix4x4[count];
        for (int i = 0; i < count; i++)
        {
            var (joint, ibm) = gltfSkin.GetJoint(i);
            jointNodes[i] = joint.LogicalIndex;
            invBind[i] = ibm;
        }
        return new SceneSkin { JointNodeIndices = jointNodes, InverseBind = invBind };
    }

    private static void ReadSkinBindings(MeshPrimitive prim, int vertexCount, out int[] jointIdx, out float[] weights)
    {
        jointIdx = new int[vertexCount * 4];
        weights = new float[vertexCount * 4];

        var jAcc = prim.GetVertexAccessor("JOINTS_0");
        var wAcc = prim.GetVertexAccessor("WEIGHTS_0");
        if (jAcc is null || wAcc is null) return;

        var j = jAcc.AsVector4Array();
        var w = wAcc.AsVector4Array();
        for (int i = 0; i < vertexCount; i++)
        {
            int b = i * 4;
            var jv = j[i];
            var wv = w[i];
            jointIdx[b + 0] = (int)jv.X; jointIdx[b + 1] = (int)jv.Y;
            jointIdx[b + 2] = (int)jv.Z; jointIdx[b + 3] = (int)jv.W;

            // Normalise weights so they sum to 1 (defensive).
            float sum = wv.X + wv.Y + wv.Z + wv.W;
            if (sum > 1e-6f) wv /= sum;
            weights[b + 0] = wv.X; weights[b + 1] = wv.Y;
            weights[b + 2] = wv.Z; weights[b + 3] = wv.W;
        }
    }

    private static MorphTarget[] ReadMorphTargets(MeshPrimitive prim, int vertexCount)
    {
        int count = prim.MorphTargetsCount;
        if (count == 0) return Array.Empty<MorphTarget>();

        var targets = new MorphTarget[count];
        for (int k = 0; k < count; k++)
        {
            var accessors = prim.GetMorphTargetAccessors(k);
            var posDeltas = new Vector3[vertexCount];
            if (accessors.TryGetValue("POSITION", out var pAcc))
            {
                var src = pAcc.AsVector3Array();
                for (int i = 0; i < vertexCount && i < src.Count; i++) posDeltas[i] = src[i];
            }

            Vector3[]? nrmDeltas = null;
            if (accessors.TryGetValue("NORMAL", out var nAcc))
            {
                nrmDeltas = new Vector3[vertexCount];
                var src = nAcc.AsVector3Array();
                for (int i = 0; i < vertexCount && i < src.Count; i++) nrmDeltas[i] = src[i];
            }

            targets[k] = new MorphTarget { PositionDeltas = posDeltas, NormalDeltas = nrmDeltas };
        }
        return targets;
    }

    private static string[] ReadMorphTargetNames(SharpGLTF.Schema2.Mesh mesh)
    {
        int count = mesh.Primitives.Count > 0 ? mesh.Primitives[0].MorphTargetsCount : 0;
        var names = new string[count];
        for (int i = 0; i < count; i++) names[i] = $"morph{i}";

        // glTF stores morph names in mesh.extras.targetNames (optional); UniVRM's VRM
        // 0.x exporter puts them on each primitive instead.
        if (!ReadTargetNames(mesh.Extras, names) && mesh.Primitives.Count > 0)
        {
            ReadTargetNames(mesh.Primitives[0].Extras, names);
        }
        return names;
    }

    private static bool ReadTargetNames(System.Text.Json.Nodes.JsonNode? extras, string[] names)
    {
        if (extras is not System.Text.Json.Nodes.JsonObject obj ||
            !obj.TryGetPropertyValue("targetNames", out var node) ||
            node is not System.Text.Json.Nodes.JsonArray arr)
        {
            return false;
        }
        for (int i = 0; i < names.Length && i < arr.Count; i++)
        {
            if (arr[i] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s))
            {
                names[i] = s;
            }
        }
        return true;
    }

    private static SceneMaterial BuildMaterial(
        SharpGLTF.Schema2.Material? gltfMat,
        Dictionary<int, Texture?> textureCache,
        Action<string>? warn)
    {
        if (gltfMat is null) return new SceneMaterial { Name = "default" };

        var baseColor = Vector4.One;
        Texture? tex = null;

        var channel = gltfMat.FindChannel("BaseColor");
        if (channel is { } ch)
        {
#pragma warning disable CS0618 // Parameter is obsolete but simplest for a single Vector4.
            baseColor = new Vector4(ch.Parameter.X, ch.Parameter.Y, ch.Parameter.Z, ch.Parameter.W);
#pragma warning restore CS0618
            if (ch.Texture?.PrimaryImage is { } img)
                tex = DecodeImage(img, textureCache, warn);
        }

        float? cutoff = gltfMat.Alpha == AlphaMode.MASK ? gltfMat.AlphaCutoff : null;

        // Blending only does anything to a material that can be see-through.
        bool blend = gltfMat.Alpha == AlphaMode.BLEND && (baseColor.W < 1f || tex is { HasTransparency: true });

        return new SceneMaterial
        {
            Name = gltfMat.Name ?? "material",
            BaseColorFactor = baseColor,
            BaseColorTexture = tex,
            DoubleSided = gltfMat.DoubleSided,
            AlphaCutoff = cutoff,
            Blend = blend,
        };
    }

    // Decodes a texture into plain RGBA bytes. PNG and baseline JPEG are read; a
    // progressive JPEG, WebP or KTX2 texture, or one that won't decode, leaves the
    // material its base colour.
    private static Texture? DecodeImage(SharpGLTF.Schema2.Image gltfImage, Dictionary<int, Texture?> cache, Action<string>? warn)
    {
        int key = gltfImage.LogicalIndex;
        if (cache.TryGetValue(key, out var cached)) return cached;

        Texture? decoded = null;
        var bytes = gltfImage.Content.Content;
        string name = gltfImage.Name ?? $"image {key}";
        if (bytes.IsEmpty)
        {
            warn?.Invoke($"Texture {name} has no data; drawing its material untextured.");
        }
        else if (!PngDecoder.IsPng(bytes.Span) && !JpegDecoder.IsJpeg(bytes.Span))
        {
            warn?.Invoke($"Texture {name} isn't a PNG or JPEG ({gltfImage.Content.MimeType}); drawing its material untextured.");
        }
        else
        {
            try
            {
                decoded = PngDecoder.IsPng(bytes.Span) ? PngDecoder.Decode(bytes.Span) : JpegDecoder.Decode(bytes.Span);
            }
            catch (InvalidDataException excp)
            {
                warn?.Invoke($"Texture {name} failed to decode ({excp.Message}); drawing its material untextured.");
            }
        }

        cache[key] = decoded;
        return decoded;
    }
}
