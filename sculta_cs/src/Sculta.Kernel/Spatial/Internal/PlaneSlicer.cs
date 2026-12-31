using System;
using System.Collections.Generic;
using Sculta.Kernel.Invariants.Internal;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Spatial.Internal;

/// <summary>
/// Exact horizontal cross-section slicer. Triangle-plane segments are oriented
/// by the surface normal so outer loops are CCW and holes are CW; the shoelace
/// sum then yields net area without an explicit hole graph.
/// </summary>
internal static class PlaneSlicer
{
    private const double PlaneEpsilon = 1e-9;
    private const double WeldScale = 1e6;

    public static SectionReport SliceZ(PolyMesh mesh, double z)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        if (mesh.IsEmpty || !double.IsFinite(z))
        {
            return Empty(z);
        }

        var segments = new List<(Pt2 A, Pt2 B)>();
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double perimeter = 0.0;
        double signedArea2 = 0.0;

        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            var vertices = mesh.Faces[f].VertexIndices;
            if (vertices.Length < 3)
            {
                continue;
            }

            Vec3 first = mesh.Vertices[vertices[0]];
            for (int i = 1; i < vertices.Length - 1; i++)
            {
                Vec3 a = first;
                Vec3 b = mesh.Vertices[vertices[i]];
                Vec3 c = mesh.Vertices[vertices[i + 1]];

                if (TrySliceTriangle(a, b, c, z, out Pt2 start, out Pt2 end))
                {
                    segments.Add((start, end));
                    double dx = end.X - start.X;
                    double dy = end.Y - start.Y;
                    perimeter += System.Math.Sqrt((dx * dx) + (dy * dy));
                    signedArea2 += (start.X * end.Y) - (end.X * start.Y);

                    minX = System.Math.Min(minX, System.Math.Min(start.X, end.X));
                    minY = System.Math.Min(minY, System.Math.Min(start.Y, end.Y));
                    maxX = System.Math.Max(maxX, System.Math.Max(start.X, end.X));
                    maxY = System.Math.Max(maxY, System.Math.Max(start.Y, end.Y));
                }
            }
        }

        if (segments.Count == 0)
        {
            return Empty(z);
        }

        int loops = CountLoopsDeterministic(segments);
        return new SectionReport(
            Z: z,
            Loops: loops,
            Area: System.Math.Abs(signedArea2) * 0.5,
            Perimeter: perimeter,
            MinX: minX,
            MinY: minY,
            MaxX: maxX,
            MaxY: maxY);
    }

    private static SectionReport Empty(double z) =>
        new(z, 0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);

    private static bool TrySliceTriangle(Vec3 a, Vec3 b, Vec3 c, double z, out Pt2 start, out Pt2 end)
    {
        double da = a.Z - z;
        double db = b.Z - z;
        double dc = c.Z - z;

        // Vertices exactly on the plane are nudged deterministically upward so
        // a shared edge contributes from one side only.
        if (System.Math.Abs(da) < PlaneEpsilon)
        {
            da = PlaneEpsilon;
        }

        if (System.Math.Abs(db) < PlaneEpsilon)
        {
            db = PlaneEpsilon;
        }

        if (System.Math.Abs(dc) < PlaneEpsilon)
        {
            dc = PlaneEpsilon;
        }

        Span<Pt2> hits = stackalloc Pt2[2];
        int hitCount = 0;

        TryEdge(a, b, da, db, hits, ref hitCount);
        TryEdge(b, c, db, dc, hits, ref hitCount);
        TryEdge(c, a, dc, da, hits, ref hitCount);

        if (hitCount != 2)
        {
            start = default;
            end = default;
            return false;
        }

        double dx = hits[1].X - hits[0].X;
        double dy = hits[1].Y - hits[0].Y;
        if ((dx * dx) + (dy * dy) <= 1e-18)
        {
            start = default;
            end = default;
            return false;
        }

        // Orient each segment so the triangle normal points to its left; outer
        // rings then run CCW and hole rings run CW.
        Vec3 normal = (b - a).Cross(c - a);
        double directionX = -normal.Y;
        double directionY = normal.X;
        if ((dx * directionX) + (dy * directionY) >= 0.0)
        {
            start = hits[0];
            end = hits[1];
        }
        else
        {
            start = hits[1];
            end = hits[0];
        }

        return true;
    }

    private static void TryEdge(Vec3 p, Vec3 q, double dp, double dq, Span<Pt2> hits, ref int count)
    {
        if ((dp > 0.0 && dq < 0.0) || (dp < 0.0 && dq > 0.0))
        {
            if (count >= 2)
            {
                return;
            }

            double t = dp / (dp - dq);
            hits[count++] = new Pt2(
                p.X + (t * (q.X - p.X)),
                p.Y + (t * (q.Y - p.Y)));
        }
    }

    private static int CountLoopsDeterministic(List<(Pt2 A, Pt2 B)> segments)
    {
        var keyToId = new SortedDictionary<QuantKey, int>();
        var edges = new List<(int U, int V)>(segments.Count);

        int GetId(Pt2 point)
        {
            QuantKey key = QuantKey.From(point);
            if (!keyToId.TryGetValue(key, out int id))
            {
                id = keyToId.Count;
                keyToId[key] = id;
            }

            return id;
        }

        for (int i = 0; i < segments.Count; i++)
        {
            int u = GetId(segments[i].A);
            int v = GetId(segments[i].B);
            if (u != v)
            {
                edges.Add((u, v));
            }
        }

        int vertexCount = keyToId.Count;
        if (vertexCount == 0)
        {
            return 0;
        }

        var dsu = new PathHalvingDsu(vertexCount);
        for (int i = 0; i < edges.Count; i++)
        {
            dsu.Union(edges[i].U, edges[i].V);
        }

        int components = 0;
        for (int v = 0; v < vertexCount; v++)
        {
            if (dsu.Find(v) == v)
            {
                components++;
            }
        }

        return components;
    }

    private readonly record struct Pt2(double X, double Y);

    private readonly record struct QuantKey(long X, long Y) : IComparable<QuantKey>
    {
        public int CompareTo(QuantKey other)
        {
            int byX = X.CompareTo(other.X);
            return byX != 0 ? byX : Y.CompareTo(other.Y);
        }

        public static QuantKey From(Pt2 point) => new(
            (long)System.Math.Round(point.X * WeldScale),
            (long)System.Math.Round(point.Y * WeldScale));
    }
}
