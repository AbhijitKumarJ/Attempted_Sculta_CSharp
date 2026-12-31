using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations.Internal;

/// <summary>
/// Z-extents and planar cross-section of an axis-aligned prism, with the outer
/// loop stored CCW and every through-hole loop stored CW (viewed from +Z).
/// </summary>
internal readonly record struct ZPrismFootprint(
    double Z0,
    double Z1,
    (double X, double Y)[] OuterCcw,
    List<(double X, double Y)[]> HolesCw);

/// <summary>
/// Extracts a <see cref="ZPrismFootprint"/> from any watertight axis-aligned
/// Z-prism, including CSG-triangulated caps and up to 32 inner through-holes.
/// Deterministic sorted half-edge boundary walking, collinear simplification,
/// and 2D containment/intersection guards keep the extraction exact.
/// </summary>
internal static class ZPrismFootprintExtractor
{
    public static bool TryExtract(PolyMesh mesh, out ZPrismFootprint footprint)
    {
        footprint = default;
        if (mesh.IsEmpty)
        {
            return false;
        }

        Aabb bb = mesh.Bounds;
        if (!bb.IsValid)
        {
            return false;
        }

        double z0 = bb.Min.Z;
        double z1 = bb.Max.Z;
        double h = z1 - z0;
        if (h < 1e-9)
        {
            return false;
        }

        double zTol = System.Math.Max(1e-4 * h, 1e-9);
        var topFaces = new List<int>(mesh.Faces.Length / 3);
        int botCount = 0;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            var fv = mesh.Faces[fi].VertexIndices;
            if (fv.Length < 3)
            {
                return false;
            }

            bool allTop = true;
            bool allBot = true;
            bool allOnCaps = true;
            for (int k = 0; k < fv.Length; k++)
            {
                double vz = mesh.Vertices[fv[k]].Z;
                bool onTop = System.Math.Abs(vz - z1) < zTol;
                bool onBot = System.Math.Abs(vz - z0) < zTol;
                if (!onTop)
                {
                    allTop = false;
                }

                if (!onBot)
                {
                    allBot = false;
                }

                if (!onTop && !onBot)
                {
                    allOnCaps = false;
                }
            }

            Vec3 fn = mesh.ComputeFaceNormal(fi);
            if (allTop && (fn.Z > 0.99 || fn.LengthSquared < 1e-12))
            {
                topFaces.Add(fi);
            }
            else if (allBot && (fn.Z < -0.99 || fn.LengthSquared < 1e-12))
            {
                botCount++;
            }
            else
            {
                bool verticalFace = System.Math.Abs(fn.Z) < 0.02 || fn.LengthSquared < 1e-12;
                if (!verticalFace || !allOnCaps)
                {
                    return false;
                }
            }
        }

        if (topFaces.Count == 0 || botCount == 0)
        {
            return false;
        }

        // Collect all directed half-edges of top cap faces and cancel interior
        // opposite pairs, leaving exactly the naked boundary loop(s).
        var topEdges = new List<(ulong Packed, int U, int V)>(topFaces.Count * 3);
        for (int i = 0; i < topFaces.Count; i++)
        {
            var fv = mesh.Faces[topFaces[i]].VertexIndices;
            int k = fv.Length;
            for (int j = 0; j < k; j++)
            {
                int u = fv[j];
                int v = fv[(j + 1) % k];
                if (u != v)
                {
                    topEdges.Add((EdgeKey.DirectedPacked(u, v), u, v));
                }
            }
        }

        topEdges.Sort(static (a, b) => a.Packed.CompareTo(b.Packed));

        var nextVert = new int[mesh.Vertices.Length];
        Array.Fill(nextVert, -1);
        var boundaryStarts = new List<int>(topEdges.Count / 2);

        int idx = 0;
        while (idx < topEdges.Count)
        {
            ulong curBase = EdgeKey.UndirectedBase(topEdges[idx].Packed);
            int runEnd = idx + 1;
            while (runEnd < topEdges.Count && EdgeKey.UndirectedBase(topEdges[runEnd].Packed) == curBase)
            {
                runEnd++;
            }

            if (runEnd - idx == 1)
            {
                int u = topEdges[idx].U;
                int v = topEdges[idx].V;
                if (nextVert[u] != -1)
                {
                    return false; // non-manifold boundary pinch on top cap
                }

                nextVert[u] = v;
                boundaryStarts.Add(u);
            }

            idx = runEnd;
        }

        if (boundaryStarts.Count == 0)
        {
            return false;
        }

        boundaryStarts.Sort();

        bool[] visited = new bool[mesh.Vertices.Length];
        (double X, double Y)[]? outerCcw = null;
        var holesCw = new List<(double X, double Y)[]>();

        for (int sIdx = 0; sIdx < boundaryStarts.Count; sIdx++)
        {
            int start = boundaryStarts[sIdx];
            if (visited[start])
            {
                continue;
            }

            var loop = new List<(double X, double Y)>();
            int cur = start;
            while (cur >= 0 && !visited[cur])
            {
                visited[cur] = true;
                Vec3 p = mesh.Vertices[cur];
                loop.Add((p.X, p.Y));
                cur = nextVert[cur];
            }

            if (cur != start || loop.Count < 3)
            {
                return false;
            }

            (double X, double Y)[] simp = SimplifyCollinear2D(loop, relativeEps: 1e-7);
            if (simp.Length < 3)
            {
                return false;
            }

            double area = MeshBuilderHelpers.ComputePolygonArea2D(simp);
            if (area > 1e-12)
            {
                if (outerCcw is not null)
                {
                    return false; // multiple disconnected islands
                }

                outerCcw = simp;
            }
            else if (area < -1e-12)
            {
                holesCw.Add(simp);
            }
            else
            {
                return false;
            }
        }

        if (outerCcw is null || holesCw.Count > 32)
        {
            return false;
        }

        footprint = new ZPrismFootprint(z0, z1, outerCcw, holesCw);
        return true;
    }

    public static (double X, double Y)[] SimplifyCollinear2D(
        IReadOnlyList<(double X, double Y)> pts,
        double relativeEps)
    {
        if (pts.Count < 3)
        {
            return [.. pts];
        }

        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
        for (int i = 0; i < pts.Count; i++)
        {
            if (pts[i].X < minX)
            {
                minX = pts[i].X;
            }

            if (pts[i].X > maxX)
            {
                maxX = pts[i].X;
            }

            if (pts[i].Y < minY)
            {
                minY = pts[i].Y;
            }

            if (pts[i].Y > maxY)
            {
                maxY = pts[i].Y;
            }
        }

        double scale = System.Math.Max(MeshBuilderHelpers.Hypot(maxX - minX, maxY - minY), 1e-9);
        double distEps = scale * relativeEps;

        var work = new List<(double X, double Y)>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            if (work.Count == 0 ||
                MeshBuilderHelpers.Hypot(pts[i].X - work[^1].X, pts[i].Y - work[^1].Y) > distEps)
            {
                work.Add(pts[i]);
            }
        }

        while (work.Count > 1 &&
               MeshBuilderHelpers.Hypot(work[0].X - work[^1].X, work[0].Y - work[^1].Y) <= distEps)
        {
            work.RemoveAt(work.Count - 1);
        }

        bool changed = true;
        while (changed && work.Count > 3)
        {
            changed = false;
            int n = work.Count;
            for (int i = 0; i < n; i++)
            {
                var prev = work[(i - 1 + n) % n];
                var curr = work[i];
                var next = work[(i + 1) % n];

                double dx = next.X - prev.X;
                double dy = next.Y - prev.Y;
                double chord = MeshBuilderHelpers.Hypot(dx, dy);
                double perpDist = chord > 1e-15
                    ? System.Math.Abs(((curr.X - prev.X) * dy) - ((curr.Y - prev.Y) * dx)) / chord
                    : MeshBuilderHelpers.Hypot(curr.X - prev.X, curr.Y - prev.Y);

                if (perpDist <= distEps)
                {
                    work.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
        }

        return [.. work];
    }

    public static bool LoopSelfIntersects2D(ReadOnlySpan<(double X, double Y)> pts)
    {
        int n = pts.Length;
        if (n < 4)
        {
            return false;
        }

        for (int i = 0; i < n; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % n];
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1)
                {
                    continue;
                }

                var c = pts[j];
                var d = pts[(j + 1) % n];
                if (SegmentsProperlyIntersect2D(a, b, c, d))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool LoopsDisjointAndContained(
        ReadOnlySpan<(double X, double Y)> outer,
        ReadOnlySpan<(double X, double Y)> hole)
    {
        if (hole.IsEmpty || outer.Length < 3)
        {
            return false;
        }

        for (int i = 0; i < hole.Length; i++)
        {
            if (!PointInPolygon2D(hole[i], outer))
            {
                return false;
            }
        }

        for (int i = 0; i < outer.Length; i++)
        {
            var a = outer[i];
            var b = outer[(i + 1) % outer.Length];
            for (int j = 0; j < hole.Length; j++)
            {
                var c = hole[j];
                var d = hole[(j + 1) % hole.Length];
                if (SegmentsProperlyIntersect2D(a, b, c, d))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static bool PointInPolygon2D((double X, double Y) p, ReadOnlySpan<(double X, double Y)> poly)
    {
        bool inside = false;
        int n = poly.Length;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = poly[i];
            var b = poly[j];
            bool straddles = (a.Y > p.Y) != (b.Y > p.Y);
            if (straddles)
            {
                double xCross = a.X + (((p.Y - a.Y) * (b.X - a.X)) / (b.Y - a.Y));
                if (p.X < xCross)
                {
                    inside = !inside;
                }
            }
        }

        return inside;
    }

    public static bool SegmentsProperlyIntersect2D(
        (double X, double Y) a,
        (double X, double Y) b,
        (double X, double Y) c,
        (double X, double Y) d)
    {
        double d1 = Cross2D(a, b, c);
        double d2 = Cross2D(a, b, d);
        double d3 = Cross2D(c, d, a);
        double d4 = Cross2D(c, d, b);

        return ((d1 > 1e-11 && d2 < -1e-11) || (d1 < -1e-11 && d2 > 1e-11)) &&
               ((d3 > 1e-11 && d4 < -1e-11) || (d3 < -1e-11 && d4 > 1e-11));
    }

    public static double Cross2D((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
        ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));
}
