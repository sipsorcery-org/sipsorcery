//-----------------------------------------------------------------------------
// Filename: VisemeMapper.cs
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
using SIPSorcery.RealtimeAgents.Avatars.Animation;
using SIPSorcery.RealtimeAgents.Avatars.Scene;

namespace SIPSorcery.RealtimeAgents.Avatars.LipSync;

/// <summary>
/// Resolves the five abstract visemes to what moves the mouth on a given model: a
/// VRM model's <c>aa</c>, <c>ih</c>, <c>ou</c>, <c>ee</c> and <c>oh</c> expressions
/// where it has them, else morph targets found by name, so lip-sync works across
/// models that name their mouth blendshapes differently (lip_a, A, Fcl_MTH_A,
/// vrc.v_aa, …).
/// </summary>
internal sealed class VisemeMapper
{
    // The VRM 1.0 expression for each viseme (a VRM 0.x preset is loaded under the same name).
    private static readonly Dictionary<Viseme, string> Expressions = new()
    {
        [Viseme.Aa] = "aa",
        [Viseme.Ih] = "ih",
        [Viseme.Ou] = "ou",
        [Viseme.Ee] = "ee",
        [Viseme.Oh] = "oh",
    };

    // Candidate morph names per viseme, highest priority first. Matched case-insensitively by equality.
    private static readonly Dictionary<Viseme, string[]> Candidates = new()
    {
        [Viseme.Aa] = new[] { "aa", "a", "lip_a", "mouth_a", "fcl_mth_a", "vrc.v_aa" },
        [Viseme.Ih] = new[] { "ih", "i", "lip_i", "mouth_i", "fcl_mth_i", "vrc.v_ih" },
        [Viseme.Ou] = new[] { "ou", "u", "lip_u", "mouth_u", "fcl_mth_u", "vrc.v_ou" },
        [Viseme.Ee] = new[] { "ee", "e", "lip_e", "mouth_e", "fcl_mth_e", "vrc.v_ee" },
        [Viseme.Oh] = new[] { "oh", "o", "lip_o", "mouth_o", "fcl_mth_o", "vrc.v_oh" },
    };

    private readonly Dictionary<Viseme, string> _resolved = new();
    private readonly Dictionary<Viseme, string> _expressions = new();

    public VisemeMapper(SkinnedModel model)
    {
        // A VRM's own expressions say which morphs make each vowel; use them when they
        // move anything.
        foreach (var (viseme, name) in Expressions)
        {
            if (model.Expressions.TryGetValue(name, out var expression) && expression.Binds.Length > 0)
            {
                _expressions[viseme] = expression.Name;
                _resolved[viseme] = expression.Name;
            }
        }
        if (_expressions.Count > 0)
        {
            DrivenMorphs = _expressions.Values.SelectMany(e => model.Expressions[e].Binds).Select(b => (b.Mesh, b.Morph)).Distinct().ToArray();
            return;
        }

        var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in model.Meshes)
            foreach (var name in mesh.MorphTargetNames)
                available.Add(name);

        foreach (var (viseme, cands) in Candidates)
            foreach (var c in cands)
                if (available.Contains(c) && FindActualName(model, c) is { } actual)
                {
                    _resolved[viseme] = actual;
                    break;
                }
        DrivenMorphs = MorphsNamed(model, _resolved.Values);
    }

    /// <summary>Visemes that were successfully mapped on this model, to an expression or a morph target.</summary>
    public IReadOnlyDictionary<Viseme, string> Resolved => _resolved;

    /// <summary>True if the visemes drive the model's VRM expressions, false if morph targets found by name.</summary>
    public bool UsesExpressions => _expressions.Count > 0;

    /// <summary>The morph targets the visemes move, as (mesh index, morph index).</summary>
    public IReadOnlyList<(int Mesh, int Morph)> DrivenMorphs { get; }

    public bool IsUsable => _resolved.Count > 0;

    /// <summary>Writes viseme weights into a pose, as expression or morph-target weights.</summary>
    public void Apply(Pose pose, in VisemeWeights w)
    {
        var weights = UsesExpressions ? pose.ExpressionWeights : pose.MorphWeights;
        foreach (var (viseme, name) in _resolved)
            weights[name] = w[viseme];
    }

    /// <summary>Every (mesh index, morph index) whose morph target has one of the names.</summary>
    internal static (int Mesh, int Morph)[] MorphsNamed(SkinnedModel model, IEnumerable<string> names)
    {
        var wanted = new HashSet<string>(names, StringComparer.Ordinal);
        var found = new List<(int, int)>();
        for (int m = 0; m < model.Meshes.Count; m++)
            for (int i = 0; i < model.Meshes[m].MorphTargetNames.Length; i++)
                if (wanted.Contains(model.Meshes[m].MorphTargetNames[i]))
                    found.Add((m, i));
        return found.ToArray();
    }

    // Recovers the original-cased morph name (pose lookups are Ordinal, so case must match the model's).
    private static string? FindActualName(SkinnedModel model, string candidate)
    {
        foreach (var mesh in model.Meshes)
            foreach (var name in mesh.MorphTargetNames)
                if (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase))
                    return name;
        return null;
    }
}
