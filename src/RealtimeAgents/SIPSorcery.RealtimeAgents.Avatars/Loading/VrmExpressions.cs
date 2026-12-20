//-----------------------------------------------------------------------------
// Filename: VrmExpressions.cs
//
// Description: Reads a VRM model's expressions (VRM 0.x blendshape groups or
// VRM 1.0 expressions): which morph targets each one moves, and how far.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Text.Json;
using SIPSorcery.RealtimeAgents.Avatars.Scene;

namespace SIPSorcery.RealtimeAgents.Avatars.Loading;

/// <summary>
/// Parses the expressions of a VRM 1.0 model (<c>VRMC_vrm.expressions</c>, binds by
/// node) or a VRM 0.x one (<c>VRM.blendShapeMaster.blendShapeGroups</c>, binds by
/// mesh, weights out of 100). A 0.x preset takes its 1.0 name (<c>a</c> becomes
/// <c>aa</c>, <c>joy</c> <c>happy</c>, and so on), so either version is driven by the
/// same names. Material binds aren't read: only morph targets move.
/// </summary>
internal static class VrmExpressions
{
    // VRM 0.x preset names to their VRM 1.0 names.
    private static readonly Dictionary<string, string> Vrm0Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = "aa",
        ["i"] = "ih",
        ["u"] = "ou",
        ["e"] = "ee",
        ["o"] = "oh",
        ["blink"] = "blink",
        ["blink_l"] = "blinkLeft",
        ["blink_r"] = "blinkRight",
        ["joy"] = "happy",
        ["angry"] = "angry",
        ["sorrow"] = "sad",
        ["fun"] = "relaxed",
        ["lookup"] = "lookUp",
        ["lookdown"] = "lookDown",
        ["lookleft"] = "lookLeft",
        ["lookright"] = "lookRight",
        ["neutral"] = "neutral",
    };

    /// <summary>
    /// The expressions by name (case-insensitive), with each bind resolved to an index
    /// into <paramref name="meshes"/>. Empty for a plain glTF. A bind to a mesh, node
    /// or morph the model doesn't have is dropped.
    /// </summary>
    public static Dictionary<string, Expression> Parse(JsonElement root, IReadOnlyList<SkinnedMesh> meshes)
    {
        var expressions = new Dictionary<string, Expression>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("extensions", out var ext) || ext.ValueKind != JsonValueKind.Object)
        {
            return expressions;
        }

        if (ext.TryGetProperty("VRMC_vrm", out var vrm1) && vrm1.ValueKind == JsonValueKind.Object)
        {
            if (vrm1.TryGetProperty("expressions", out var all) && all.ValueKind == JsonValueKind.Object)
            {
                // Presets first, so a custom expression can't take a preset's name.
                foreach (var group in new[] { "preset", "custom" })
                {
                    if (all.TryGetProperty(group, out var set) && set.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var expression in set.EnumerateObject())
                        {
                            if (!expressions.ContainsKey(expression.Name) && ParseVrm1(expression.Name, expression.Value, meshes) is { } parsed)
                            {
                                expressions[expression.Name] = parsed;
                            }
                        }
                    }
                }
            }
            return expressions;
        }

        if (ext.TryGetProperty("VRM", out var vrm0) && vrm0.ValueKind == JsonValueKind.Object &&
            vrm0.TryGetProperty("blendShapeMaster", out var master) && master.ValueKind == JsonValueKind.Object &&
            master.TryGetProperty("blendShapeGroups", out var groups) && groups.ValueKind == JsonValueKind.Array)
        {
            foreach (var group in groups.EnumerateArray())
            {
                if (ParseVrm0(group, meshes) is { } parsed && !expressions.ContainsKey(parsed.Name))
                {
                    expressions[parsed.Name] = parsed;
                }
            }
        }
        return expressions;
    }

    private static Expression? ParseVrm1(string name, JsonElement expression, IReadOnlyList<SkinnedMesh> meshes)
    {
        if (expression.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        var binds = new List<MorphBind>();
        if (expression.TryGetProperty("morphTargetBinds", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var bind in list.EnumerateArray())
            {
                if (TryInt(bind, "node", out int node) && TryInt(bind, "index", out int morph))
                {
                    float weight = TryFloat(bind, "weight", out float w) ? w : 0f;
                    for (int i = 0; i < meshes.Count; i++)
                    {
                        if (meshes[i].NodeIndex == node)
                        {
                            Add(binds, meshes, i, morph, weight);
                        }
                    }
                }
            }
        }
        return new Expression { Name = name, IsBinary = IsBinary(expression), Binds = binds.ToArray() };
    }

    private static Expression? ParseVrm0(JsonElement group, IReadOnlyList<SkinnedMesh> meshes)
    {
        if (group.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        // A preset takes its VRM 1.0 name; a custom group ("unknown") keeps its own.
        string? name = null;
        if (group.TryGetProperty("presetName", out var preset) && preset.ValueKind == JsonValueKind.String &&
            Vrm0Presets.TryGetValue(preset.GetString() ?? "", out var renamed))
        {
            name = renamed;
        }
        else if (group.TryGetProperty("name", out var own) && own.ValueKind == JsonValueKind.String)
        {
            name = own.GetString();
        }
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var binds = new List<MorphBind>();
        if (group.TryGetProperty("binds", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var bind in list.EnumerateArray())
            {
                if (TryInt(bind, "mesh", out int gltfMesh) && TryInt(bind, "index", out int morph))
                {
                    float weight = TryFloat(bind, "weight", out float w) ? w / 100f : 0f;
                    for (int i = 0; i < meshes.Count; i++)
                    {
                        if (meshes[i].GltfMeshIndex == gltfMesh)
                        {
                            Add(binds, meshes, i, morph, weight);
                        }
                    }
                }
            }
        }
        return new Expression { Name = name, IsBinary = IsBinary(group), Binds = binds.ToArray() };
    }

    private static void Add(List<MorphBind> binds, IReadOnlyList<SkinnedMesh> meshes, int mesh, int morph, float weight)
    {
        if (morph >= 0 && morph < meshes[mesh].MorphTargetNames.Length && weight > 0f)
        {
            binds.Add(new MorphBind(mesh, morph, Math.Min(weight, 1f)));
        }
    }

    private static bool IsBinary(JsonElement element) =>
        element.TryGetProperty("isBinary", out var binary) && binary.ValueKind == JsonValueKind.True;

    private static bool TryInt(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out value);
    }

    private static bool TryFloat(JsonElement element, string name, out float value)
    {
        value = 0f;
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number && property.TryGetDouble(out double d) && double.IsFinite(d))
        {
            value = (float)d;
            return true;
        }
        return false;
    }
}
