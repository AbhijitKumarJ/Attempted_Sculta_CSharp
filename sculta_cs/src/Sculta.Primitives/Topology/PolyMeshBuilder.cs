using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Rendering;

namespace Sculta.Primitives.Topology;

/// <summary>
/// Controlled mutable builder that produces frozen, thread-safe <see cref="PolyMesh"/>
/// instances. A builder may be reused after <see cref="Build"/>; built meshes never
/// observe later mutations.
/// </summary>
public sealed class PolyMeshBuilder
{
    private readonly List<Vec3> _vertices;
    private readonly List<Face> _faces;
    private readonly List<MaterialDescriptor> _materials;
    private readonly List<AnalyticSurface> _surfaces;
    private ulong _nextLineage;

    public PolyMeshBuilder(int vertexCapacity = 0, int faceCapacity = 0)
    {
        _vertices = vertexCapacity > 0 ? new List<Vec3>(vertexCapacity) : [];
        _faces = faceCapacity > 0 ? new List<Face>(faceCapacity) : [];
        _materials = [];
        _surfaces = [];
        _nextLineage = 1;
    }

    public double? SmoothAngleDeg { get; set; } = PolyMesh.DefaultSmoothAngleDeg;
    public bool WeightedNormals { get; set; } = true;

    /// <summary>Tangent, pivot and decal directives carried into the frozen mesh.</summary>
    public MeshRenderMeta RenderMeta { get; set; } = MeshRenderMeta.Empty;

    /// <summary>Optional proof carried into the frozen mesh (invalidated by any geometry change).</summary>
    internal MeshCertificate? Certificate { get; set; }

    public int VertexCount => _vertices.Count;
    public int FaceCount => _faces.Count;
    public int MaterialCount => _materials.Count;
    public int SurfaceCount => _surfaces.Count;
    public ulong NextLineage => _nextLineage;

    public uint AddSurface(AnalyticSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        uint id = (uint)_surfaces.Count;
        _surfaces.Add(surface);
        return id;
    }

    public void ClearSurfaces() => _surfaces.Clear();

    public void SetFaceSurface(int faceIndex, SurfaceRef? surface)
    {
        if ((uint)faceIndex >= (uint)_faces.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(faceIndex), faceIndex, "Face index out of bounds.");
        }

        _faces[faceIndex] = _faces[faceIndex] with { Surface = surface };
    }

    public int AddVertex(Vec3 vertex)
    {
        int index = _vertices.Count;
        _vertices.Add(vertex);
        return index;
    }

    public ushort AddMaterial(MaterialDescriptor material)
    {
        ArgumentNullException.ThrowIfNull(material);
        if (_materials.Count >= ushort.MaxValue)
        {
            throw new InvalidOperationException("Material palette capacity exceeded.");
        }

        ushort id = (ushort)_materials.Count;
        _materials.Add(material);
        return id;
    }

    public LineageId AddFace(
        ReadOnlySpan<int> vertexIndices,
        uint opId,
        string? tag = null,
        ushort materialId = 0,
        LineageId? explicitLineage = null,
        ImmutableArray<UvCoord> uvs = default,
        ImmutableArray<ColorRgba> colors = default)
    {
        if (vertexIndices.Length < 3)
        {
            throw new ArgumentException("A polyhedral face requires at least 3 vertices.", nameof(vertexIndices));
        }

        if (!uvs.IsDefaultOrEmpty && uvs.Length != vertexIndices.Length)
        {
            throw new ArgumentException(
                "Per-corner UV count must match the face vertex count.", nameof(uvs));
        }

        if (!colors.IsDefaultOrEmpty && colors.Length != vertexIndices.Length)
        {
            throw new ArgumentException(
                "Per-corner colour count must match the face vertex count.", nameof(colors));
        }

        var indices = ImmutableArray.CreateBuilder<int>(vertexIndices.Length);
        for (int i = 0; i < vertexIndices.Length; i++)
        {
            int vi = vertexIndices[i];
            if ((uint)vi >= (uint)_vertices.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(vertexIndices), vi, "Vertex index out of bounds.");
            }

            indices.Add(vi);
        }

        LineageId lineage = AllocateLineage(explicitLineage);
        ImmutableArray<string> tags = string.IsNullOrEmpty(tag)
            ? ImmutableArray<string>.Empty
            : [tag];

        _faces.Add(new Face(indices.MoveToImmutable(), lineage, opId, materialId, tags, uvs, colors));
        return lineage;
    }

    /// <summary>
    /// Reassigns the material palette index of an already-added face. Used by
    /// post-processors that clone a mesh through <see cref="FromMesh"/>.
    /// </summary>
    public void SetFaceMaterial(int faceIndex, ushort materialId)
    {
        if ((uint)faceIndex >= (uint)_faces.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(faceIndex), faceIndex, "Face index out of bounds.");
        }

        _faces[faceIndex] = _faces[faceIndex] with { MaterialId = materialId };
    }

    /// <summary>Sets per-corner display colours of an already-added face.</summary>
    public void SetFaceColors(int faceIndex, ImmutableArray<ColorRgba> colors)
    {
        if ((uint)faceIndex >= (uint)_faces.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(faceIndex), faceIndex, "Face index out of bounds.");
        }

        int expected = _faces[faceIndex].VertexCount;
        if (!colors.IsDefaultOrEmpty && colors.Length != expected)
        {
            throw new ArgumentException(
                "Per-corner colour count must match the face vertex count.", nameof(colors));
        }

        _faces[faceIndex] = _faces[faceIndex] with { Colors = colors };
    }

    public LineageId AddFaceWithTags(
        ImmutableArray<int> vertexIndices,
        uint opId,
        ImmutableArray<string> tags,
        ushort materialId = 0,
        LineageId? explicitLineage = null)
    {
        if (vertexIndices.IsDefault || vertexIndices.Length < 3)
        {
            throw new ArgumentException("A polyhedral face requires at least 3 vertices.", nameof(vertexIndices));
        }

        for (int i = 0; i < vertexIndices.Length; i++)
        {
            if ((uint)vertexIndices[i] >= (uint)_vertices.Count)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(vertexIndices), vertexIndices[i], "Vertex index out of bounds.");
            }
        }

        LineageId lineage = AllocateLineage(explicitLineage);
        _faces.Add(new Face(vertexIndices, lineage, opId, materialId, NormalizeTags(tags)));
        return lineage;
    }

    internal void AddRawFace(Face face)
    {
        if (face.Lineage.Value >= _nextLineage)
        {
            _nextLineage = face.Lineage.Value + 1;
        }

        _faces.Add(face);
    }

    /// <summary>
    /// Reverses the winding of every face while preserving lineage and metadata.
    /// Used by generators to normalize outward orientation without rebuilding.
    /// </summary>
    internal void ReverseAllFaces()
    {
        for (int f = 0; f < _faces.Count; f++)
        {
            Face face = _faces[f];
            ImmutableArray<int> indices = face.VertexIndices;
            if (indices.Length < 2)
            {
                continue;
            }

            var reversed = ImmutableArray.CreateBuilder<int>(indices.Length);
            for (int i = indices.Length - 1; i >= 0; i--)
            {
                reversed.Add(indices[i]);
            }

            _faces[f] = face with { VertexIndices = reversed.MoveToImmutable() };
        }
    }

    public PolyMesh Build()
    {
        var vertices = ImmutableArray.CreateBuilder<Vec3>(_vertices.Count);
        for (int i = 0; i < _vertices.Count; i++)
        {
            vertices.Add(_vertices[i]);
        }

        var faces = ImmutableArray.CreateBuilder<Face>(_faces.Count);
        for (int i = 0; i < _faces.Count; i++)
        {
            faces.Add(_faces[i]);
        }

        var materials = ImmutableArray.CreateBuilder<MaterialDescriptor>(_materials.Count);
        for (int i = 0; i < _materials.Count; i++)
        {
            materials.Add(_materials[i]);
        }

        return new PolyMesh(
            vertices.MoveToImmutable(),
            faces.MoveToImmutable(),
            materials.MoveToImmutable(),
            SmoothAngleDeg,
            WeightedNormals,
            _nextLineage,
            Certificate,
            renderMeta: RenderMeta,
            surfaces: _surfaces.Count == 0 ? ImmutableArray<AnalyticSurface>.Empty : [.. _surfaces]);
    }

    internal static PolyMeshBuilder FromTemplate(PolyMesh source)
    {
        var builder = new PolyMeshBuilder(source.Vertices.Length, source.Faces.Length)
        {
            SmoothAngleDeg = source.SmoothAngleDeg,
            WeightedNormals = source.WeightedNormals,
            RenderMeta = source.RenderMeta,
            _nextLineage = source.NextLineage
        };
        builder._materials.AddRange(source.Materials);
        if (!source.Surfaces.IsDefaultOrEmpty)
        {
            builder._surfaces.AddRange(source.Surfaces);
        }

        return builder;
    }

    public static PolyMeshBuilder FromMesh(PolyMesh source)
    {
        ArgumentNullException.ThrowIfNull(source);
        PolyMeshBuilder builder = FromTemplate(source);
        builder._vertices.AddRange(source.Vertices);
        builder._faces.AddRange(source.Faces);
        return builder;
    }

    private LineageId AllocateLineage(LineageId? explicitLineage)
    {
        LineageId lineage = explicitLineage is { IsAssigned: true } assigned
            ? assigned
            : new LineageId(_nextLineage++);

        if (lineage.Value >= _nextLineage)
        {
            _nextLineage = lineage.Value + 1;
        }

        return lineage;
    }

    private static ImmutableArray<string> NormalizeTags(ImmutableArray<string> tags)
    {
        if (tags.IsDefaultOrEmpty)
        {
            return ImmutableArray<string>.Empty;
        }

        var result = ImmutableArray.CreateBuilder<string>(tags.Length);
        for (int i = 0; i < tags.Length; i++)
        {
            string tag = tags[i];
            if (string.IsNullOrEmpty(tag))
            {
                continue;
            }

            bool duplicate = false;
            for (int j = 0; j < result.Count; j++)
            {
                if (string.Equals(result[j], tag, StringComparison.Ordinal))
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                result.Add(tag);
            }
        }

        return result.Count == 0 ? ImmutableArray<string>.Empty : result.ToImmutable();
    }
}
