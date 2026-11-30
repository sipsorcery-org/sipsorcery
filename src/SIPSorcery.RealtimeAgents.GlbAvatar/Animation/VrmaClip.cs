//-----------------------------------------------------------------------------
// Filename: VrmaClip.cs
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
using SIPSorcery.RealtimeAgents.GlbAvatar.Loading;
using SharpGLTF.Schema2;
using GltfAnimation = SharpGLTF.Schema2.Animation;

namespace SIPSorcery.RealtimeAgents.GlbAvatar.Animation;

/// <summary>
/// A loaded VRM Animation (.vrma) clip. VRMA is a glTF file whose animation targets
/// a humanoid skeleton described by the <c>VRMC_vrm_animation</c> extension. This holds
/// the SharpGLTF model (used to evaluate the animation at a time) plus the humanoid
/// bone → source-node map; retargeting to a specific avatar is done by <see cref="VrmaPlayer"/>.
/// </summary>
internal sealed class VrmaClip
{
    public ModelRoot Root { get; }
    public GltfAnimation? Animation { get; }
    /// <summary>VRM humanoid bone name → source node index.</summary>
    public IReadOnlyDictionary<string, int> Bones { get; }
    public float Duration { get; }

    public VrmaClip(string path)
    {
        Root = ModelRoot.Load(path, new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.TryFix });
        Animation = Root.LogicalAnimations.Count > 0 ? Root.LogicalAnimations[0] : null;
        Bones = VrmHumanoid.Parse(path);
        Duration = Animation?.Duration ?? 0f;
    }
}
