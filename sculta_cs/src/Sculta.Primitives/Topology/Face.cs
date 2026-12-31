using System;
using System.Collections.Immutable;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Materials;

namespace Sculta.Primitives.Topology;

/// <summary>
/// Immutable polygonal face. Vertex indices are ordered counter-clockwise when
/// viewed from outside the solid.
/// </summary>
public sealed record Face(
    ImmutableArray<int> VertexIndices,
    LineageId Lineage,
    uint OpId,
    ushort MaterialId,
    ImmutableArray<string> Tags,
    ImmutableArray<UvCoord> Uvs = default,
    ImmutableArray<ColorRgba> Colors = default,
    SurfaceRef? Surface = null)
{
    public int VertexCount => VertexIndices.IsDefault ? 0 : VertexIndices.Length;

    public bool HasUvs => !Uvs.IsDefaultOrEmpty && Uvs.Length == VertexCount;

    /// <summary>Per-corner display colours baked by <c>vcolor()</c>.</summary>
    public bool HasColors => !Colors.IsDefaultOrEmpty && Colors.Length == VertexCount;

    public bool HasTag(string tag)
    {
        if (Tags.IsDefaultOrEmpty)
        {
            return false;
        }

        for (int i = 0; i < Tags.Length; i++)
        {
            if (string.Equals(Tags[i], tag, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
