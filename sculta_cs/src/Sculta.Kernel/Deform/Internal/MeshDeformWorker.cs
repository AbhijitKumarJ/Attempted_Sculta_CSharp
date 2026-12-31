using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Operations.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Deform.Internal;

/// <summary>
/// Watertight midpoint pre-subdivision plus arc-length bend, twist, taper,
/// parallel-transport curve warping, and trilinear FFD lattice deformation.
/// </summary>
internal static class MeshDeformWorker
{
    private const int MaxDeformTriangles = 40_000;

    public static PolyMesh DeformSimple(
        PolyMesh mesh,
        SimpleDeformMode mode,
        Axis axis,
        double angleDeg,
        double factor,
        int subdivisions,
        uint opId)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("deform: empty mesh.");
        }

        if (!double.IsFinite(angleDeg) || !double.IsFinite(factor))
        {
            throw new ArgumentOutOfRangeException(nameof(angleDeg), "deform parameters must be finite.");
        }

        int autoSteps = subdivisions > 0
            ? System.Math.Clamp(subdivisions, 2, 24)
            : mode == SimpleDeformMode.Taper
                ? 8
                : System.Math.Clamp((int)System.Math.Ceiling(System.Math.Abs(angleDeg) / 12.0), 8, 24);

        PolyMesh sub = SubdivideForDeform(mesh, axis, autoSteps, opId);
        Aabb bb = sub.Bounds;
        Vec3 c = bb.Center;
        Vec3 sz = bb.Size;

        double minT = bb.Min.Component(axis);
        double spanT = System.Math.Max(sz.Component(axis), 1e-6);

        var deformedVerts = new Vec3[sub.Vertices.Length];
        switch (mode)
        {
            case SimpleDeformMode.Twist:
            {
                double totalRad = angleDeg * (System.Math.PI / 180.0);
                for (int i = 0; i < sub.Vertices.Length; i++)
                {
                    Vec3 v = sub.Vertices[i];
                    Vec3 rel = v - c;
                    double u = ((v.Component(axis) - minT) / spanT) - 0.5;
                    (double s, double cs) = System.Math.SinCos(u * totalRad);
                    deformedVerts[i] = axis switch
                    {
                        Axis.X => new(v.X, c.Y + (rel.Y * cs) - (rel.Z * s), c.Z + (rel.Y * s) + (rel.Z * cs)),
                        Axis.Y => new(c.X + (rel.X * cs) + (rel.Z * s), v.Y, c.Z - (rel.X * s) + (rel.Z * cs)),
                        _ => new(c.X + (rel.X * cs) - (rel.Y * s), c.Y + (rel.X * s) + (rel.Y * cs), v.Z)
                    };
                }

                break;
            }

            case SimpleDeformMode.Taper:
            {
                double k = System.Math.Clamp(factor, -0.95, 4.0);
                for (int i = 0; i < sub.Vertices.Length; i++)
                {
                    Vec3 v = sub.Vertices[i];
                    Vec3 rel = v - c;
                    double u = (v.Component(axis) - minT) / spanT;
                    double sc = System.Math.Max(1.0 + (k * u), 0.05);
                    deformedVerts[i] = axis switch
                    {
                        Axis.X => new(v.X, c.Y + (rel.Y * sc), c.Z + (rel.Z * sc)),
                        Axis.Y => new(c.X + (rel.X * sc), v.Y, c.Z + (rel.Z * sc)),
                        _ => new(c.X + (rel.X * sc), c.Y + (rel.Y * sc), v.Z)
                    };
                }

                break;
            }

            case SimpleDeformMode.Bend:
            {
                double totalRad = angleDeg * (System.Math.PI / 180.0);
                if (System.Math.Abs(totalRad) <= 1e-5)
                {
                    return sub;
                }

                // Arc radius R = L / theta preserves the neutral centerline arc length.
                double radius = spanT / totalRad;
                for (int i = 0; i < sub.Vertices.Length; i++)
                {
                    Vec3 v = sub.Vertices[i];
                    Vec3 rel = v - c;
                    deformedVerts[i] = axis switch
                    {
                        // Bend along X (curving toward +Z).
                        Axis.X => BendPoint(rel.X / radius, radius - rel.Z, c.X, v.Y, c.Z + radius, Axis.X),
                        // Bend along Y (curving toward +Z).
                        Axis.Y => BendPoint(rel.Y / radius, radius - rel.Z, v.X, c.Y, c.Z + radius, Axis.Y),
                        // Bend along Z (curving toward +X).
                        _ => BendPoint(rel.Z / radius, radius - rel.X, c.X + radius, v.Y, c.Z, Axis.Z)
                    };
                }

                break;
            }

            case SimpleDeformMode.Shear:
            {
                Axis dir = axis is Axis.X or Axis.Y ? Axis.Z : Axis.X;
                for (int i = 0; i < sub.Vertices.Length; i++)
                {
                    Vec3 v = sub.Vertices[i];
                    double shift = (v.Component(axis) - minT) * factor;
                    deformedVerts[i] = v.WithComponent(dir, v.Component(dir) + shift);
                }

                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown deform mode.");
        }

        return RebuildWithVertices(sub, deformedVerts);
    }

    public static PolyMesh DeformCurve(
        PolyMesh mesh,
        ReadOnlySpan<Vec3> path,
        Axis axis,
        uint opId)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("deform_curve: empty mesh.");
        }

        if (path.Length < 2)
        {
            throw new ArgumentException("deform_curve requires at least 2 path points.", nameof(path));
        }

        if (path.Length > 256)
        {
            throw new ArgumentException("deform_curve exceeds 256 path points.", nameof(path));
        }

        for (int i = 0; i < path.Length; i++)
        {
            if (!path[i].IsFinite)
            {
                throw new ArgumentException($"deform_curve: path point {i} is not finite.", nameof(path));
            }
        }

        int steps = System.Math.Clamp(path.Length, 8, 24);
        PolyMesh sub = SubdivideForDeform(mesh, axis, steps, opId);
        Aabb bb = sub.Bounds;
        Vec3 c = bb.Center;
        Vec3 sz = bb.Size;

        double minT = bb.Min.Component(axis);
        double spanT = System.Math.Max(sz.Component(axis), 1e-6);

        // Compute arc lengths and twist-free parallel-transport frames along the path.
        int n = path.Length;
        var arcLen = new double[n];
        for (int i = 1; i < n; i++)
        {
            arcLen[i] = arcLen[i - 1] + path[i].DistanceTo(path[i - 1]);
        }

        double totalLen = arcLen[n - 1];
        if (totalLen <= 1e-9)
        {
            throw new ArgumentException("deform_curve: path has zero total length.", nameof(path));
        }

        var tangents = new Vec3[n];
        for (int i = 0; i < n; i++)
        {
            Vec3 d = i == 0
                ? path[1] - path[0]
                : i == n - 1
                    ? path[n - 1] - path[n - 2]
                    : path[i + 1] - path[i - 1];
            tangents[i] = d.Normalized();
            if (tangents[i].LengthSquared < 1e-12)
            {
                tangents[i] = i > 0 ? tangents[i - 1] : Vec3.UnitX;
            }
        }

        var normals = new Vec3[n];
        var binormals = new Vec3[n];
        Vec3 refUp = System.Math.Abs(tangents[0].Dot(Vec3.UnitZ)) < 0.9 ? Vec3.UnitZ : Vec3.UnitY;
        normals[0] = refUp.Cross(tangents[0]).Normalized();
        binormals[0] = tangents[0].Cross(normals[0]).Normalized();

        for (int i = 1; i < n; i++)
        {
            Vec3 prevT = tangents[i - 1];
            Vec3 currT = tangents[i];
            Vec3 rotAxis = prevT.Cross(currT);
            double sinA = rotAxis.Length;
            if (sinA > 1e-9)
            {
                double ang = System.Math.Atan2(sinA, System.Math.Clamp(prevT.Dot(currT), -1.0, 1.0));
                Vec3 k = rotAxis / sinA;
                (double s, double cs) = System.Math.SinCos(ang);
                Vec3 nPrev = normals[i - 1];
                normals[i] = ((nPrev * cs) + (k.Cross(nPrev) * s) + (k * (k.Dot(nPrev) * (1.0 - cs)))).Normalized();
            }
            else
            {
                normals[i] = normals[i - 1];
            }

            binormals[i] = currT.Cross(normals[i]).Normalized();
        }

        var deformedVerts = new Vec3[sub.Vertices.Length];
        for (int vi = 0; vi < sub.Vertices.Length; vi++)
        {
            Vec3 v = sub.Vertices[vi];
            Vec3 rel = v - c;
            double u = System.Math.Clamp((v.Component(axis) - minT) / spanT, 0.0, 1.0);
            double targetS = u * totalLen;

            // Binary search the path segment containing targetS.
            int lo = 0, hi = n - 2;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (arcLen[mid + 1] < targetS)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }

            double segLen = System.Math.Max(arcLen[lo + 1] - arcLen[lo], 1e-12);
            double alpha = System.Math.Clamp((targetS - arcLen[lo]) / segLen, 0.0, 1.0);

            Vec3 p = Vec3.Lerp(path[lo], path[lo + 1], alpha);
            Vec3 fn = Vec3.Lerp(normals[lo], normals[lo + 1], alpha).Normalized();
            Vec3 fb = Vec3.Lerp(binormals[lo], binormals[lo + 1], alpha).Normalized();

            (double offN, double offB) = axis switch
            {
                Axis.X => (rel.Y, rel.Z),
                Axis.Y => (rel.X, rel.Z),
                _ => (rel.X, rel.Y)
            };

            deformedVerts[vi] = p + (fn * offN) + (fb * offB);
        }

        return RebuildWithVertices(sub, deformedVerts);
    }

    public static PolyMesh DeformLattice(
        PolyMesh mesh,
        ReadOnlySpan<Vec3> corners8,
        uint opId)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("lattice: empty mesh.");
        }

        if (corners8.Length != 8)
        {
            throw new ArgumentException("lattice requires exactly 8 corner control points.", nameof(corners8));
        }

        for (int i = 0; i < 8; i++)
        {
            if (!corners8[i].IsFinite)
            {
                throw new ArgumentException($"lattice: corner {i} is not finite.", nameof(corners8));
            }
        }

        PolyMesh sub = SubdivideForDeform(mesh, Axis.Z, steps: 6, opId);
        Aabb bb = sub.Bounds;
        Vec3 sz = bb.Size;
        double sx = System.Math.Max(sz.X, 1e-6);
        double sy = System.Math.Max(sz.Y, 1e-6);
        double szL = System.Math.Max(sz.Z, 1e-6);

        Vec3 c000 = corners8[0], c100 = corners8[1], c010 = corners8[2], c110 = corners8[3];
        Vec3 c001 = corners8[4], c101 = corners8[5], c011 = corners8[6], c111 = corners8[7];

        var deformedVerts = new Vec3[sub.Vertices.Length];
        for (int i = 0; i < sub.Vertices.Length; i++)
        {
            Vec3 v = sub.Vertices[i];
            double u = System.Math.Clamp((v.X - bb.Min.X) / sx, 0.0, 1.0);
            double w = System.Math.Clamp((v.Y - bb.Min.Y) / sy, 0.0, 1.0);
            double t = System.Math.Clamp((v.Z - bb.Min.Z) / szL, 0.0, 1.0);

            Vec3 c00 = Vec3.Lerp(c000, c100, u);
            Vec3 c10 = Vec3.Lerp(c010, c110, u);
            Vec3 c01 = Vec3.Lerp(c001, c101, u);
            Vec3 c11 = Vec3.Lerp(c011, c111, u);

            Vec3 c0 = Vec3.Lerp(c00, c10, w);
            Vec3 c1 = Vec3.Lerp(c01, c11, w);
            deformedVerts[i] = Vec3.Lerp(c0, c1, t);
        }

        return RebuildWithVertices(sub, deformedVerts);
    }

    internal static PolyMesh SubdivideForDeform(PolyMesh mesh, Axis axis, int steps, uint opId)
    {
        int clampedSteps = System.Math.Clamp(steps, 1, 24);
        double axisLen = mesh.Bounds.Size.Component(axis);
        double targetLen = System.Math.Max(axisLen / clampedSteps, 1e-4);

        // Triangulate first so midpoint refinement never leaves T-junctions across quads/n-gons.
        var triVerts = new List<Vec3>(mesh.Vertices.Length * 2);
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            triVerts.Add(mesh.Vertices[i]);
        }

        var tris = new List<(int A, int B, int C, ushort MatId, ImmutableArray<string> Tags)>(mesh.Faces.Length * 2);
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            var fv = f.VertexIndices;
            if (fv.Length < 3)
            {
                continue;
            }

            for (int k = 1; k < fv.Length - 1; k++)
            {
                tris.Add((fv[0], fv[k], fv[k + 1], f.MaterialId, f.Tags));
            }
        }

        // Up to four uniform 1-to-4 midpoint passes until the longest edge is near targetLen.
        for (int pass = 0; pass < 4; pass++)
        {
            double maxEdge = 0.0;
            for (int i = 0; i < tris.Count; i++)
            {
                var t = tris[i];
                maxEdge = System.Math.Max(maxEdge, triVerts[t.A].DistanceTo(triVerts[t.B]));
                maxEdge = System.Math.Max(maxEdge, triVerts[t.B].DistanceTo(triVerts[t.C]));
                maxEdge = System.Math.Max(maxEdge, triVerts[t.C].DistanceTo(triVerts[t.A]));
            }

            if (maxEdge <= targetLen * 1.15 || tris.Count * 4 > MaxDeformTriangles)
            {
                break;
            }

            var midMap = new Dictionary<ulong, int>(tris.Count * 2, EdgeKeyComparer.Instance);
            var nextTris = new List<(int A, int B, int C, ushort MatId, ImmutableArray<string> Tags)>(tris.Count * 4);

            int GetMid(int a, int b)
            {
                ulong key = EdgeKey.Undirected(a, b);
                if (!midMap.TryGetValue(key, out int midIdx))
                {
                    midIdx = triVerts.Count;
                    triVerts.Add((triVerts[a] + triVerts[b]) * 0.5);
                    midMap[key] = midIdx;
                }

                return midIdx;
            }

            for (int i = 0; i < tris.Count; i++)
            {
                var t = tris[i];
                int ab = GetMid(t.A, t.B);
                int bc = GetMid(t.B, t.C);
                int ca = GetMid(t.C, t.A);

                nextTris.Add((t.A, ab, ca, t.MatId, t.Tags));
                nextTris.Add((ab, t.B, bc, t.MatId, t.Tags));
                nextTris.Add((ca, bc, t.C, t.MatId, t.Tags));
                nextTris.Add((ab, bc, ca, t.MatId, t.Tags));
            }

            tris = nextTris;
        }

        var builder = PolyMeshBuilder.FromTemplate(mesh);
        for (int i = 0; i < triVerts.Count; i++)
        {
            builder.AddVertex(triVerts[i]);
        }

        ulong nextLineage = mesh.NextLineage;
        for (int i = 0; i < tris.Count; i++)
        {
            var t = tris[i];
            builder.AddRawFace(new Face([t.A, t.B, t.C], new LineageId(nextLineage++), opId, t.MatId, t.Tags));
        }

        return builder.Build();
    }

    private static Vec3 BendPoint(double theta, double r, double ox, double oy, double oz, Axis axis)
    {
        (double s, double cs) = System.Math.SinCos(theta);
        return axis switch
        {
            Axis.X => new(ox + (r * s), oy, oz - (r * cs)),
            Axis.Y => new(ox, oy + (r * s), oz - (r * cs)),
            _ => new(ox - (r * cs), oy, oz + (r * s))
        };
    }

    private static PolyMesh RebuildWithVertices(PolyMesh template, Vec3[] newVertices)
    {
        var builder = PolyMeshBuilder.FromTemplate(template);
        for (int i = 0; i < newVertices.Length; i++)
        {
            builder.AddVertex(newVertices[i]);
        }

        for (int fi = 0; fi < template.Faces.Length; fi++)
        {
            builder.AddRawFace(template.Faces[fi]);
        }

        return MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
    }
}
