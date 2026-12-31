using System;
using System.Collections.Generic;
using Sculta.Kernel.Spatial.Internal;
using Sculta.Primitives.Math;

namespace Sculta.Kernel.Boolean.Internal;

/// <summary>
/// Exact per-triangle arrangement split using <see cref="ConstrainedDelaunay"/>:
/// intersects each hit triangle against opposing triangles with bit-identical
/// lexicographically ordered edge points, triangulates only the exact segments
/// (plus graded edge Steiner points), classifies each region once, and falls
/// back to <see cref="GuardedPlaneSplitter"/> whenever a case is outside what
/// it proves exact. Port of <c>split_tri_arrangement</c> in
/// <c>sculta-core/src/boolean.rs</c>.
/// </summary>
internal static class ExactTriangleSplitter
{
    internal const double PlaneEps = 1e-7;
    internal const double ArrMerge = 1e-6;
    internal const double ArrOnLine = 1e-9;
    internal const int ArrMaxPoints = 192;
    internal const double ArrMinSin = 0.05;
    internal const double ArrGrade = 4.0;
    internal const int ArrMaxEdgePieces = 32;
    private const double CoplanarNormalCos = 1.0 - 1e-6;
    private const double CoplanarPlaneDist = 1e-5;
    private const double CoplanarEdgeDistSq = 1e-14;

    private readonly record struct OrderItem(bool Interior, int Slot, Vec3 Point, int OriginalIndex);

    /// <summary>
    /// Computes deterministic edge-subdivision points along edges of <paramref name="tri"/>
    /// longer than <paramref name="splitLen"/> that overlap <paramref name="near"/>.
    /// </summary>
    public static void ComputeLongEdgePoints(
        in CsgTriangle tri,
        double splitLen,
        in Aabb near,
        List<Vec3> output)
    {
        output.Clear();
        if (!double.IsFinite(splitLen) || splitLen <= 0.0)
        {
            return;
        }

        Vec3 a0 = tri.A;
        Vec3 a1 = tri.B;
        Vec3 a2 = tri.C;

        AddEdgePoints(a0, a1, splitLen, near, output);
        AddEdgePoints(a1, a2, splitLen, near, output);
        AddEdgePoints(a2, a0, splitLen, near, output);
    }

    /// <summary>
    /// Attempts to split (or emit whole) <paramref name="tri"/> via exact CDT
    /// arrangement. Returns <c>false</c> (emitting nothing) if the caller should
    /// fall back to <see cref="GuardedPlaneSplitter"/>.
    /// </summary>
    public static bool TrySplitTriangle(
        in CsgTriangle tri,
        ReadOnlySpan<int> candidateIndices,
        ReadOnlySpan<CsgTriangle> opposingTriangles,
        TriangleBvh opposingBvh,
        BoolOp operation,
        bool fromTool,
        double splitLen,
        in Aabb opposingRootBox,
        List<CsgTriangle> output,
        List<(Vec3 P, Vec3 Q)> segs,
        List<int> coplanarCandidates,
        List<Vec3> steiner,
        CdtScratch scratch)
    {
        Vec3 normal = (tri.B - tri.A).Cross(tri.C - tri.A);
        double normalLen = normal.Length;
        if (normalLen < 1e-13 || !double.IsFinite(normalLen))
        {
            return false;
        }

        normal /= normalLen;
        double planeW = normal.Dot(tri.A);

        if (!CollectArrangementSegments(tri, normal, planeW, candidateIndices, opposingTriangles, segs, coplanarCandidates))
        {
            return false;
        }

        ComputeLongEdgePoints(tri, splitLen, opposingRootBox, steiner);

        if (segs.Count == 0)
        {
            Vec3 centroid = tri.Centroid;
            PointRelation relation = ClassifyPoint(centroid, normal, opposingTriangles, opposingBvh, coplanarCandidates);
            if (coplanarCandidates.Count > 0)
            {
                if (ClassifyPoint(Vec3.Lerp(centroid, tri.A, 0.9), normal, opposingTriangles, opposingBvh, coplanarCandidates) != relation ||
                    ClassifyPoint(Vec3.Lerp(centroid, tri.B, 0.9), normal, opposingTriangles, opposingBvh, coplanarCandidates) != relation ||
                    ClassifyPoint(Vec3.Lerp(centroid, tri.C, 0.9), normal, opposingTriangles, opposingBvh, coplanarCandidates) != relation)
                {
                    return false;
                }
            }

            if (GeneralizedWindingClassifier.ShouldKeep(operation, fromTool, relation, out bool flip))
            {
                EmitWholeTriangle(tri, steiner, flip, fromTool, operation, output, scratch);
            }

            return true;
        }

        if (!BuildArrangementCdt(tri, normal, segs, steiner, scratch))
        {
            return false;
        }

        int nt = scratch.Cdt.Tris.Count;
        int nRegions = scratch.ComputeRegions();
        scratch.Rep.Clear();
        for (int r = 0; r < nRegions; r++)
        {
            scratch.Rep.Add((-1.0, 0));
        }

        for (int ti = 0; ti < nt; ti++)
        {
            double a2 = scratch.Cdt.Area2(ti);
            int region = scratch.Label[ti];
            if (a2 > scratch.Rep[region].Area2)
            {
                scratch.Rep[region] = (a2, ti);
            }
        }

        scratch.Keep.Clear();
        for (int r = 0; r < nRegions; r++)
        {
            int ti = scratch.Rep[r].TriIndex;
            Int3 t = scratch.Cdt.Tris[ti];
            Vec3 c = (scratch.Pts3[t.V0] + scratch.Pts3[t.V1] + scratch.Pts3[t.V2]) * (1.0 / 3.0);
            PointRelation relation = ClassifyPoint(c, normal, opposingTriangles, opposingBvh, coplanarCandidates);
            if (GeneralizedWindingClassifier.ShouldKeep(operation, fromTool, relation, out bool flip))
            {
                scratch.Keep.Add(flip ? (sbyte)1 : (sbyte)0);
            }
            else
            {
                scratch.Keep.Add(-1);
            }
        }

        for (int ti = 0; ti < nt; ti++)
        {
            sbyte decision = scratch.Keep[scratch.Label[ti]];
            if (decision < 0)
            {
                continue;
            }

            Int3 t = scratch.Cdt.Tris[ti];
            EmitTriangle(
                tri,
                scratch.Pts3[t.V0],
                scratch.Pts3[t.V1],
                scratch.Pts3[t.V2],
                flip: decision == 1,
                fromTool,
                operation,
                output);
        }

        return true;
    }

    /// <summary>
    /// Emits a non-intersecting triangle, subdivided at <paramref name="steiner"/>
    /// points when present so neighbor edges stay graded without T-junctions.
    /// </summary>
    public static void EmitWholeTriangle(
        in CsgTriangle tri,
        List<Vec3> steiner,
        bool flip,
        bool fromTool,
        BoolOp operation,
        List<CsgTriangle> output,
        CdtScratch scratch)
    {
        if (steiner.Count > 0)
        {
            Vec3 normal = (tri.B - tri.A).Cross(tri.C - tri.A);
            double len = normal.Length;
            if (len >= 1e-13 && double.IsFinite(len))
            {
                normal /= len;
                if (BuildArrangementCdt(tri, normal, Array.Empty<(Vec3, Vec3)>(), steiner, scratch))
                {
                    for (int ti = 0; ti < scratch.Cdt.Tris.Count; ti++)
                    {
                        Int3 t = scratch.Cdt.Tris[ti];
                        EmitTriangle(
                            tri,
                            scratch.Pts3[t.V0],
                            scratch.Pts3[t.V1],
                            scratch.Pts3[t.V2],
                            flip,
                            fromTool,
                            operation,
                            output);
                    }

                    return;
                }
            }
        }

        EmitTriangle(tri, tri.A, tri.B, tri.C, flip, fromTool, operation, output);
    }

    private static void EmitTriangle(
        in CsgTriangle template,
        Vec3 a,
        Vec3 b,
        Vec3 c,
        bool flip,
        bool fromTool,
        BoolOp operation,
        List<CsgTriangle> output)
    {
        CsgTriangle emitted = flip
            ? template with { A = a, B = c, C = b, Surface = template.Surface?.Flipped() }
            : template with { A = a, B = b, C = c };

        if (fromTool && operation == BoolOp.Difference && !emitted.Tags.Contains("hole"))
        {
            emitted = emitted with { Tags = emitted.Tags.Add("hole") };
        }

        output.Add(emitted);
    }

    private static void AddEdgePoints(
        Vec3 a,
        Vec3 b,
        double splitLen,
        in Aabb near,
        List<Vec3> output)
    {
        double len = (b - a).Length;
        if (len <= splitLen || double.IsNaN(len))
        {
            return;
        }

        var eb = new Aabb(Vec3.Min(a, b), Vec3.Max(a, b));
        if (!eb.Intersects(near, tolerance: 1e-5))
        {
            return;
        }

        int n = System.Math.Min((int)System.Math.Ceiling(len / splitLen), ArrMaxEdgePieces);
        (Vec3 p, Vec3 q) = CompareLex(a, b) <= 0 ? (a, b) : (b, a);
        Vec3 delta = q - p;
        for (int i = 1; i < n; i++)
        {
            output.Add(p + (delta * (i / (double)n)));
        }
    }

    private static bool CollectArrangementSegments(
        in CsgTriangle t,
        Vec3 tNormal,
        double tW,
        ReadOnlySpan<int> candidateIndices,
        ReadOnlySpan<CsgTriangle> opposingTriangles,
        List<(Vec3 P, Vec3 Q)> segs,
        List<int> coplanarCandidates)
    {
        segs.Clear();
        coplanarCandidates.Clear();

        for (int i = 0; i < candidateIndices.Length; i++)
        {
            int ci = candidateIndices[i];
            ref readonly CsgTriangle tb = ref opposingTriangles[ci];
            Vec3 tbNormal = (tb.B - tb.A).Cross(tb.C - tb.A);
            double tbLen = tbNormal.Length;
            if (tbLen < 1e-13 || !double.IsFinite(tbLen))
            {
                continue;
            }

            tbNormal /= tbLen;
            double tbW = tbNormal.Dot(tb.A);

            double d0 = tNormal.Dot(tb.A) - tW;
            double d1 = tNormal.Dot(tb.B) - tW;
            double d2 = tNormal.Dot(tb.C) - tW;
            if ((d0 > PlaneEps && d1 > PlaneEps && d2 > PlaneEps) ||
                (d0 < -PlaneEps && d1 < -PlaneEps && d2 < -PlaneEps))
            {
                continue;
            }

            if (System.Math.Abs(tNormal.Dot(tbNormal)) > CoplanarNormalCos)
            {
                if (System.Math.Abs(d0) > PlaneEps ||
                    System.Math.Abs(d1) > PlaneEps ||
                    System.Math.Abs(d2) > PlaneEps)
                {
                    return false;
                }

                if (CoplanarTrisOverlap(t, tNormal, tb))
                {
                    coplanarCandidates.Add(ci);
                }

                continue;
            }

            double e0 = tbNormal.Dot(t.A) - tbW;
            double e1 = tbNormal.Dot(t.B) - tbW;
            double e2 = tbNormal.Dot(t.C) - tbW;
            if ((e0 > PlaneEps && e1 > PlaneEps && e2 > PlaneEps) ||
                (e0 < -PlaneEps && e1 < -PlaneEps && e2 < -PlaneEps))
            {
                continue;
            }

            Vec3 dir = tNormal.Cross(tbNormal);
            double dl = dir.Length;
            if (dl < ArrMinSin)
            {
                return false;
            }

            dir /= dl;
            if (!PlaneMeetExtent(e0, e1, e2, dir.Dot(t.A), dir.Dot(t.B), dir.Dot(t.C), out double alo, out int alr, out double ahi, out int ahr))
            {
                continue;
            }

            if (!PlaneMeetExtent(d0, d1, d2, dir.Dot(tb.A), dir.Dot(tb.B), dir.Dot(tb.C), out double blo, out int blr, out double bhi, out int bhr))
            {
                continue;
            }

            double loT = System.Math.Max(alo, blo);
            double hiT = System.Math.Min(ahi, bhi);
            if (hiT - loT <= 1e-12)
            {
                continue;
            }

            if (hiT - loT <= 0.5 * ArrMerge)
            {
                return false;
            }

            Vec3 loP = alo >= blo
                ? PlaneMeetPoint(t.A, t.B, t.C, e0, e1, e2, alr)
                : PlaneMeetPoint(tb.A, tb.B, tb.C, d0, d1, d2, blr);
            Vec3 hiP = ahi <= bhi
                ? PlaneMeetPoint(t.A, t.B, t.C, e0, e1, e2, ahr)
                : PlaneMeetPoint(tb.A, tb.B, tb.C, d0, d1, d2, bhr);

            if ((hiP - loP).Length <= ArrMerge)
            {
                return false;
            }

            segs.Add((loP, hiP));
        }

        return true;
    }

    private static bool PlaneMeetExtent(
        double d0, double d1, double d2,
        double pv0, double pv1, double pv2,
        out double lo, out int loRef,
        out double hi, out int hiRef)
    {
        lo = double.PositiveInfinity;
        loRef = 0;
        hi = double.NegativeInfinity;
        hiRef = 0;

        Span<double> d = stackalloc double[3] { d0, d1, d2 };
        Span<double> pv = stackalloc double[3] { pv0, pv1, pv2 };

        for (int i = 0; i < 3; i++)
        {
            if (System.Math.Abs(d[i]) <= PlaneEps)
            {
                if (pv[i] < lo)
                {
                    lo = pv[i];
                    loRef = i;
                }

                if (pv[i] > hi)
                {
                    hi = pv[i];
                    hiRef = i;
                }
            }

            int j = (i + 1) % 3;
            double di = d[i];
            double dj = d[j];
            if ((di > PlaneEps && dj < -PlaneEps) || (di < -PlaneEps && dj > PlaneEps))
            {
                double t = pv[i] + ((pv[j] - pv[i]) * (di / (di - dj)));
                if (t < lo)
                {
                    lo = t;
                    loRef = 3 + i;
                }

                if (t > hi)
                {
                    hi = t;
                    hiRef = 3 + i;
                }
            }
        }

        return lo <= hi;
    }

    private static Vec3 PlaneMeetPoint(
        Vec3 v0, Vec3 v1, Vec3 v2,
        double d0, double d1, double d2,
        int r)
    {
        if (r == 0)
        {
            return v0;
        }

        if (r == 1)
        {
            return v1;
        }

        if (r == 2)
        {
            return v2;
        }

        int i = r - 3;
        Vec3 vi = i == 0 ? v0 : (i == 1 ? v1 : v2);
        Vec3 vj = i == 0 ? v1 : (i == 1 ? v2 : v0);
        double di = i == 0 ? d0 : (i == 1 ? d1 : d2);
        double dj = i == 0 ? d1 : (i == 1 ? d2 : d0);

        (Vec3 p, Vec3 q, double dp, double dq) = CompareLex(vi, vj) <= 0
            ? (vi, vj, di, dj)
            : (vj, vi, dj, di);

        double s = System.Math.Clamp(dp / (dp - dq), 0.0, 1.0);
        return Vec3.Lerp(p, q, s);
    }

    private static bool BuildArrangementCdt(
        in CsgTriangle t,
        Vec3 n,
        IReadOnlyList<(Vec3 P, Vec3 Q)> segs,
        List<Vec3> steiner,
        CdtScratch scratch)
    {
        double axAbs = System.Math.Abs(n.X);
        double ayAbs = System.Math.Abs(n.Y);
        double azAbs = System.Math.Abs(n.Z);
        int ax;
        int ay;
        double sgn;
        if (axAbs >= ayAbs && axAbs >= azAbs)
        {
            ax = 1;
            ay = 2;
            sgn = n.X;
        }
        else if (ayAbs >= azAbs)
        {
            ax = 2;
            ay = 0;
            sgn = n.Y;
        }
        else
        {
            ax = 0;
            ay = 1;
            sgn = n.Z;
        }

        Vec2 To2(Vec3 p)
        {
            double u = ax == 0 ? p.X : (ax == 1 ? p.Y : p.Z);
            double v = ay == 0 ? p.X : (ay == 1 ? p.Y : p.Z);
            return new Vec2(sgn < 0.0 ? -u : u, v);
        }

        Vec3 e0 = t.B - t.A;
        Vec3 e1 = t.C - t.B;
        Vec3 e2 = t.A - t.C;
        double l0 = e0.Length;
        double l1 = e1.Length;
        double l2 = e2.Length;
        double maxEdge = System.Math.Max(l0, System.Math.Max(l1, l2));
        if (maxEdge < 1e-5)
        {
            return false;
        }

        if (!scratch.Cdt.Reset(To2(t.A), To2(t.B), To2(t.C), ArrOnLine))
        {
            return false;
        }

        scratch.Pts3.Clear();
        scratch.Pts3.Add(t.A);
        scratch.Pts3.Add(t.B);
        scratch.Pts3.Add(t.C);

        var ends = new List<(Vec3 Pos, int Vi)>(3 + steiner.Count + (segs.Count * 2))
        {
            (t.A, 0),
            (t.B, 1),
            (t.C, 2)
        };

        double invL0Sq = 1.0 / System.Math.Max(l0 * l0, 1e-300);
        double invL1Sq = 1.0 / System.Math.Max(l1 * l1, 1e-300);
        double invL2Sq = 1.0 / System.Math.Max(l2 * l2, 1e-300);
        const double onLineSq = ArrOnLine * ArrOnLine;

        Vec3 ta = t.A;
        Vec3 tb = t.B;
        Vec3 tc = t.C;
        bool IsInterior(Vec3 p)
        {
            return ((p - ta).Cross(e0).LengthSquared * invL0Sq > onLineSq) &&
                ((p - tb).Cross(e1).LengthSquared * invL1Sq > onLineSq) &&
                ((p - tc).Cross(e2).LengthSquared * invL2Sq > onLineSq);
        }

        var order = new List<OrderItem>(steiner.Count + (segs.Count * 2));
        int ord = 0;
        for (int i = 0; i < steiner.Count; i++)
        {
            order.Add(new OrderItem(Interior: false, Slot: 0, steiner[i], ord++));
        }

        for (int si = 0; si < segs.Count; si++)
        {
            int b = (2 * si) + 1;
            Vec3 p = segs[si].P;
            Vec3 q = segs[si].Q;
            order.Add(new OrderItem(IsInterior(p), b, p, ord++));
            order.Add(new OrderItem(IsInterior(q), b + 1, q, ord++));
        }

        // Boundary points first, then interior points; preserve original order on ties.
        order.Sort(static (x, y) =>
        {
            int byInt = x.Interior.CompareTo(y.Interior);
            return byInt != 0 ? byInt : x.OriginalIndex.CompareTo(y.OriginalIndex);
        });

        int[] segIdx = segs.Count == 0 ? Array.Empty<int>() : new int[segs.Count * 2];
        Array.Fill(segIdx, CdtScratch.None);

        const double mergeSq = ArrMerge * ArrMerge;
        for (int oi = 0; oi < order.Count; oi++)
        {
            OrderItem item = order[oi];
            int existingVi = CdtScratch.None;
            for (int ei = 0; ei < ends.Count; ei++)
            {
                if ((ends[ei].Pos - item.Point).LengthSquared <= mergeSq)
                {
                    existingVi = ends[ei].Vi;
                    break;
                }
            }

            if (existingVi != CdtScratch.None)
            {
                if (item.Slot > 0)
                {
                    segIdx[item.Slot - 1] = existingVi;
                }

                continue;
            }

            if (scratch.Cdt.Points.Count >= ArrMaxPoints)
            {
                return false;
            }

            if (!scratch.Cdt.Insert(To2(item.Point), out int vi))
            {
                return false;
            }

            if (vi == scratch.Pts3.Count)
            {
                scratch.Pts3.Add(item.Point);
            }
            else if (vi > scratch.Pts3.Count)
            {
                return false;
            }

            ends.Add((item.Point, vi));
            if (item.Slot > 0)
            {
                segIdx[item.Slot - 1] = vi;
            }
        }

        for (int si = 0; si < segs.Count; si++)
        {
            int a = segIdx[2 * si];
            int b = segIdx[(2 * si) + 1];
            if (a == CdtScratch.None || b == CdtScratch.None)
            {
                return false;
            }

            if (a != b && !scratch.Constrain(a, b))
            {
                return false;
            }
        }

        int nt = scratch.Cdt.Tris.Count;
        double areaSum = 0.0;
        for (int ti = 0; ti < nt; ti++)
        {
            double a2 = scratch.Cdt.Area2(ti);
            if (a2 <= 0.0 || double.IsNaN(a2))
            {
                return false;
            }

            areaSum += a2;
        }

        double total = scratch.Cdt.Area2OfCorners();
        double err = System.Math.Abs(areaSum - total);
        if (err > 1e-9 * System.Math.Abs(total) || double.IsNaN(err))
        {
            return false;
        }

        // Intersection curves end only on the triangle boundary: an interior
        // vertex with odd constraint degree is a dangling curve.
        scratch.Deg.Clear();
        for (int vi = 0; vi < scratch.Cdt.Points.Count; vi++)
        {
            scratch.Deg.Add(0);
        }

        for (int ti = 0; ti < nt; ti++)
        {
            Bool3 fx = scratch.Cdt.Fixed[ti];
            Int3 tri = scratch.Cdt.Tris[ti];
            for (int k = 0; k < 3; k++)
            {
                if (fx[k])
                {
                    scratch.Deg[tri[(k + 1) % 3]]++;
                    scratch.Deg[tri[(k + 2) % 3]]++;
                }
            }
        }

        for (int vi = 3; vi < scratch.Deg.Count; vi++)
        {
            if (((scratch.Deg[vi] / 2) % 2) == 1 && IsInterior(scratch.Pts3[vi]))
            {
                return false;
            }
        }

        return true;
    }

    private static PointRelation ClassifyPoint(
        Vec3 p,
        Vec3 normal,
        ReadOnlySpan<CsgTriangle> opposingTriangles,
        TriangleBvh opposingBvh,
        List<int> coplanarCandidates)
    {
        for (int i = 0; i < coplanarCandidates.Count; i++)
        {
            ref readonly CsgTriangle tb = ref opposingTriangles[coplanarCandidates[i]];
            Vec3 tbNormal = (tb.B - tb.A).Cross(tb.C - tb.A);
            double tbLen = tbNormal.Length;
            if (tbLen < 1e-13)
            {
                continue;
            }

            tbNormal /= tbLen;
            double dn = normal.Dot(tbNormal);
            if (System.Math.Abs(dn) > CoplanarNormalCos &&
                System.Math.Abs(tbNormal.Dot(p - tb.A)) < CoplanarPlaneDist &&
                PointInTri3D(p, tb, tbNormal))
            {
                return dn > 0.0 ? PointRelation.CoplanarSame : PointRelation.CoplanarOpposite;
            }
        }

        return opposingBvh.ContainsPoint(p) ? PointRelation.Inside : PointRelation.Outside;
    }

    private static bool PointInTri3D(Vec3 p, in CsgTriangle t, Vec3 normal)
    {
        Vec3 e0 = t.B - t.A;
        Vec3 e1 = t.C - t.B;
        Vec3 e2 = t.A - t.C;
        double c0 = e0.Cross(p - t.A).Dot(normal);
        double c1 = e1.Cross(p - t.B).Dot(normal);
        double c2 = e2.Cross(p - t.C).Dot(normal);
        if (c0 >= 0.0 && c1 >= 0.0 && c2 >= 0.0)
        {
            return true;
        }

        Vec3 q = p - (normal * normal.Dot(p - t.A));
        return DistSqToSegment(q, t.A, e0) <= CoplanarEdgeDistSq ||
            DistSqToSegment(q, t.B, e1) <= CoplanarEdgeDistSq ||
            DistSqToSegment(q, t.C, e2) <= CoplanarEdgeDistSq;
    }

    private static double DistSqToSegment(Vec3 q, Vec3 a, Vec3 e)
    {
        double s = System.Math.Clamp((q - a).Dot(e) / System.Math.Max(e.LengthSquared, 1e-300), 0.0, 1.0);
        return (q - (a + (e * s))).LengthSquared;
    }

    private static bool CoplanarTrisOverlap(in CsgTriangle ta, Vec3 n, in CsgTriangle tb)
    {
        return CheckSepAxes(ta, tb, n) && CheckSepAxes(tb, ta, n);
    }

    private static bool CheckSepAxes(in CsgTriangle p, in CsgTriangle q, Vec3 n)
    {
        for (int i = 0; i < 3; i++)
        {
            Vec3 a = i == 0 ? p.A : (i == 1 ? p.B : p.C);
            Vec3 b = i == 0 ? p.B : (i == 1 ? p.C : p.A);
            Vec3 c = i == 0 ? p.C : (i == 1 ? p.A : p.B);
            Vec3 en = (b - a).Cross(n);
            if (en.Dot(c - a) > 0.0)
            {
                en = -en;
            }

            double l = en.Length;
            if (l < 1e-12)
            {
                continue;
            }

            en /= l;
            double w = en.Dot(a);
            if ((en.Dot(q.A) - w) > PlaneEps &&
                (en.Dot(q.B) - w) > PlaneEps &&
                (en.Dot(q.C) - w) > PlaneEps)
            {
                return false;
            }
        }

        return true;
    }

    private static int CompareLex(Vec3 a, Vec3 b)
    {
        int byX = a.X.CompareTo(b.X);
        if (byX != 0)
        {
            return byX;
        }

        int byY = a.Y.CompareTo(b.Y);
        return byY != 0 ? byY : a.Z.CompareTo(b.Z);
    }
}
