using System;
using System.Collections.Immutable;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Rendering;

namespace Sculta.Primitives.Topology;

/// <summary>
/// Immutable double-precision polyhedral B-Rep mesh, safe for O(1) Copy-on-Write
/// sharing across scene snapshots and concurrent read operations.
/// </summary>
public sealed class PolyMesh
{
    /// <summary>
    /// Default auto-smooth dihedral threshold in degrees: keeps 45/60/90-degree
    /// hard edges crisp while smoothing curved primitives.
    /// </summary>
    public const double DefaultSmoothAngleDeg = 35.0;

    public static PolyMesh Empty { get; } = new(
        ImmutableArray<Vec3>.Empty,
        ImmutableArray<Face>.Empty,
        ImmutableArray<MaterialDescriptor>.Empty,
        DefaultSmoothAngleDeg,
        weightedNormals: true,
        nextLineage: 1);

    internal PolyMesh(
        ImmutableArray<Vec3> vertices,
        ImmutableArray<Face> faces,
        ImmutableArray<MaterialDescriptor> materials,
        double? smoothAngleDeg,
        bool weightedNormals,
        ulong nextLineage,
        MeshCertificate? certificate = null,
        bool booleanApproximate = false,
        MeshRenderMeta? renderMeta = null,
        ImmutableArray<AnalyticSurface> surfaces = default)
    {
        Vertices = vertices.IsDefault ? ImmutableArray<Vec3>.Empty : vertices;
        Faces = faces.IsDefault ? ImmutableArray<Face>.Empty : faces;
        Materials = materials.IsDefault ? ImmutableArray<MaterialDescriptor>.Empty : materials;
        SmoothAngleDeg = smoothAngleDeg;
        WeightedNormals = weightedNormals;
        NextLineage = nextLineage < 1 ? 1 : nextLineage;
        Bounds = Aabb.FromPoints(Vertices.AsSpan());
        _fingerprint = null;
        _certificate = certificate;
        BooleanApproximate = booleanApproximate;
        RenderMeta = renderMeta ?? MeshRenderMeta.Empty;
        Surfaces = surfaces.IsDefault ? ImmutableArray<AnalyticSurface>.Empty : surfaces;
    }

    /// <summary>True when the Boolean that produced this mesh shifted its tool.</summary>
    public bool BooleanApproximate { get; }

    /// <summary>Immutable tangent, pivot and decal directives for exporters.</summary>
    public MeshRenderMeta RenderMeta { get; }

    /// <summary>Optional exact analytic surfaces referenced by <see cref="Face.Surface"/>.</summary>
    public ImmutableArray<AnalyticSurface> Surfaces { get; }

    /// <summary>O(1) immutable update: shares all buffers and bounds, only flips the flag.</summary>
    internal PolyMesh WithBooleanApproximate() => new(
        Vertices, Faces, Materials, SmoothAngleDeg, WeightedNormals, NextLineage,
        Certificate, true, Bounds, reuseBounds: true, renderMeta: RenderMeta, surfaces: Surfaces);

    internal PolyMesh WithRenderMeta(MeshRenderMeta meta) => new(
        Vertices, Faces, Materials, SmoothAngleDeg, WeightedNormals, NextLineage,
        Certificate, BooleanApproximate, Bounds, reuseBounds: true, renderMeta: meta, surfaces: Surfaces);

    internal PolyMesh(
        ImmutableArray<Vec3> vertices,
        ImmutableArray<Face> faces,
        ImmutableArray<MaterialDescriptor> materials,
        double? smoothAngleDeg,
        bool weightedNormals,
        ulong nextLineage,
        MeshCertificate? certificate,
        bool booleanApproximate,
        Aabb bounds,
        bool reuseBounds,
        MeshRenderMeta? renderMeta = null,
        ImmutableArray<AnalyticSurface> surfaces = default)
    {
        Vertices = vertices;
        Faces = faces;
        Materials = materials;
        SmoothAngleDeg = smoothAngleDeg;
        WeightedNormals = weightedNormals;
        NextLineage = nextLineage;
        Bounds = reuseBounds ? bounds : Aabb.FromPoints(Vertices.AsSpan());
        BooleanApproximate = booleanApproximate;
        _certificate = certificate;
        _fingerprint = null;
        RenderMeta = renderMeta ?? MeshRenderMeta.Empty;
        Surfaces = surfaces.IsDefault ? ImmutableArray<AnalyticSurface>.Empty : surfaces;
    }

    public ImmutableArray<Vec3> Vertices { get; }
    public ImmutableArray<Face> Faces { get; }
    public ImmutableArray<MaterialDescriptor> Materials { get; }
    public double? SmoothAngleDeg { get; }
    public bool WeightedNormals { get; }
    public ulong NextLineage { get; }

    /// <summary>Bounds computed once at freeze time; reads are lock-free.</summary>
    public Aabb Bounds { get; }

    private ulong? _fingerprint;
    private readonly MeshCertificate? _certificate;

    /// <summary>
    /// Deterministic hash of vertex positions and face vertex indices, computed
    /// on first use. A benign race may compute it twice; both results are equal.
    /// </summary>
    public ulong GeometryFingerprint => _fingerprint ??= ComputeGeometryFingerprint();

    /// <summary>Valid proof cache, or null when unknown/stale.</summary>
    public MeshCertificate? Certificate =>
        _certificate is { } c && c.Fingerprint == GeometryFingerprint ? c : null;

    public bool SelfIntersectionCertified => Certificate is { SelfIntersectionFree: true };

    public bool ManifoldCertified => Certificate is { Manifold: true };

    /// <summary>Returns a new immutable mesh carrying the given proof for this geometry.</summary>
    public PolyMesh WithCertificates(bool selfIntersectionFree, bool manifold)
    {
        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(this);
        builder.Certificate = new MeshCertificate(GeometryFingerprint, selfIntersectionFree, manifold);
        return builder.Build();
    }

    public bool IsEmpty => Vertices.IsEmpty || Faces.IsEmpty;

    private ulong ComputeGeometryFingerprint()
    {
        // Two-lane multiply/rotate hash, mirroring the upstream GeomHasher.
        static ulong Rotl(ulong x, int n) => (x << n) | (x >> (64 - n));
        static (ulong, ulong) Mix(ulong laneA, ulong laneB, ulong value) => (
            (laneA ^ value) * 0x9E3779B97F4A7C15ul,
            (laneB ^ Rotl(value, 31)) * 0xC2B24AE327D4EB4Ful);

        ulong a = 0x243F6A8885A308D3ul;
        ulong b = 0x13198A2E03707344ul;

        (a, b) = Mix(a, b, (ulong)Vertices.Length);
        for (int i = 0; i < Vertices.Length; i++)
        {
            (a, b) = Mix(a, b, BitConverter.DoubleToUInt64Bits(Vertices[i].X));
            (a, b) = Mix(a, b, BitConverter.DoubleToUInt64Bits(Vertices[i].Y));
            (a, b) = Mix(a, b, BitConverter.DoubleToUInt64Bits(Vertices[i].Z));
        }

        (a, b) = Mix(a, b, (ulong)Faces.Length);
        for (int i = 0; i < Faces.Length; i++)
        {
            ImmutableArray<int> indices = Faces[i].VertexIndices;
            (a, b) = Mix(a, b, (ulong)indices.Length);
            for (int k = 0; k < indices.Length; k++)
            {
                (a, b) = Mix(a, b, unchecked((ulong)indices[k]));
            }
        }

        return a ^ Rotl(b, 17);
    }

    public Vec3 ComputeFaceNormal(int faceIndex)
    {
        ImmutableArray<int> verts = Faces[faceIndex].VertexIndices;
        if (verts.Length < 3)
        {
            return Vec3.Zero;
        }

        // Newell's method: robust for non-planar n-gons and collinear slivers.
        double nx = 0.0;
        double ny = 0.0;
        double nz = 0.0;
        for (int i = 0; i < verts.Length; i++)
        {
            Vec3 curr = Vertices[verts[i]];
            Vec3 next = Vertices[verts[(i + 1) % verts.Length]];
            nx += (curr.Y - next.Y) * (curr.Z + next.Z);
            ny += (curr.Z - next.Z) * (curr.X + next.X);
            nz += (curr.X - next.X) * (curr.Y + next.Y);
        }

        return new Vec3(nx, ny, nz).Normalized();
    }

    public Vec3 ComputeFaceCentroid(int faceIndex)
    {
        ImmutableArray<int> verts = Faces[faceIndex].VertexIndices;
        if (verts.IsEmpty)
        {
            return Vec3.Zero;
        }

        Vec3 sum = Vec3.Zero;
        for (int i = 0; i < verts.Length; i++)
        {
            sum += Vertices[verts[i]];
        }

        return sum / verts.Length;
    }

    /// <summary>Area of an n-gon via the magnitude of its vector-area sum.</summary>
    public double ComputeFaceArea(int faceIndex)
    {
        ImmutableArray<int> verts = Faces[faceIndex].VertexIndices;
        if (verts.Length < 3)
        {
            return 0.0;
        }

        Vec3 origin = Vertices[verts[0]];
        Vec3 areaVector = Vec3.Zero;
        for (int i = 1; i < verts.Length - 1; i++)
        {
            Vec3 edge1 = Vertices[verts[i]] - origin;
            Vec3 edge2 = Vertices[verts[i + 1]] - origin;
            areaVector += edge1.Cross(edge2);
        }

        return 0.5 * areaVector.Length;
    }

    /// <summary>Fan triangulation indices for a face, matching kernel area/volume accumulation.</summary>
    public (int A, int B, int C)[] TriangulateFace(int faceIndex)
    {
        ImmutableArray<int> verts = Faces[faceIndex].VertexIndices;
        if (verts.Length < 3)
        {
            return [];
        }

        var triangles = new (int A, int B, int C)[verts.Length - 2];
        for (int i = 1; i < verts.Length - 1; i++)
        {
            triangles[i - 1] = (verts[0], verts[i], verts[i + 1]);
        }

        return triangles;
    }

    public PolyMesh Transform(Transform3D transform)
    {
        if (IsEmpty)
        {
            return this;
        }

        PolyMeshBuilder builder = PolyMeshBuilder.FromTemplate(this);
        bool hasSurfaces = !Surfaces.IsDefaultOrEmpty;
        int[]? surfaceRemap = null;
        if (hasSurfaces)
        {
            builder.ClearSurfaces();
            surfaceRemap = new int[Surfaces.Length];
            for (int s = 0; s < Surfaces.Length; s++)
            {
                AnalyticSurface? transformed = Surfaces[s].Transformed(in transform);
                surfaceRemap[s] = transformed is not null ? (int)builder.AddSurface(transformed) : -1;
            }
        }

        for (int i = 0; i < Vertices.Length; i++)
        {
            builder.AddVertex(transform.TransformPoint(Vertices[i]));
        }

        bool flip = transform.FlipsOrientation;
        for (int i = 0; i < Faces.Length; i++)
        {
            Face face = Faces[i];
            SurfaceRef? remappedSurf = null;
            if (face.Surface is SurfaceRef sr && surfaceRemap is not null && sr.Id < surfaceRemap.Length)
            {
                int mapped = surfaceRemap[sr.Id];
                if (mapped >= 0)
                {
                    remappedSurf = new SurfaceRef((uint)mapped, sr.SameSense);
                }
            }

            if (!flip)
            {
                builder.AddRawFace(face.Surface == remappedSurf ? face : face with { Surface = remappedSurf });
                continue;
            }

            var reversed = ImmutableArray.CreateBuilder<int>(face.VertexCount);
            for (int k = face.VertexCount - 1; k >= 0; k--)
            {
                reversed.Add(face.VertexIndices[k]);
            }

            ImmutableArray<UvCoord> uvs = face.Uvs;
            if (face.HasUvs)
            {
                var reversedUvs = ImmutableArray.CreateBuilder<UvCoord>(uvs.Length);
                for (int k = uvs.Length - 1; k >= 0; k--)
                {
                    reversedUvs.Add(uvs[k]);
                }

                uvs = reversedUvs.MoveToImmutable();
            }

            builder.AddRawFace(face with { VertexIndices = reversed.MoveToImmutable(), Uvs = uvs, Surface = remappedSurf });
        }

        return builder.Build();
    }

    public PolyMesh Translate(Vec3 offset) => Transform(Transform3D.FromTranslation(offset));

    public PolyMeshBuilder ToBuilder() => PolyMeshBuilder.FromMesh(this);
}
