using System;
using System.Collections.Generic;
using System.Linq;
using Sculta.Kernel.Operations.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Sketch;

/// <summary>2D boolean operation kind.</summary>
public enum BoolOp2d : byte
{
    Union = 0,
    Difference = 1,
    Intersection = 2
}

/// <summary>Corner join style for 2D polygon offsetting.</summary>
public enum JoinStyle2d : byte
{
    Miter = 0,
    Round = 1
}

/// <summary>
/// Pure-C# 2D parametric sketch primitives, corner fillets/chamfers, polygon offsets,
/// exact planar-arrangement 2D booleans, region extrusion, and face-grid clipping
/// (upstream <c>sketch2d.rs</c>).
/// </summary>
public static class Sketch2D
{
    private const int MaxChordSegs = 256;

    public static JoinStyle2d ParseJoinStyle(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "miter" or "sharp" => JoinStyle2d.Miter,
            "round" or "arc" => JoinStyle2d.Round,
            _ => throw new ArgumentException(
                $"offset2d: unknown join '{value}' (expected \"miter\" or \"round\")."),
        };

    public static double SignedArea(IReadOnlyList<Pt2> poly)
    {
        if (poly.Count < 3)
        {
            return 0.0;
        }

        double a2 = 0.0;
        for (int i = 0; i < poly.Count; i++)
        {
            Pt2 p0 = poly[i];
            Pt2 p1 = poly[(i + 1) % poly.Count];
            a2 += (p0.X * p1.Y) - (p1.X * p0.Y);
        }

        return 0.5 * a2;
    }

    public static List<Pt2> CleanLoop(IReadOnlyList<Pt2> pts)
    {
        var output = new List<Pt2>(pts.Count);
        for (int i = 0; i < pts.Count; i++)
        {
            Pt2 p = pts[i];
            if (!p.IsFinite)
            {
                continue;
            }

            if (output.Count > 0 && output[^1].DistanceTo(p) < 1e-9)
            {
                continue;
            }

            output.Add(p);
        }

        while (output.Count >= 2 && output[0].DistanceTo(output[^1]) < 1e-9)
        {
            output.RemoveAt(output.Count - 1);
        }

        return output;
    }

    public static bool PointInLoop(Pt2 p, IReadOnlyList<Pt2> poly)
    {
        bool inside = false;
        int j = poly.Count - 1;
        for (int i = 0; i < poly.Count; i++)
        {
            Pt2 a = poly[i];
            Pt2 b = poly[j];
            bool crosses = (a.Y > p.Y) != (b.Y > p.Y);
            if (crosses)
            {
                double xInt = ((b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y)) + a.X;
                if (p.X < xInt)
                {
                    inside = !inside;
                }
            }

            j = i;
        }

        return inside;
    }

    public static bool PointInRegion(Pt2 p, IReadOnlyList<IReadOnlyList<Pt2>> loops)
    {
        bool inside = false;
        for (int i = 0; i < loops.Count; i++)
        {
            if (PointInLoop(p, loops[i]))
            {
                inside = !inside;
            }
        }

        return inside;
    }

    public static List<Pt2> Rect(double w, double h, Pt2 center = default, double radius = 0.0, int segs = 8)
    {
        if (!double.IsFinite(w) || !double.IsFinite(h) || w <= 0.0 || h <= 0.0)
        {
            throw new ArgumentException($"rect2d: w and h must be > 0 (got w={w}, h={h}).");
        }

        if (!center.IsFinite)
        {
            throw new ArgumentException("rect2d: center must be finite.");
        }

        if (!double.IsFinite(radius) || radius < 0.0)
        {
            throw new ArgumentException($"rect2d: radius must be >= 0 (got {radius}).");
        }

        double hw = 0.5 * w;
        double hh = 0.5 * h;
        var baseLoop = new List<Pt2>(4)
        {
            new(center.X - hw, center.Y - hh),
            new(center.X + hw, center.Y - hh),
            new(center.X + hw, center.Y + hh),
            new(center.X - hw, center.Y + hh),
        };
        return radius > 1e-9 ? Fillet(baseLoop, radius, System.Math.Clamp(segs, 2, MaxChordSegs)) : baseLoop;
    }

    public static List<Pt2> Circle(double r, Pt2 center = default, int segs = 32)
    {
        if (!double.IsFinite(r) || r <= 0.0)
        {
            throw new ArgumentException($"circle2d: r must be > 0 (got {r}).");
        }

        if (!center.IsFinite)
        {
            throw new ArgumentException("circle2d: center must be finite.");
        }

        int n = System.Math.Clamp(segs, 3, MaxChordSegs);
        var pts = new List<Pt2>(n);
        for (int i = 0; i < n; i++)
        {
            double a = (2.0 * System.Math.PI * i) / n;
            pts.Add(new Pt2(center.X + (r * System.Math.Cos(a)), center.Y + (r * System.Math.Sin(a))));
        }

        return pts;
    }

    public static List<Pt2> Ellipse(double rx, double ry, Pt2 center = default, int segs = 32)
    {
        if (!double.IsFinite(rx) || !double.IsFinite(ry) || rx <= 0.0 || ry <= 0.0)
        {
            throw new ArgumentException($"ellipse2d: rx and ry must be > 0 (got rx={rx}, ry={ry}).");
        }

        if (!center.IsFinite)
        {
            throw new ArgumentException("ellipse2d: center must be finite.");
        }

        int n = System.Math.Clamp(segs, 6, MaxChordSegs);
        var pts = new List<Pt2>(n);
        for (int i = 0; i < n; i++)
        {
            double a = (2.0 * System.Math.PI * i) / n;
            pts.Add(new Pt2(center.X + (rx * System.Math.Cos(a)), center.Y + (ry * System.Math.Sin(a))));
        }

        return pts;
    }

    public static List<Pt2> Slot(double length, double width, Pt2 center = default, int segs = 12)
    {
        if (!double.IsFinite(length) || !double.IsFinite(width) || length <= 0.0 || width <= 0.0)
        {
            throw new ArgumentException($"slot2d: length and width must be > 0 (got length={length}, width={width}).");
        }

        if (length + 1e-9 < width)
        {
            throw new ArgumentException($"slot2d: overall length ({length}) must be >= width ({width}).");
        }

        if (!center.IsFinite)
        {
            throw new ArgumentException("slot2d: center must be finite.");
        }

        double r = 0.5 * width;
        double halfStraight = 0.5 * System.Math.Max(length - width, 0.0);
        if (halfStraight <= 1e-9)
        {
            return Circle(r, center, System.Math.Max(segs, 12) * 2);
        }

        int arcSteps = System.Math.Clamp(segs, 4, 64);
        var pts = new List<Pt2>((arcSteps * 2) + 2);
        for (int i = 0; i <= arcSteps; i++)
        {
            double a = (-0.5 * System.Math.PI) + ((System.Math.PI * i) / arcSteps);
            pts.Add(new Pt2(center.X + halfStraight + (r * System.Math.Cos(a)), center.Y + (r * System.Math.Sin(a))));
        }

        for (int i = 0; i <= arcSteps; i++)
        {
            double a = (0.5 * System.Math.PI) + ((System.Math.PI * i) / arcSteps);
            pts.Add(new Pt2(center.X - halfStraight + (r * System.Math.Cos(a)), center.Y + (r * System.Math.Sin(a))));
        }

        return CleanLoop(pts);
    }

    public static List<Pt2> RegPoly(int sides, double r, Pt2 center = default, double rotDeg = 0.0)
    {
        if (sides is < 3 or > 256)
        {
            throw new ArgumentException($"regpoly2d: sides must be in 3..=256 (got {sides}).");
        }

        if (!double.IsFinite(r) || r <= 0.0)
        {
            throw new ArgumentException($"regpoly2d: r must be > 0 (got {r}).");
        }

        if (!center.IsFinite || !double.IsFinite(rotDeg))
        {
            throw new ArgumentException("regpoly2d: center and rot must be finite.");
        }

        double rot = rotDeg * (System.Math.PI / 180.0);
        var pts = new List<Pt2>(sides);
        for (int i = 0; i < sides; i++)
        {
            double a = rot + ((2.0 * System.Math.PI * i) / sides);
            pts.Add(new Pt2(center.X + (r * System.Math.Cos(a)), center.Y + (r * System.Math.Sin(a))));
        }

        return pts;
    }

    public static List<Pt2> Fillet(IReadOnlyList<Pt2> pts, double radius, int segs = 8)
    {
        if (!double.IsFinite(radius) || radius < 0.0)
        {
            throw new ArgumentException($"fillet2d: radius must be >= 0 (got {radius}).");
        }

        List<Pt2> loopPts = CleanLoop(pts);
        int n = loopPts.Count;
        if (n < 3)
        {
            throw new ArgumentException("fillet2d: polygon requires at least 3 distinct vertices.");
        }

        if (radius <= 1e-9)
        {
            return loopPts;
        }

        int arcSegs = System.Math.Clamp(segs, 2, MaxChordSegs);
        var output = new List<Pt2>(n * (arcSegs + 1));

        for (int i = 0; i < n; i++)
        {
            Pt2 prev = loopPts[(i + n - 1) % n];
            Pt2 curr = loopPts[i];
            Pt2 next = loopPts[(i + 1) % n];

            Pt2 v1 = prev - curr;
            Pt2 v2 = next - curr;
            double l1 = v1.Length;
            double l2 = v2.Length;
            if (l1 < 1e-9 || l2 < 1e-9)
            {
                output.Add(curr);
                continue;
            }

            Pt2 u1 = v1 / l1;
            Pt2 u2 = v2 / l2;
            double dot = System.Math.Clamp(u1.Dot(u2), -1.0, 1.0);
            double cross = u1.Cross(u2);
            double angle = System.Math.Acos(dot);
            if (angle < 1e-3 || (System.Math.PI - angle) < 1e-3 || System.Math.Abs(cross) < 1e-9)
            {
                output.Add(curr);
                continue;
            }

            double half = 0.5 * angle;
            double maxT = 0.48 * System.Math.Min(l1, l2);
            double t = System.Math.Min(radius / System.Math.Tan(half), maxT);
            double effR = t * System.Math.Tan(half);
            if (effR <= 1e-9)
            {
                output.Add(curr);
                continue;
            }

            Pt2 t1 = curr + (u1 * t);
            Pt2 t2 = curr + (u2 * t);
            Pt2 b = u1 + u2;
            double bl = b.Length;
            if (bl < 1e-12)
            {
                output.Add(curr);
                continue;
            }

            double distC = effR / System.Math.Sin(half);
            Pt2 center = curr + ((b / bl) * distC);
            double a1 = System.Math.Atan2(t1.Y - center.Y, t1.X - center.X);
            double a2 = System.Math.Atan2(t2.Y - center.Y, t2.X - center.X);
            double sweep = a2 - a1;
            if (sweep > System.Math.PI)
            {
                sweep -= 2.0 * System.Math.PI;
            }
            else if (sweep < -System.Math.PI)
            {
                sweep += 2.0 * System.Math.PI;
            }

            for (int k = 0; k <= arcSegs; k++)
            {
                double a = a1 + ((sweep * k) / arcSegs);
                output.Add(new Pt2(center.X + (effR * System.Math.Cos(a)), center.Y + (effR * System.Math.Sin(a))));
            }
        }

        return CleanLoop(output);
    }

    public static List<Pt2> Chamfer(IReadOnlyList<Pt2> pts, double dist)
    {
        if (!double.IsFinite(dist) || dist < 0.0)
        {
            throw new ArgumentException($"chamfer2d: dist must be >= 0 (got {dist}).");
        }

        List<Pt2> loopPts = CleanLoop(pts);
        int n = loopPts.Count;
        if (n < 3)
        {
            throw new ArgumentException("chamfer2d: polygon requires at least 3 distinct vertices.");
        }

        if (dist <= 1e-9)
        {
            return loopPts;
        }

        var output = new List<Pt2>(n * 2);
        for (int i = 0; i < n; i++)
        {
            Pt2 prev = loopPts[(i + n - 1) % n];
            Pt2 curr = loopPts[i];
            Pt2 next = loopPts[(i + 1) % n];
            Pt2 v1 = prev - curr;
            Pt2 v2 = next - curr;
            double l1 = v1.Length;
            double l2 = v2.Length;
            if (l1 < 1e-9 || l2 < 1e-9)
            {
                output.Add(curr);
                continue;
            }

            double d = System.Math.Min(dist, 0.48 * System.Math.Min(l1, l2));
            output.Add(curr + (v1 * (d / l1)));
            output.Add(curr + (v2 * (d / l2)));
        }

        return CleanLoop(output);
    }

    public static List<List<Pt2>> Offset(
        IReadOnlyList<Pt2> pts,
        double delta,
        JoinStyle2d join = JoinStyle2d.Miter,
        int segs = 8)
    {
        if (!double.IsFinite(delta))
        {
            throw new ArgumentException($"offset2d: delta must be finite (got {delta}).");
        }

        List<Pt2> poly = CleanLoop(pts);
        if (poly.Count < 3 || System.Math.Abs(SignedArea(poly)) <= 1e-12)
        {
            throw new ArgumentException("offset2d: polygon is degenerate.");
        }

        bool wasCw = SignedArea(poly) < 0.0;
        if (wasCw)
        {
            poly.Reverse();
        }

        if (System.Math.Abs(delta) <= 1e-9)
        {
            if (wasCw)
            {
                poly.Reverse();
            }

            return [poly];
        }

        int n = poly.Count;
        var raw = new List<Pt2>(n * 3);
        int arcSegs = System.Math.Clamp(segs, 2, 32);

        static Pt2? EdgeNormal(Pt2 a, Pt2 b)
        {
            Pt2 d = b - a;
            double l = d.Length;
            return l < 1e-12 ? null : new Pt2(d.Y / l, -d.X / l);
        }

        for (int i = 0; i < n; i++)
        {
            Pt2 prev = poly[(i + n - 1) % n];
            Pt2 curr = poly[i];
            Pt2 next = poly[(i + 1) % n];
            Pt2? n1Opt = EdgeNormal(prev, curr);
            Pt2? n2Opt = EdgeNormal(curr, next);
            if (!n1Opt.HasValue || !n2Opt.HasValue)
            {
                continue;
            }

            Pt2 n1 = n1Opt.Value;
            Pt2 n2 = n2Opt.Value;
            Pt2 p1 = curr + (n1 * delta);
            Pt2 p2 = curr + (n2 * delta);
            double cross = n1.Cross(n2);
            bool isOuterCorner = (delta > 0.0 && cross > 1e-5) || (delta < 0.0 && cross < -1e-5);

            if (isOuterCorner && join == JoinStyle2d.Round)
            {
                double a1 = System.Math.Atan2(p1.Y - curr.Y, p1.X - curr.X);
                double a2 = System.Math.Atan2(p2.Y - curr.Y, p2.X - curr.X);
                double sweep = a2 - a1;
                if (delta > 0.0)
                {
                    if (sweep < -1e-9) sweep += 2.0 * System.Math.PI;
                }
                else if (sweep > 1e-9)
                {
                    sweep -= 2.0 * System.Math.PI;
                }

                if (System.Math.Abs(sweep) < 1e-6)
                {
                    raw.Add(p1);
                }
                else
                {
                    double r = System.Math.Abs(delta);
                    int segsHere = (int)System.Math.Clamp(
                        System.Math.Ceiling((System.Math.Abs(sweep) / (0.5 * System.Math.PI)) * arcSegs),
                        1.0,
                        arcSegs);
                    for (int k = 0; k <= segsHere; k++)
                    {
                        double a = a1 + ((sweep * k) / segsHere);
                        raw.Add(new Pt2(curr.X + (r * System.Math.Cos(a)), curr.Y + (r * System.Math.Sin(a))));
                    }
                }
            }
            else
            {
                Pt2 d1 = curr - prev;
                Pt2 d2 = next - curr;
                double denom = d1.Cross(d2);
                if (System.Math.Abs(denom) > 1e-12)
                {
                    double t = (p2 - p1).Cross(d2) / denom;
                    Pt2 miter = p1 + (d1 * t);
                    if (miter.DistanceTo(curr) <= System.Math.Abs(delta) * 4.0)
                    {
                        raw.Add(miter);
                    }
                    else
                    {
                        raw.Add(p1);
                        raw.Add(p2);
                    }
                }
                else
                {
                    raw.Add(p1);
                }
            }
        }

        List<Pt2> cleaned = CleanLoop(raw);
        if (cleaned.Count < 3)
        {
            throw new InvalidOperationException("offset2d: offset collapsed polygon to empty.");
        }

        List<List<Pt2>> loops = ResolveSelfIntersections(cleaned, delta < 0.0, poly, delta);
        if (loops.Count == 0)
        {
            throw new InvalidOperationException("offset2d: offset collapsed polygon to empty.");
        }

        if (wasCw)
        {
            foreach (List<Pt2> lp in loops)
            {
                lp.Reverse();
            }
        }

        return loops;
    }

    public static List<List<Pt2>> Boolean(
        IReadOnlyList<IReadOnlyList<Pt2>> regionA,
        IReadOnlyList<IReadOnlyList<Pt2>> regionB,
        BoolOp2d op)
    {
        List<List<Pt2>> cleanA = FilterRegion(regionA, 1e-12);
        List<List<Pt2>> cleanB = FilterRegion(regionB, 1e-12);
        if (cleanA.Count == 0 && cleanB.Count == 0)
        {
            throw new ArgumentException("boolean2d: both 2D regions are empty.");
        }

        var segs = new List<(Pt2 A, Pt2 B)>();
        foreach (List<Pt2> lp in cleanA.Concat(cleanB))
        {
            for (int i = 0; i < lp.Count; i++)
            {
                segs.Add((lp[i], lp[(i + 1) % lp.Count]));
            }
        }

        List<List<Pt2>> loops = ExtractArrangementLoops(segs, p =>
        {
            bool ia = PointInRegion(p, cleanA);
            bool ib = PointInRegion(p, cleanB);
            return op switch
            {
                BoolOp2d.Union => ia || ib,
                BoolOp2d.Difference => ia && !ib,
                BoolOp2d.Intersection => ia && ib,
                _ => false,
            };
        });

        if (loops.Count == 0)
        {
            throw new InvalidOperationException($"boolean2d ({op}): result is empty.");
        }

        return loops;
    }

    public static PolyMesh ExtrudeRegion(
        IReadOnlyList<IReadOnlyList<Pt2>> loops,
        double z0,
        double z1,
        uint opId = 1)
    {
        if (!double.IsFinite(z0) || !double.IsFinite(z1) || System.Math.Abs(z1 - z0) <= 1e-9)
        {
            throw new ArgumentException($"extrude2d: z0 and z1 must be finite and distinct (got z0={z0}, z1={z1}).");
        }

        double za = System.Math.Min(z0, z1);
        double zb = System.Math.Max(z0, z1);
        List<List<Pt2>> clean = FilterRegion(loops, 1e-10);
        if (clean.Count == 0)
        {
            throw new ArgumentException("extrude2d: no closed non-degenerate 2D contours found.");
        }

        int n = clean.Count;
        double[] areas = new double[n];
        for (int i = 0; i < n; i++)
        {
            areas[i] = System.Math.Abs(SignedArea(clean[i]));
        }

        int[] parent = new int[n];
        Array.Fill(parent, -1);
        for (int i = 0; i < n; i++)
        {
            Pt2 probe = clean[i][0];
            int bestP = -1;
            double bestArea = double.PositiveInfinity;
            for (int j = 0; j < n; j++)
            {
                if (i != j && areas[j] > areas[i] && areas[j] < bestArea && PointInLoop(probe, clean[j]))
                {
                    bestArea = areas[j];
                    bestP = j;
                }
            }

            parent[i] = bestP;
        }

        int[] depthOf = new int[n];
        for (int i = 0; i < n; i++)
        {
            int d = 0;
            int cur = parent[i];
            while (cur >= 0 && d <= n)
            {
                d++;
                cur = parent[cur];
            }

            depthOf[i] = d;
        }

        var builder = new PolyMeshBuilder();
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            if ((depthOf[i] & 1) != 0)
            {
                continue;
            }

            var outer = clean[i].Select(p => (p.X, p.Y)).ToArray();
            var holes = new List<(double X, double Y)[]>();
            for (int j = 0; j < n; j++)
            {
                if (parent[j] == i)
                {
                    holes.Add(clean[j].Select(p => (p.X, p.Y)).ToArray());
                }
            }

            PolyMesh solid = Extrude2DWorker.ExtrudeWithHoles(
                outer, holes, za, zb, materialTemplate: null, materialId: 0, opId: unchecked(opId + (uint)i));
            AppendMesh(builder, solid);
            any = true;
        }

        if (!any)
        {
            throw new InvalidOperationException("extrude2d: no valid outer 2D contours found.");
        }

        return builder.Build();
    }

    public static List<List<Pt2>> ClipGridOnRegion(
        IReadOnlyList<IReadOnlyList<Pt2>> region,
        double? du,
        double? dv,
        double width)
    {
        if (!double.IsFinite(width) || width <= 1e-6)
        {
            throw new ArgumentException($"grid_on: bar width 'w' must be finite and > 0 (got {width}).");
        }

        if (!du.HasValue && !dv.HasValue)
        {
            throw new ArgumentException("grid_on: specify at least one spacing ('du' and/or 'dv').");
        }

        if (du.HasValue && (!double.IsFinite(du.Value) || du.Value <= 1e-6))
        {
            throw new ArgumentException($"grid_on: spacing 'du' must be finite and > 0 (got {du.Value}).");
        }

        if (dv.HasValue && (!double.IsFinite(dv.Value) || dv.Value <= 1e-6))
        {
            throw new ArgumentException($"grid_on: spacing 'dv' must be finite and > 0 (got {dv.Value}).");
        }

        List<List<Pt2>> cleanRegion = FilterRegion(region, 1e-12);
        if (cleanRegion.Count == 0)
        {
            throw new ArgumentException("grid_on: face region is empty or degenerate.");
        }

        double uMin = double.PositiveInfinity, uMax = double.NegativeInfinity;
        double vMin = double.PositiveInfinity, vMax = double.NegativeInfinity;
        foreach (List<Pt2> lp in cleanRegion)
        {
            foreach (Pt2 p in lp)
            {
                uMin = System.Math.Min(uMin, p.X);
                uMax = System.Math.Max(uMax, p.X);
                vMin = System.Math.Min(vMin, p.Y);
                vMax = System.Math.Max(vMax, p.Y);
            }
        }

        double hw = 0.5 * width;
        double span = System.Math.Max(uMax - uMin, System.Math.Max(vMax - vMin, width));
        double pad = (span * 0.05) + width;

        List<double> CollectBars(double? step, double lo, double hi, string label)
        {
            if (!step.HasValue) return [];
            double s = step.Value;
            long k0 = (long)System.Math.Floor((lo - hw) / s);
            long k1 = (long)System.Math.Ceiling((hi + hw) / s);
            long count = (k1 - k0) + 1;
            if (count > 256)
            {
                throw new InvalidOperationException(
                    $"grid_on: {count} '{label}' bars across face exceeds limit (256); increase '{label}'.");
            }

            var centers = new List<double>();
            for (long k = k0; k <= k1; k++)
            {
                double c = k * s;
                if (c + hw > lo + 1e-9 && c - hw < hi - 1e-9)
                {
                    centers.Add(c);
                }
            }

            return centers;
        }

        List<double> uBars = CollectBars(du, uMin, uMax, "du");
        List<double> vBars = CollectBars(dv, vMin, vMax, "dv");
        if (uBars.Count == 0 && vBars.Count == 0)
        {
            return [];
        }

        var segs = new List<(Pt2 A, Pt2 B)>();
        foreach (List<Pt2> lp in cleanRegion)
        {
            for (int i = 0; i < lp.Count; i++)
            {
                segs.Add((lp[i], lp[(i + 1) % lp.Count]));
            }
        }

        double va = vMin - pad;
        double vb = vMax + pad;
        foreach (double uk in uBars)
        {
            segs.Add((new Pt2(uk - hw, va), new Pt2(uk - hw, vb)));
            segs.Add((new Pt2(uk + hw, va), new Pt2(uk + hw, vb)));
        }

        double ua = uMin - pad;
        double ub = uMax + pad;
        foreach (double vj in vBars)
        {
            segs.Add((new Pt2(ua, vj - hw), new Pt2(ub, vj - hw)));
            segs.Add((new Pt2(ua, vj + hw), new Pt2(ub, vj + hw)));
        }

        return ExtractArrangementLoops(segs, p =>
            PointInRegion(p, cleanRegion) &&
            (uBars.Any(uk => System.Math.Abs(p.X - uk) <= hw) ||
             vBars.Any(vj => System.Math.Abs(p.Y - vj) <= hw)));
    }

    private static List<List<Pt2>> FilterRegion(IReadOnlyList<IReadOnlyList<Pt2>> region, double minArea)
    {
        var result = new List<List<Pt2>>(region.Count);
        for (int i = 0; i < region.Count; i++)
        {
            List<Pt2> cleaned = CleanLoop(region[i]);
            if (cleaned.Count >= 3 && System.Math.Abs(SignedArea(cleaned)) > minArea)
            {
                result.Add(cleaned);
            }
        }

        return result;
    }

    private static void AppendMesh(PolyMeshBuilder target, PolyMesh source)
    {
        int vertOffset = target.VertexCount;
        foreach (Vec3 v in source.Vertices)
        {
            target.AddVertex(v);
        }

        ushort matOffset = (ushort)target.MaterialCount;
        foreach (var m in source.Materials)
        {
            target.AddMaterial(m);
        }

        foreach (Face f in source.Faces)
        {
            int[] idx = new int[f.VertexCount];
            for (int i = 0; i < idx.Length; i++)
            {
                idx[i] = f.VertexIndices[i] + vertOffset;
            }

            string? tag = f.Tags.IsDefaultOrEmpty ? null : f.Tags[0];
            target.AddFace(idx, f.OpId, tag, (ushort)(f.MaterialId + matOffset), uvs: f.Uvs, colors: f.Colors);
        }
    }

    private static double DistPtToSeg(Pt2 p, Pt2 a, Pt2 b)
    {
        Pt2 d = b - a;
        double l2 = d.LengthSquared;
        if (l2 < 1e-24)
        {
            return p.DistanceTo(a);
        }

        double t = System.Math.Clamp((p - a).Dot(d) / l2, 0.0, 1.0);
        return p.DistanceTo(a + (d * t));
    }

    private static double MinDistToPolyBoundary(Pt2 p, List<Pt2> poly)
    {
        double best = double.PositiveInfinity;
        for (int i = 0; i < poly.Count; i++)
        {
            double d = DistPtToSeg(p, poly[i], poly[(i + 1) % poly.Count]);
            if (d < best)
            {
                best = d;
            }
        }

        return best;
    }

    private static int WindingNumber(Pt2 p, List<Pt2> poly)
    {
        int wn = 0;
        int n = poly.Count;
        for (int i = 0; i < n; i++)
        {
            Pt2 a = poly[i];
            Pt2 b = poly[(i + 1) % n];
            if (a.Y <= p.Y)
            {
                if (b.Y > p.Y && (b - a).Cross(p - a) > 0.0)
                {
                    wn++;
                }
            }
            else if (b.Y <= p.Y && (b - a).Cross(p - a) < 0.0)
            {
                wn--;
            }
        }

        return wn;
    }

    private static List<List<Pt2>> ResolveSelfIntersections(
        List<Pt2> raw,
        bool inward,
        List<Pt2> origCcw,
        double delta)
    {
        var segs = new List<(Pt2 A, Pt2 B)>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            segs.Add((raw[i], raw[(i + 1) % raw.Count]));
        }

        bool hasCrossing = false;
        for (int i = 0; i < segs.Count && !hasCrossing; i++)
        {
            for (int j = i + 2; j < segs.Count; j++)
            {
                if (i == 0 && j == segs.Count - 1) continue;
                if (SegIntersectionParams(segs[i].A, segs[i].B, segs[j].A, segs[j].B).HasValue)
                {
                    hasCrossing = true;
                    break;
                }
            }
        }

        double absD = System.Math.Abs(delta);
        bool SatisfiesInward(IReadOnlyList<Pt2> lp)
        {
            double minReq = absD * (1.0 - 2e-2);
            for (int i = 0; i < lp.Count; i++)
            {
                Pt2 mid = (lp[i] + lp[(i + 1) % lp.Count]) * 0.5;
                if (!PointInLoop(mid, origCcw) || MinDistToPolyBoundary(mid, origCcw) + 1e-6 < minReq)
                {
                    return false;
                }
            }

            return true;
        }

        if (!hasCrossing && SignedArea(raw) > 1e-10 && (!inward || SatisfiesInward(raw)))
        {
            return [raw];
        }

        List<List<Pt2>> loops = ExtractArrangementLoops(segs, p =>
            inward
                ? PointInLoop(p, origCcw) && WindingNumber(p, raw) > 0 && MinDistToPolyBoundary(p, origCcw) >= absD * 0.98
                : PointInLoop(p, origCcw) || WindingNumber(p, raw) > 0);

        return inward ? loops.Where(SatisfiesInward).ToList() : loops;
    }

    private static (double T, double U)? SegIntersectionParams(Pt2 a0, Pt2 a1, Pt2 b0, Pt2 b1)
    {
        Pt2 r = a1 - a0;
        Pt2 s = b1 - b0;
        double rxs = r.Cross(s);
        if (System.Math.Abs(rxs) < 1e-14)
        {
            return null;
        }

        Pt2 qp = b0 - a0;
        double t = qp.Cross(s) / rxs;
        double u = qp.Cross(r) / rxs;
        if (t is >= -1e-9 and <= 1.0 + 1e-9 && u is >= -1e-9 and <= 1.0 + 1e-9)
        {
            return (System.Math.Clamp(t, 0.0, 1.0), System.Math.Clamp(u, 0.0, 1.0));
        }

        return null;
    }

    private static double? ProjectPtOnSegParam(Pt2 p, Pt2 a, Pt2 b, double eps)
    {
        Pt2 d = b - a;
        double l2 = d.LengthSquared;
        if (l2 < eps * eps)
        {
            return null;
        }

        double t = (p - a).Dot(d) / l2;
        if (t is <= 1e-9 or >= 1.0 - 1e-9)
        {
            return null;
        }

        return p.DistanceTo(a + (d * t)) <= eps ? t : null;
    }

    private static List<List<Pt2>> ExtractArrangementLoops(
        List<(Pt2 A, Pt2 B)> rawSegs,
        Func<Pt2, bool> classify)
    {
        if (rawSegs.Count == 0)
        {
            return [];
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (var (a, b) in rawSegs)
        {
            minX = System.Math.Min(minX, System.Math.Min(a.X, b.X));
            minY = System.Math.Min(minY, System.Math.Min(a.Y, b.Y));
            maxX = System.Math.Max(maxX, System.Math.Max(a.X, b.X));
            maxY = System.Math.Max(maxY, System.Math.Max(a.Y, b.Y));
        }

        double diag = System.Math.Max(System.Math.Sqrt(((maxX - minX) * (maxX - minX)) + ((maxY - minY) * (maxY - minY))), 1e-6);
        double weldEps = diag * 1e-7;
        double probeEps = diag * 1e-5;
        double invWeld = 1.0 / weldEps;

        int n = rawSegs.Count;
        var splits = new List<double>[n];
        for (int i = 0; i < n; i++)
        {
            splits[i] = [0.0, 1.0];
        }

        for (int i = 0; i < n; i++)
        {
            var (a0, a1) = rawSegs[i];
            double aMinX = System.Math.Min(a0.X, a1.X) - weldEps;
            double aMaxX = System.Math.Max(a0.X, a1.X) + weldEps;
            double aMinY = System.Math.Min(a0.Y, a1.Y) - weldEps;
            double aMaxY = System.Math.Max(a0.Y, a1.Y) + weldEps;

            for (int j = i + 1; j < n; j++)
            {
                var (b0, b1) = rawSegs[j];
                if (System.Math.Max(b0.X, b1.X) < aMinX ||
                    System.Math.Min(b0.X, b1.X) > aMaxX ||
                    System.Math.Max(b0.Y, b1.Y) < aMinY ||
                    System.Math.Min(b0.Y, b1.Y) > aMaxY)
                {
                    continue;
                }

                var hit = SegIntersectionParams(a0, a1, b0, b1);
                if (hit.HasValue)
                {
                    splits[i].Add(hit.Value.T);
                    splits[j].Add(hit.Value.U);
                }
                else
                {
                    if (ProjectPtOnSegParam(b0, a0, a1, weldEps) is double t0) splits[i].Add(t0);
                    if (ProjectPtOnSegParam(b1, a0, a1, weldEps) is double t1) splits[i].Add(t1);
                    if (ProjectPtOnSegParam(a0, b0, b1, weldEps) is double u0) splits[j].Add(u0);
                    if (ProjectPtOnSegParam(a1, b0, b1, weldEps) is double u1) splits[j].Add(u1);
                }
            }
        }

        var verts = new List<Pt2>();
        var vmap = new Dictionary<(int, int), int>(IntPairComparer.Instance);

        int GetVert(Pt2 p)
        {
            int qx = (int)System.Math.Round(p.X * invWeld);
            int qy = (int)System.Math.Round(p.Y * invWeld);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (vmap.TryGetValue((qx + dx, qy + dy), out int idx) &&
                        verts[idx].DistanceTo(p) <= weldEps * 2.0)
                    {
                        return idx;
                    }
                }
            }

            int created = verts.Count;
            verts.Add(p);
            vmap[(qx, qy)] = created;
            return created;
        }

        var undirEdges = new SortedSet<(int U, int V)>();
        for (int i = 0; i < n; i++)
        {
            List<double> ts = splits[i];
            ts.Sort();
            var (a, b) = rawSegs[i];
            for (int k = 0; k + 1 < ts.Count; k++)
            {
                if (ts[k + 1] - ts[k] < 1e-10) continue;
                Pt2 p0 = Pt2.Lerp(a, b, ts[k]);
                Pt2 p1 = Pt2.Lerp(a, b, ts[k + 1]);
                int u = GetVert(p0);
                int v = GetVert(p1);
                if (u != v)
                {
                    undirEdges.Add(u < v ? (u, v) : (v, u));
                }
            }
        }

        var dirEdges = new List<(int U, int V)>();
        foreach (var (u, v) in undirEdges)
        {
            Pt2 pu = verts[u];
            Pt2 pv = verts[v];
            Pt2 d = pv - pu;
            double len = d.Length;
            if (len < weldEps) continue;
            double step = System.Math.Min(probeEps, len * 0.25);
            var nrm = new Pt2(-d.Y / len, d.X / len);
            Pt2 mid = (pu + pv) * 0.5;
            bool leftIn = classify(mid + (nrm * step));
            bool rightIn = classify(mid - (nrm * step));
            if (leftIn && !rightIn) dirEdges.Add((u, v));
            else if (rightIn && !leftIn) dirEdges.Add((v, u));
        }

        if (dirEdges.Count == 0)
        {
            return [];
        }

        var outgoing = new Dictionary<int, List<int>>();
        for (int ei = 0; ei < dirEdges.Count; ei++)
        {
            int u = dirEdges[ei].U;
            if (!outgoing.TryGetValue(u, out List<int>? list))
            {
                list = [];
                outgoing[u] = list;
            }

            list.Add(ei);
        }

        bool[] used = new bool[dirEdges.Count];
        var loops = new List<List<Pt2>>();

        for (int startE = 0; startE < dirEdges.Count; startE++)
        {
            if (used[startE]) continue;
            var cycle = new List<Pt2>();
            int curE = startE;
            int startV = dirEdges[startE].U;
            bool closed = false;

            for (int step = 0; step <= dirEdges.Count; step++)
            {
                if (used[curE]) break;
                used[curE] = true;
                var (u, v) = dirEdges[curE];
                cycle.Add(verts[u]);
                if (v == startV)
                {
                    closed = true;
                    break;
                }

                if (!outgoing.TryGetValue(v, out List<int>? cands)) break;
                double inAng = System.Math.Atan2(verts[u].Y - verts[v].Y, verts[u].X - verts[v].X);
                int bestE = -1;
                double bestTurn = double.PositiveInfinity;
                foreach (int ce in cands)
                {
                    if (used[ce]) continue;
                    int w = dirEdges[ce].V;
                    double outAng = System.Math.Atan2(verts[w].Y - verts[v].Y, verts[w].X - verts[v].X);
                    double turn = outAng - inAng;
                    while (turn <= 0.0) turn += 2.0 * System.Math.PI;
                    if (turn < bestTurn)
                    {
                        bestTurn = turn;
                        bestE = ce;
                    }
                }

                if (bestE < 0) break;
                curE = bestE;
            }

            if (closed)
            {
                List<Pt2> cleaned = CleanLoop(cycle);
                if (cleaned.Count >= 3 && System.Math.Abs(SignedArea(cleaned)) > diag * diag * 1e-10)
                {
                    loops.Add(cleaned);
                }
            }
        }

        loops.Sort(static (a, b) =>
        {
            double sa = SignedArea(a);
            double sb = SignedArea(b);
            bool aOuter = sa > 0.0;
            bool bOuter = sb > 0.0;
            int cmp = bOuter.CompareTo(aOuter);
            return cmp != 0 ? cmp : System.Math.Abs(sb).CompareTo(System.Math.Abs(sa));
        });
        return loops;
    }
}
