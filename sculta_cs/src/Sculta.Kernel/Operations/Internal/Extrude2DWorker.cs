using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations.Internal;

/// <summary>
/// Watertight 2D polygon extrusion. Convex loops without holes keep single-face
/// top/bottom caps so later rim bevels stay exact; concave loops and up to 32
/// through-holes go through mutual-visibility bridge stitching plus ear clipping.
/// </summary>
internal static class Extrude2DWorker
{
    public static PolyMesh ExtrudeWithHoles(
        ReadOnlySpan<(double X, double Y)> outerCcw,
        IReadOnlyList<(double X, double Y)[]> holesCw,
        double z0,
        double z1,
        PolyMesh? materialTemplate,
        ushort materialId,
        uint opId,
        string wallTag = "side")
    {
        if (outerCcw.Length < 3 || z1 <= z0 + 1e-9)
        {
            throw new ArgumentException("extrude2d requires >= 3 outer vertices and z1 > z0.");
        }

        var outer = new (double X, double Y)[outerCcw.Length];
        if (MeshBuilderHelpers.ComputePolygonArea2D(outerCcw) < 0.0)
        {
            for (int i = 0; i < outerCcw.Length; i++)
            {
                outer[i] = outerCcw[outerCcw.Length - 1 - i];
            }
        }
        else
        {
            outerCcw.CopyTo(outer);
        }

        var normHoles = new List<(double X, double Y)[]>(holesCw.Count);
        for (int h = 0; h < holesCw.Count; h++)
        {
            var src = holesCw[h];
            if (src.Length < 3)
            {
                continue;
            }

            var copy = new (double X, double Y)[src.Length];
            if (MeshBuilderHelpers.ComputePolygonArea2D(src) > 0.0)
            {
                for (int i = 0; i < src.Length; i++)
                {
                    copy[i] = src[src.Length - 1 - i];
                }
            }
            else
            {
                Array.Copy(src, copy, src.Length);
            }

            normHoles.Add(copy);
        }

        var builder = materialTemplate is not null
            ? PolyMeshBuilder.FromTemplate(materialTemplate)
            : new PolyMeshBuilder(vertexCapacity: outer.Length * 4, faceCapacity: outer.Length * 4);
        ulong nextLineage = materialTemplate?.NextLineage ?? 1UL;

        int nOuter = outer.Length;
        int[] outerBot = new int[nOuter];
        int[] outerTop = new int[nOuter];
        for (int i = 0; i < nOuter; i++)
        {
            outerBot[i] = builder.AddVertex(new Vec3(outer[i].X, outer[i].Y, z0));
            outerTop[i] = builder.AddVertex(new Vec3(outer[i].X, outer[i].Y, z1));
        }

        for (int i = 0; i < nOuter; i++)
        {
            int j = (i + 1) % nOuter;
            builder.AddRawFace(new Face(
                [outerBot[i], outerBot[j], outerTop[j], outerTop[i]],
                new LineageId(nextLineage++),
                opId,
                materialId,
                [wallTag]));
        }

        // Convex outer loop without holes emits single clean n-gon caps.
        if (normHoles.Count == 0 && IsStrictlyConvexCcw(outer))
        {
            var botCap = ImmutableArray.CreateBuilder<int>(nOuter);
            for (int i = nOuter - 1; i >= 0; i--)
            {
                botCap.Add(outerBot[i]);
            }

            builder.AddRawFace(new Face(
                botCap.MoveToImmutable(),
                new LineageId(nextLineage++),
                opId,
                materialId,
                ["bottom"]));

            var topCap = ImmutableArray.CreateBuilder<int>(nOuter);
            for (int i = 0; i < nOuter; i++)
            {
                topCap.Add(outerTop[i]);
            }

            builder.AddRawFace(new Face(
                topCap.MoveToImmutable(),
                new LineageId(nextLineage++),
                opId,
                materialId,
                ["top"]));

            return MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
        }

        var holeRings = new List<((double X, double Y)[] Pts, int[] BotIds, int[] TopIds)>(normHoles.Count);
        for (int h = 0; h < normHoles.Count; h++)
        {
            var hole = normHoles[h];
            int nh = hole.Length;
            int[] hBot = new int[nh];
            int[] hTop = new int[nh];
            for (int i = 0; i < nh; i++)
            {
                hBot[i] = builder.AddVertex(new Vec3(hole[i].X, hole[i].Y, z0));
                hTop[i] = builder.AddVertex(new Vec3(hole[i].X, hole[i].Y, z1));
            }

            // Hole loop is CW viewed from +Z, so this winding faces into the hole.
            for (int i = 0; i < nh; i++)
            {
                int j = (i + 1) % nh;
                builder.AddRawFace(new Face(
                    [hBot[i], hBot[j], hTop[j], hTop[i]],
                    new LineageId(nextLineage++),
                    opId,
                    materialId,
                    ["hole", "side"]));
            }

            holeRings.Add((hole, hBot, hTop));
        }

        holeRings.Sort(static (a, b) =>
        {
            var ma = FindRightmostVertex(a.Pts);
            var mb = FindRightmostVertex(b.Pts);
            int cmp = mb.X.CompareTo(ma.X);
            return cmp != 0 ? cmp : mb.Y.CompareTo(ma.Y);
        });

        var mergedPts = new List<(double X, double Y)>(nOuter + (holeRings.Count * 16));
        var mergedBot = new List<int>(nOuter + (holeRings.Count * 16));
        var mergedTop = new List<int>(nOuter + (holeRings.Count * 16));

        for (int i = 0; i < nOuter; i++)
        {
            mergedPts.Add(outer[i]);
            mergedBot.Add(outerBot[i]);
            mergedTop.Add(outerTop[i]);
        }

        for (int h = 0; h < holeRings.Count; h++)
        {
            var (hPts, hBot, hTop) = holeRings[h];
            int mIdx = FindRightmostIndex(hPts);
            int bridgeIdx = FindMutualVisibilityBridgeIndex(mergedPts, hPts[mIdx]);

            int nh = hPts.Length;
            var newPts = new List<(double X, double Y)>(mergedPts.Count + nh + 2);
            var newBot = new List<int>(mergedBot.Count + nh + 2);
            var newTop = new List<int>(mergedTop.Count + nh + 2);

            for (int i = 0; i <= bridgeIdx; i++)
            {
                newPts.Add(mergedPts[i]);
                newBot.Add(mergedBot[i]);
                newTop.Add(mergedTop[i]);
            }

            for (int step = 0; step <= nh; step++)
            {
                int hi = (mIdx + step) % nh;
                newPts.Add(hPts[hi]);
                newBot.Add(hBot[hi]);
                newTop.Add(hTop[hi]);
            }

            for (int i = bridgeIdx; i < mergedPts.Count; i++)
            {
                newPts.Add(mergedPts[i]);
                newBot.Add(mergedBot[i]);
                newTop.Add(mergedTop[i]);
            }

            mergedPts = newPts;
            mergedBot = newBot;
            mergedTop = newTop;
        }

        List<(int A, int B, int C)> topTris = EarClip2D(mergedPts, mergedTop);
        List<(int A, int B, int C)> botTris = EarClip2D(mergedPts, mergedBot);

        for (int i = 0; i < topTris.Count; i++)
        {
            var (a, b, c) = topTris[i];
            builder.AddRawFace(new Face([a, b, c], new LineageId(nextLineage++), opId, materialId, ["top"]));
        }

        for (int i = 0; i < botTris.Count; i++)
        {
            var (a, b, c) = botTris[i];
            builder.AddRawFace(new Face([a, c, b], new LineageId(nextLineage++), opId, materialId, ["bottom"]));
        }

        return MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
    }

    private static bool IsStrictlyConvexCcw(ReadOnlySpan<(double X, double Y)> poly)
    {
        int n = poly.Length;
        for (int i = 0; i < n; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % n];
            var c = poly[(i + 2) % n];
            if (ZPrismFootprintExtractor.Cross2D(a, b, c) <= 1e-11)
            {
                return false;
            }
        }

        return true;
    }

    private static int FindRightmostIndex(ReadOnlySpan<(double X, double Y)> pts)
    {
        int best = 0;
        for (int i = 1; i < pts.Length; i++)
        {
            if (pts[i].X > pts[best].X + 1e-12 ||
                (System.Math.Abs(pts[i].X - pts[best].X) <= 1e-12 && pts[i].Y > pts[best].Y))
            {
                best = i;
            }
        }

        return best;
    }

    private static (double X, double Y) FindRightmostVertex(ReadOnlySpan<(double X, double Y)> pts) =>
        pts[FindRightmostIndex(pts)];

    /// <summary>
    /// Eberly mutual-visibility bridge: casts a +X ray from the hole's rightmost
    /// vertex M and picks the closest visible merged-polygon vertex.
    /// </summary>
    private static int FindMutualVisibilityBridgeIndex(
        List<(double X, double Y)> outer,
        (double X, double Y) m)
    {
        int n = outer.Count;
        double bestIx = double.PositiveInfinity;
        int bestEdge = -1;
        int exactVertex = -1;

        for (int i = 0; i < n; i++)
        {
            var a = outer[i];
            var b = outer[(i + 1) % n];

            if (a.Y > m.Y + 1e-12 || b.Y < m.Y - 1e-12)
            {
                continue;
            }

            if (System.Math.Abs(b.Y - a.Y) < 1e-12)
            {
                if (System.Math.Abs(a.Y - m.Y) < 1e-12)
                {
                    if (a.X >= m.X - 1e-12 && a.X < bestIx)
                    {
                        bestIx = a.X;
                        exactVertex = i;
                        bestEdge = i;
                    }

                    if (b.X >= m.X - 1e-12 && b.X < bestIx)
                    {
                        bestIx = b.X;
                        exactVertex = (i + 1) % n;
                        bestEdge = i;
                    }
                }

                continue;
            }

            double t = (m.Y - a.Y) / (b.Y - a.Y);
            if (t < -1e-12 || t > 1.0 + 1e-12)
            {
                continue;
            }

            double ix = a.X + (t * (b.X - a.X));
            if (ix >= m.X - 1e-12 && ix < bestIx)
            {
                bestIx = ix;
                bestEdge = i;
                if (System.Math.Abs(t) < 1e-9)
                {
                    exactVertex = i;
                }
                else if (System.Math.Abs(t - 1.0) < 1e-9)
                {
                    exactVertex = (i + 1) % n;
                }
                else
                {
                    exactVertex = -1;
                }
            }
        }

        if (exactVertex >= 0)
        {
            return exactVertex;
        }

        if (bestEdge < 0)
        {
            int fallback = 0;
            double bestD2 = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                double dx = outer[i].X - m.X;
                double dy = outer[i].Y - m.Y;
                double d2 = (dx * dx) + (dy * dy);
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    fallback = i;
                }
            }

            return fallback;
        }

        var ea = outer[bestEdge];
        var eb = outer[(bestEdge + 1) % n];
        int pIdx = ea.X >= eb.X ? bestEdge : (bestEdge + 1) % n;
        var p = outer[pIdx];
        (double X, double Y) hit = (bestIx, m.Y);

        int chosen = pIdx;
        double bestAngle = double.PositiveInfinity;
        double bestDistSq = double.PositiveInfinity;

        for (int i = 0; i < n; i++)
        {
            if (i == pIdx)
            {
                continue;
            }

            var r = outer[i];
            var prev = outer[(i - 1 + n) % n];
            var next = outer[(i + 1) % n];

            if (ZPrismFootprintExtractor.Cross2D(prev, r, next) >= -1e-12)
            {
                continue;
            }

            if (PointInTri2D(r, m, hit, p) || PointInTri2D(r, m, p, hit))
            {
                double dx = r.X - m.X;
                double dy = r.Y - m.Y;
                double d2 = (dx * dx) + (dy * dy);
                double ang = System.Math.Abs(System.Math.Atan2(dy, dx));
                if (ang < bestAngle - 1e-12 ||
                    (System.Math.Abs(ang - bestAngle) <= 1e-12 && d2 < bestDistSq))
                {
                    bestAngle = ang;
                    bestDistSq = d2;
                    chosen = i;
                }
            }
        }

        return chosen;
    }

    private static List<(int A, int B, int C)> EarClip2D(
        List<(double X, double Y)> poly,
        List<int> indices)
    {
        var rem = new List<int>(poly.Count);
        for (int i = 0; i < poly.Count; i++)
        {
            rem.Add(i);
        }

        var tris = new List<(int, int, int)>(System.Math.Max(0, poly.Count - 2));
        int guard = (poly.Count * poly.Count) + 16;

        while (rem.Count > 3 && guard-- > 0)
        {
            int m = rem.Count;
            bool clipped = false;

            for (int i = 0; i < m; i++)
            {
                int ip = rem[(i + m - 1) % m];
                int ic = rem[i];
                int inx = rem[(i + 1) % m];

                var a = poly[ip];
                var b = poly[ic];
                var c = poly[inx];

                if (ZPrismFootprintExtractor.Cross2D(a, b, c) <= 1e-11)
                {
                    continue;
                }

                bool hasInside = false;
                for (int rIdx = 0; rIdx < m; rIdx++)
                {
                    int k = rem[rIdx];
                    if (k == ip || k == ic || k == inx)
                    {
                        continue;
                    }

                    var pk = poly[k];
                    if ((System.Math.Abs(pk.X - a.X) < 1e-10 && System.Math.Abs(pk.Y - a.Y) < 1e-10) ||
                        (System.Math.Abs(pk.X - b.X) < 1e-10 && System.Math.Abs(pk.Y - b.Y) < 1e-10) ||
                        (System.Math.Abs(pk.X - c.X) < 1e-10 && System.Math.Abs(pk.Y - c.Y) < 1e-10))
                    {
                        continue;
                    }

                    if (PointInTri2D(pk, a, b, c))
                    {
                        hasInside = true;
                        break;
                    }
                }

                if (!hasInside)
                {
                    int va = indices[ip];
                    int vb = indices[ic];
                    int vc = indices[inx];
                    if (va != vb && vb != vc && vc != va)
                    {
                        tris.Add((va, vb, vc));
                    }

                    rem.RemoveAt(i);
                    clipped = true;
                    break;
                }
            }

            if (!clipped)
            {
                int bestI = 0;
                double bestArea = double.NegativeInfinity;
                for (int i = 0; i < m; i++)
                {
                    double a2 = ZPrismFootprintExtractor.Cross2D(
                        poly[rem[(i + m - 1) % m]],
                        poly[rem[i]],
                        poly[rem[(i + 1) % m]]);
                    if (a2 > bestArea)
                    {
                        bestArea = a2;
                        bestI = i;
                    }
                }

                int ip = rem[(bestI + m - 1) % m];
                int ic = rem[bestI];
                int inx = rem[(bestI + 1) % m];
                int va = indices[ip];
                int vb = indices[ic];
                int vc = indices[inx];
                if (va != vb && vb != vc && vc != va)
                {
                    tris.Add((va, vb, vc));
                }

                rem.RemoveAt(bestI);
            }
        }

        if (rem.Count == 3)
        {
            int va = indices[rem[0]];
            int vb = indices[rem[1]];
            int vc = indices[rem[2]];
            if (va != vb && vb != vc && vc != va)
            {
                tris.Add((va, vb, vc));
            }
        }

        return tris;
    }

    private static bool PointInTri2D(
        (double X, double Y) p,
        (double X, double Y) a,
        (double X, double Y) b,
        (double X, double Y) c)
    {
        double s1 = ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));
        double s2 = ((c.X - b.X) * (p.Y - b.Y)) - ((c.Y - b.Y) * (p.X - b.X));
        double s3 = ((a.X - c.X) * (p.Y - c.Y)) - ((a.Y - c.Y) * (p.X - c.X));
        return s1 >= -1e-12 && s2 >= -1e-12 && s3 >= -1e-12;
    }
}
