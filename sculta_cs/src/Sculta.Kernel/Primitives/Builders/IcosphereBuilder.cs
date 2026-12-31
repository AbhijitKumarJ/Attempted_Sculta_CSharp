using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

/// <summary>
/// Deterministic subdivided icosahedron. Each subdivision level splits every
/// triangle into four and projects the new edge midpoints back onto the sphere,
/// giving exactly 20 * 4^n triangular faces. Mirrors the upstream
/// <c>make_icosphere</c>: invalid radii yield an empty mesh and out-of-range
/// levels are clamped; the language layer is responsible for rejecting them.
/// </summary>
internal static class IcosphereBuilder
{
    internal const int MaxSubdivisions = 5;

    private static readonly double s_golden = 0.5 * (1.0 + System.Math.Sqrt(5.0));

    // Canonical outward-oriented icosahedron: permutations of (0, +/-1, +/-phi).
    private static readonly Vec3[] s_baseVertices =
    [
        new(-1.0, s_golden, 0.0),
        new(1.0, s_golden, 0.0),
        new(-1.0, -s_golden, 0.0),
        new(1.0, -s_golden, 0.0),
        new(0.0, -1.0, s_golden),
        new(0.0, 1.0, s_golden),
        new(0.0, -1.0, -s_golden),
        new(0.0, 1.0, -s_golden),
        new(s_golden, 0.0, -1.0),
        new(s_golden, 0.0, 1.0),
        new(-s_golden, 0.0, -1.0),
        new(-s_golden, 0.0, 1.0),
    ];

    private static readonly int[] s_baseFaces =
    [
        0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11,
        1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
        3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9,
        4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1,
    ];

    public static PolyMesh Build(double radius, int subdivisions, uint opId)
    {
        if (!double.IsFinite(radius) || radius <= 1e-9)
        {
            return PolyMesh.Empty;
        }

        int subdiv = System.Math.Clamp(subdivisions, 0, MaxSubdivisions);

        var vertices = new List<Vec3>(s_baseVertices.Length);
        for (int i = 0; i < s_baseVertices.Length; i++)
        {
            vertices.Add(s_baseVertices[i].Normalized() * radius);
        }

        var faces = new List<int[]>(20);
        for (int i = 0; i < s_baseFaces.Length; i += 3)
        {
            faces.Add([s_baseFaces[i], s_baseFaces[i + 1], s_baseFaces[i + 2]]);
        }

        Span<int> mid = stackalloc int[3];
        for (int level = 0; level < subdiv; level++)
        {
            var mids = new Dictionary<long, int>();
            var next = new List<int[]>(faces.Count * 4);
            for (int f = 0; f < faces.Count; f++)
            {
                int[] tri = faces[f];
                for (int k = 0; k < 3; k++)
                {
                    int a = tri[k];
                    int b = tri[(k + 1) % 3];
                    mid[k] = Midpoint(vertices, mids, a, b, radius);
                }

                next.Add([tri[0], mid[0], mid[2]]);
                next.Add([tri[1], mid[1], mid[0]]);
                next.Add([tri[2], mid[2], mid[1]]);
                next.Add([mid[0], mid[1], mid[2]]);
            }

            faces = next;
        }

        var builder = new PolyMeshBuilder(
            vertexCapacity: vertices.Count,
            faceCapacity: faces.Count);

        for (int i = 0; i < vertices.Count; i++)
        {
            builder.AddVertex(vertices[i]);
        }

        for (int f = 0; f < faces.Count; f++)
        {
            builder.AddFace(faces[f], opId, "surface");
        }

        PolyMesh mesh = MeshWinding.EnsureOutward(builder.Build());
        return mesh.Faces.Length >= 64 ? mesh.WithCertificates(true, true) : mesh;
    }

    private static int Midpoint(
        List<Vec3> vertices,
        Dictionary<long, int> mids,
        int a,
        int b,
        double radius)
    {
        int lo = System.Math.Min(a, b);
        int hi = System.Math.Max(a, b);
        long key = ((long)lo << 32) | (uint)hi;
        if (mids.TryGetValue(key, out int existing))
        {
            return existing;
        }

        Vec3 next = (vertices[a] + vertices[b]).Normalized() * radius;
        int index = vertices.Count;
        vertices.Add(next);
        mids.Add(key, index);
        return index;
    }
}
