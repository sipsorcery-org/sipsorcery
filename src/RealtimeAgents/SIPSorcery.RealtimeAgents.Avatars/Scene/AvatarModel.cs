//-----------------------------------------------------------------------------
// Filename: AvatarModel.cs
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
using SIPSorcery.RealtimeAgents.Avatars.Rendering;

namespace SIPSorcery.RealtimeAgents.Avatars.Scene;

/// <summary>
/// A renderer-agnostic representation of a loaded avatar. Geometry is already
/// baked into model space (bind pose) for Phase 1; skinning is layered on later.
/// </summary>
internal sealed class AvatarModel
{
    public List<Mesh> Meshes { get; } = new();

    /// <summary>Axis-aligned bounds of all geometry, used for auto-framing the camera.</summary>
    public Vector3 BoundsMin { get; set; } = new(float.MaxValue);
    public Vector3 BoundsMax { get; set; } = new(float.MinValue);

    public Vector3 BoundsCenter => (BoundsMin + BoundsMax) * 0.5f;
    public Vector3 BoundsSize => BoundsMax - BoundsMin;

    public void GrowBounds(Vector3 p)
    {
        BoundsMin = Vector3.Min(BoundsMin, p);
        BoundsMax = Vector3.Max(BoundsMax, p);
    }
}

internal sealed class Mesh
{
    public string Name { get; init; } = "";
    public List<Primitive> Primitives { get; } = new();
}

/// <summary>A single draw-call worth of triangles sharing one material.</summary>
internal sealed class Primitive
{
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }
    public Vector2[]? TexCoords { get; init; }
    public required int[] Indices { get; init; }
    public required Material Material { get; init; }
}

internal sealed class Material
{
    public string Name { get; init; } = "";
    public Vector4 BaseColorFactor { get; init; } = Vector4.One;
    public Texture? BaseColorTexture { get; init; }
    public bool DoubleSided { get; init; }
    /// <summary>Alpha cutoff for MASK mode; null for an opaque or blended material.</summary>
    public float? AlphaCutoff { get; init; }
    /// <summary>BLEND mode: drawn over what's behind it by its alpha, after everything opaque.</summary>
    public bool Blend { get; init; }
}
