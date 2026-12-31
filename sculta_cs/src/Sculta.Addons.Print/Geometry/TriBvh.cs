using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Addons.Print.Geometry;

internal readonly record struct TriRecord(
    Vec3 A,
    Vec3 B,
    Vec3 C,
    Vec3 Centroid,
    Aabb Bounds,
    int SourceFaceIndex);

internal readonly record struct RayHit(
    double Distance,
    int TriangleIndex,
    int SourceFaceIndex,
    Vec3 Point);

/// <summary>
/// Deterministic triangle AABB tree used by the print DFM auditor for
/// Möller-Trumbore raycasts and Ericson closest-point queries. Built over
/// triangulated millimeter meshes; no state is shared between queries.
/// </summary>
internal sealed class TriBvh
{
    private const int LeafMaxTris = 6;

    private struct Node
    {
        public Aabb Bounds;
        public int LeftOrStart;
        public int RightOrCount;
        public bool IsLeaf;
    }

    private readonly TriRecord[] _tris;
    private readonly int[] _indices;
    private readonly Node[] _nodes;
    private readonly int _nodeCount;

    public int TriangleCount => _tris.Length;

    private TriBvh(TriRecord[] tris, int[] indices, Node[] nodes, int nodeCount)
    {
        _tris = tris;
        _indices = indices;
        _nodes = nodes;
        _nodeCount = nodeCount;
    }

    public static TriBvh Build(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        var triList = new List<TriRecord>(mesh.Faces.Length * 2);
        var verts = mesh.Vertices;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            var face = mesh.Faces[fi];
            var fVerts = face.VertexIndices;
            if (fVerts.Length < 3)
            {
                continue;
            }

            Vec3 v0 = verts[fVerts[0]];
            for (int k = 1; k + 1 < fVerts.Length; k++)
            {
                Vec3 v1 = verts[fVerts[k]];
                Vec3 v2 = verts[fVerts[k + 1]];

                Vec3 cross = (v1 - v0).Cross(v2 - v0);
                if (cross.LengthSquared <= 1e-18)
                {
                    continue;
                }

                Vec3 centroid = (v0 + v1 + v2) * (1.0 / 3.0);
                Aabb bounds = Aabb.Empty.Include(v0).Include(v1).Include(v2);
                triList.Add(new TriRecord(v0, v1, v2, centroid, bounds, fi));
            }
        }

        TriRecord[] tris = triList.ToArray();
        int[] indices = new int[tris.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            indices[i] = i;
        }

        if (tris.Length == 0)
        {
            return new TriBvh(tris, indices, Array.Empty<Node>(), 0);
        }

        var nodes = new Node[Math.Max(1, tris.Length * 2)];
        int nodeCount = 0;
        BuildRecursive(tris, indices, nodes, ref nodeCount, 0, tris.Length);

        return new TriBvh(tris, indices, nodes, nodeCount);
    }

    public bool TryRaycastClosest(
        Vec3 origin,
        Vec3 direction,
        double minT,
        double maxT,
        int skipFaceIndex,
        out RayHit hit)
    {
        hit = default;
        if (_nodeCount == 0)
        {
            return false;
        }

        Vec3 invDir = new(
            Math.Abs(direction.X) > 1e-15 ? 1.0 / direction.X : 1e30,
            Math.Abs(direction.Y) > 1e-15 ? 1.0 / direction.Y : 1e30,
            Math.Abs(direction.Z) > 1e-15 ? 1.0 / direction.Z : 1e30);

        Span<int> stack = stackalloc int[128];
        int sp = 0;
        stack[sp++] = 0;

        double bestT = maxT;
        bool found = false;

        while (sp > 0)
        {
            int nodeIdx = stack[--sp];
            ref readonly Node node = ref _nodes[nodeIdx];

            if (!RayIntersectsAabb(origin, invDir, node.Bounds, minT, bestT))
            {
                continue;
            }

            if (node.IsLeaf)
            {
                int start = node.LeftOrStart;
                int end = start + node.RightOrCount;
                for (int i = start; i < end; i++)
                {
                    int triIdx = _indices[i];
                    ref readonly TriRecord tri = ref _tris[triIdx];
                    if (tri.SourceFaceIndex == skipFaceIndex)
                    {
                        continue;
                    }

                    if (RayIntersectsTriangle(origin, direction, tri.A, tri.B, tri.C, minT, bestT, out double t))
                    {
                        bestT = t;
                        found = true;
                        hit = new RayHit(t, triIdx, tri.SourceFaceIndex, origin + (direction * t));
                    }
                }
            }
            else if (sp + 2 <= stack.Length)
            {
                int left = node.LeftOrStart;
                int right = node.RightOrCount;

                bool hitL = TryRayAabbEntry(origin, invDir, _nodes[left].Bounds, minT, bestT, out double tL);
                bool hitR = TryRayAabbEntry(origin, invDir, _nodes[right].Bounds, minT, bestT, out double tR);

                if (hitL && hitR)
                {
                    // Push farther child first so the closer child pops first.
                    if (tL < tR)
                    {
                        stack[sp++] = right;
                        stack[sp++] = left;
                    }
                    else
                    {
                        stack[sp++] = left;
                        stack[sp++] = right;
                    }
                }
                else if (hitL)
                {
                    stack[sp++] = left;
                }
                else if (hitR)
                {
                    stack[sp++] = right;
                }
            }
        }

        return found;
    }

    public double ClosestDistance(Vec3 point, double maxSearchDist = double.PositiveInfinity)
    {
        if (_nodeCount == 0)
        {
            return double.PositiveInfinity;
        }

        double bestDistSq = double.PositiveInfinity;
        double maxDistSq = double.IsFinite(maxSearchDist)
            ? Math.Max(0.0, maxSearchDist) * Math.Max(0.0, maxSearchDist)
            : double.PositiveInfinity;
        Span<int> stack = stackalloc int[128];
        int sp = 0;
        stack[sp++] = 0;

        while (sp > 0)
        {
            int nodeIdx = stack[--sp];
            ref readonly Node node = ref _nodes[nodeIdx];
            double pruneDistSq = Math.Min(bestDistSq, maxDistSq);
            if (PointAabbDistSq(point, node.Bounds) > pruneDistSq)
            {
                continue;
            }

            if (node.IsLeaf)
            {
                int start = node.LeftOrStart;
                int end = start + node.RightOrCount;
                for (int i = start; i < end; i++)
                {
                    ref readonly TriRecord tri = ref _tris[_indices[i]];
                    double dSq = PointTriangleDistSq(point, tri.A, tri.B, tri.C);
                    if (dSq < bestDistSq && dSq <= maxDistSq)
                    {
                        bestDistSq = dSq;
                    }
                }
            }
            else if (sp + 2 <= stack.Length)
            {
                int left = node.LeftOrStart;
                int right = node.RightOrCount;
                double dL = PointAabbDistSq(point, _nodes[left].Bounds);
                double dR = PointAabbDistSq(point, _nodes[right].Bounds);

                double effectivePruneDistSq = Math.Min(bestDistSq, maxDistSq);
                if (dL < dR)
                {
                    if (dR <= effectivePruneDistSq) stack[sp++] = right;
                    if (dL <= effectivePruneDistSq) stack[sp++] = left;
                }
                else
                {
                    if (dL <= effectivePruneDistSq) stack[sp++] = left;
                    if (dR <= effectivePruneDistSq) stack[sp++] = right;
                }
            }
        }

        return Math.Sqrt(bestDistSq);
    }

    private static int BuildRecursive(
        TriRecord[] tris,
        int[] indices,
        Node[] nodes,
        ref int nodeCount,
        int start,
        int count)
    {
        int nodeIdx = nodeCount++;
        Aabb bounds = Aabb.Empty;
        Aabb centroidBounds = Aabb.Empty;

        for (int i = start; i < start + count; i++)
        {
            ref readonly TriRecord t = ref tris[indices[i]];
            bounds = bounds.Union(t.Bounds);
            centroidBounds = centroidBounds.Include(t.Centroid);
        }

        if (count <= LeafMaxTris)
        {
            nodes[nodeIdx] = new Node
            {
                Bounds = bounds,
                LeftOrStart = start,
                RightOrCount = count,
                IsLeaf = true,
            };
            return nodeIdx;
        }

        Vec3 extent = centroidBounds.Size;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0
            : extent.Y >= extent.Z ? 1
            : 2;

        double mid = 0.5 * (GetAxis(centroidBounds.Min, axis) + GetAxis(centroidBounds.Max, axis));
        int left = start;
        int right = start + count - 1;

        while (left <= right)
        {
            double c = GetAxis(tris[indices[left]].Centroid, axis);
            if (c < mid)
            {
                left++;
            }
            else
            {
                (indices[left], indices[right]) = (indices[right], indices[left]);
                right--;
            }
        }

        int leftCount = left - start;
        if (leftCount == 0 || leftCount == count)
        {
            // Median fallback prevents degenerate O(N) depth on skewed distributions.
            Array.Sort(
                indices,
                start,
                count,
                Comparer<int>.Create((a, b) =>
                    GetAxis(tris[a].Centroid, axis).CompareTo(GetAxis(tris[b].Centroid, axis))));
            leftCount = count / 2;
        }

        int leftChild = BuildRecursive(tris, indices, nodes, ref nodeCount, start, leftCount);
        int rightChild = BuildRecursive(tris, indices, nodes, ref nodeCount, start + leftCount, count - leftCount);

        nodes[nodeIdx] = new Node
        {
            Bounds = bounds,
            LeftOrStart = leftChild,
            RightOrCount = rightChild,
            IsLeaf = false,
        };

        return nodeIdx;
    }

    private static double GetAxis(Vec3 v, int axis) => axis switch
    {
        0 => v.X,
        1 => v.Y,
        _ => v.Z,
    };

    private static bool RayIntersectsAabb(Vec3 o, Vec3 invDir, Aabb box, double tMin, double tMax) =>
        TryRayAabbEntry(o, invDir, box, tMin, tMax, out _);

    private static bool TryRayAabbEntry(Vec3 o, Vec3 invDir, Aabb box, double tMin, double tMax, out double tEntry)
    {
        double tx1 = (box.Min.X - o.X) * invDir.X;
        double tx2 = (box.Max.X - o.X) * invDir.X;
        double t0 = Math.Max(tMin, Math.Min(tx1, tx2));
        double t1 = Math.Min(tMax, Math.Max(tx1, tx2));

        double ty1 = (box.Min.Y - o.Y) * invDir.Y;
        double ty2 = (box.Max.Y - o.Y) * invDir.Y;
        t0 = Math.Max(t0, Math.Min(ty1, ty2));
        t1 = Math.Min(t1, Math.Max(ty1, ty2));

        double tz1 = (box.Min.Z - o.Z) * invDir.Z;
        double tz2 = (box.Max.Z - o.Z) * invDir.Z;
        t0 = Math.Max(t0, Math.Min(tz1, tz2));
        t1 = Math.Min(t1, Math.Max(tz1, tz2));

        tEntry = t0;
        return t1 >= t0;
    }

    private static bool RayIntersectsTriangle(
        Vec3 origin,
        Vec3 dir,
        Vec3 a,
        Vec3 b,
        Vec3 c,
        double minT,
        double maxT,
        out double t)
    {
        t = 0.0;
        Vec3 e1 = b - a;
        Vec3 e2 = c - a;
        Vec3 pvec = dir.Cross(e2);
        double det = e1.Dot(pvec);
        if (Math.Abs(det) < 1e-12)
        {
            return false;
        }

        double invDet = 1.0 / det;
        Vec3 tvec = origin - a;
        double u = tvec.Dot(pvec) * invDet;
        if (u < -1e-7 || u > 1.0 + 1e-7)
        {
            return false;
        }

        Vec3 qvec = tvec.Cross(e1);
        double v = dir.Dot(qvec) * invDet;
        if (v < -1e-7 || u + v > 1.0 + 1e-7)
        {
            return false;
        }

        double hitT = e2.Dot(qvec) * invDet;
        if (hitT < minT || hitT >= maxT)
        {
            return false;
        }

        t = hitT;
        return true;
    }

    private static double PointAabbDistSq(Vec3 p, Aabb box)
    {
        double dx = p.X < box.Min.X ? box.Min.X - p.X : (p.X > box.Max.X ? p.X - box.Max.X : 0.0);
        double dy = p.Y < box.Min.Y ? box.Min.Y - p.Y : (p.Y > box.Max.Y ? p.Y - box.Max.Y : 0.0);
        double dz = p.Z < box.Min.Z ? box.Min.Z - p.Z : (p.Z > box.Max.Z ? p.Z - box.Max.Z : 0.0);
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>
    /// Christer Ericson's Real-Time Collision Detection closest point on triangle.
    /// </summary>
    private static double PointTriangleDistSq(Vec3 p, Vec3 a, Vec3 b, Vec3 c)
    {
        Vec3 ab = b - a;
        Vec3 ac = c - a;
        Vec3 ap = p - a;
        double d1 = ab.Dot(ap);
        double d2 = ac.Dot(ap);
        if (d1 <= 0.0 && d2 <= 0.0) return (p - a).LengthSquared;

        Vec3 bp = p - b;
        double d3 = ab.Dot(bp);
        double d4 = ac.Dot(bp);
        if (d3 >= 0.0 && d4 <= d3) return (p - b).LengthSquared;

        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0.0 && d1 >= 0.0 && d3 <= 0.0)
        {
            double v = d1 / (d1 - d3);
            return (p - (a + (ab * v))).LengthSquared;
        }

        Vec3 cp = p - c;
        double d5 = ab.Dot(cp);
        double d6 = ac.Dot(cp);
        if (d6 >= 0.0 && d5 <= d6) return (p - c).LengthSquared;

        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0.0 && d2 >= 0.0 && d6 <= 0.0)
        {
            double w = d2 / (d2 - d6);
            return (p - (a + (ac * w))).LengthSquared;
        }

        double va = d3 * d6 - d5 * d4;
        if (va <= 0.0 && (d4 - d3) >= 0.0 && (d5 - d6) >= 0.0)
        {
            double w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return (p - (b + ((c - b) * w))).LengthSquared;
        }

        double denom = 1.0 / (va + vb + vc);
        double vCoord = vb * denom;
        double wCoord = vc * denom;
        Vec3 closest = a + (ab * vCoord) + (ac * wCoord);
        return (p - closest).LengthSquared;
    }
}
