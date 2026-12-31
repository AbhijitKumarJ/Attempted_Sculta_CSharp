using System;
using System.Runtime.CompilerServices;
using Sculta.Primitives.Math;

namespace Sculta.Kernel.Spatial.Internal;

internal readonly record struct TriData(Vec3 A, Vec3 B, Vec3 C, Aabb Bounds, Vec3 Centroid)
{
    public static TriData Create(Vec3 a, Vec3 b, Vec3 c)
    {
        var bounds = new Aabb(
            Vec3.Min(a, Vec3.Min(b, c)),
            Vec3.Max(a, Vec3.Max(b, c)));
        return new TriData(a, b, c, bounds, (a + b + c) * (1.0 / 3.0));
    }
}

/// <summary>
/// Double-precision computational geometry kernels: point-to-triangle and
/// segment-to-segment closest points, triangle distance/intersection, and
/// Van Oosterom–Strackee solid-angle winding.
/// </summary>
internal static class TrianglePrimitives
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double AabbPointDistanceSquared(Aabb box, Vec3 point)
    {
        double dx = point.X < box.Min.X
            ? box.Min.X - point.X
            : (point.X > box.Max.X ? point.X - box.Max.X : 0.0);
        double dy = point.Y < box.Min.Y
            ? box.Min.Y - point.Y
            : (point.Y > box.Max.Y ? point.Y - box.Max.Y : 0.0);
        double dz = point.Z < box.Min.Z
            ? box.Min.Z - point.Z
            : (point.Z > box.Max.Z ? point.Z - box.Max.Z : 0.0);
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double AabbAabbDistanceSquared(Aabb a, Aabb b)
    {
        double dx = a.Max.X < b.Min.X
            ? b.Min.X - a.Max.X
            : (b.Max.X < a.Min.X ? a.Min.X - b.Max.X : 0.0);
        double dy = a.Max.Y < b.Min.Y
            ? b.Min.Y - a.Max.Y
            : (b.Max.Y < a.Min.Y ? a.Min.Y - b.Max.Y : 0.0);
        double dz = a.Max.Z < b.Min.Z
            ? b.Min.Z - a.Max.Z
            : (b.Max.Z < a.Min.Z ? a.Min.Z - b.Max.Z : 0.0);
        return (dx * dx) + (dy * dy) + (dz * dz);
    }

    /// <summary>
    /// Signed solid angle subtended by triangle (a, b, c) at point p using the
    /// exact Van Oosterom–Strackee formula.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double SolidAngle(Vec3 p, Vec3 a, Vec3 b, Vec3 c)
    {
        Vec3 ra = a - p;
        Vec3 rb = b - p;
        Vec3 rc = c - p;

        double la = ra.Length;
        double lb = rb.Length;
        double lc = rc.Length;
        if (la < 1e-15 || lb < 1e-15 || lc < 1e-15)
        {
            return 0.0;
        }

        double numerator = ra.Dot(rb.Cross(rc));
        double denominator =
            (la * lb * lc) +
            (ra.Dot(rb) * lc) +
            (rb.Dot(rc) * la) +
            (rc.Dot(ra) * lb);
        return 2.0 * System.Math.Atan2(numerator, denominator);
    }

    /// <summary>Ericson's Voronoi-region closest point on triangle (a, b, c) to point p.</summary>
    public static Vec3 ClosestPointOnTriangle(Vec3 p, Vec3 a, Vec3 b, Vec3 c)
    {
        Vec3 ab = b - a;
        Vec3 ac = c - a;
        Vec3 ap = p - a;
        double d1 = ab.Dot(ap);
        double d2 = ac.Dot(ap);
        if (d1 <= 0.0 && d2 <= 0.0)
        {
            return a;
        }

        Vec3 bp = p - b;
        double d3 = ab.Dot(bp);
        double d4 = ac.Dot(bp);
        if (d3 >= 0.0 && d4 <= d3)
        {
            return b;
        }

        double vc = (d1 * d4) - (d3 * d2);
        if (vc <= 0.0 && d1 >= 0.0 && d3 <= 0.0)
        {
            double v = d1 / (d1 - d3);
            return a + (ab * v);
        }

        Vec3 cp = p - c;
        double d5 = ab.Dot(cp);
        double d6 = ac.Dot(cp);
        if (d6 >= 0.0 && d5 <= d6)
        {
            return c;
        }

        double vb = (d5 * d2) - (d1 * d6);
        if (vb <= 0.0 && d2 >= 0.0 && d6 <= 0.0)
        {
            double w = d2 / (d2 - d6);
            return a + (ac * w);
        }

        double va = (d3 * d6) - (d5 * d4);
        if (va <= 0.0 && (d4 - d3) >= 0.0 && (d5 - d6) >= 0.0)
        {
            double w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return b + ((c - b) * w);
        }

        double denominator = 1.0 / (va + vb + vc);
        double bv = vb * denominator;
        double bw = vc * denominator;
        return a + (ab * bv) + (ac * bw);
    }

    /// <summary>Closest points between segments [p1, q1] and [p2, q2].</summary>
    public static double SegmentSegmentDistanceSquared(
        Vec3 p1,
        Vec3 q1,
        Vec3 p2,
        Vec3 q2,
        out Vec3 closest1,
        out Vec3 closest2)
    {
        const double Epsilon = 1e-14;
        Vec3 direction1 = q1 - p1;
        Vec3 direction2 = q2 - p2;
        Vec3 offset = p1 - p2;
        double length1Squared = direction1.LengthSquared;
        double length2Squared = direction2.LengthSquared;
        double projection = direction2.Dot(offset);

        double s;
        double t;
        if (length1Squared <= Epsilon && length2Squared <= Epsilon)
        {
            closest1 = p1;
            closest2 = p2;
            return (closest1 - closest2).LengthSquared;
        }

        if (length1Squared <= Epsilon)
        {
            s = 0.0;
            t = System.Math.Clamp(projection / length2Squared, 0.0, 1.0);
        }
        else
        {
            double c = direction1.Dot(offset);
            if (length2Squared <= Epsilon)
            {
                t = 0.0;
                s = System.Math.Clamp(-c / length1Squared, 0.0, 1.0);
            }
            else
            {
                double b = direction1.Dot(direction2);
                double denominator = (length1Squared * length2Squared) - (b * b);
                s = denominator > Epsilon
                    ? System.Math.Clamp(
                        ((b * projection) - (c * length2Squared)) / denominator,
                        0.0,
                        1.0)
                    : 0.0;
                t = ((b * s) + projection) / length2Squared;

                if (t < 0.0)
                {
                    t = 0.0;
                    s = System.Math.Clamp(-c / length1Squared, 0.0, 1.0);
                }
                else if (t > 1.0)
                {
                    t = 1.0;
                    s = System.Math.Clamp((b - c) / length1Squared, 0.0, 1.0);
                }
            }
        }

        closest1 = p1 + (direction1 * s);
        closest2 = p2 + (direction2 * t);
        return (closest1 - closest2).LengthSquared;
    }

    /// <summary>
    /// Minimum squared distance between two 3D triangles: six vertex-triangle
    /// pairs, nine edge-edge pairs, and interior segment intersections.
    /// </summary>
    public static double TriangleTriangleDistanceSquared(
        in TriData first,
        in TriData second,
        out Vec3 bestFirst,
        out Vec3 bestSecond)
    {
        if (TrianglesIntersect(first, second, out Vec3 hitPoint))
        {
            bestFirst = hitPoint;
            bestSecond = hitPoint;
            return 0.0;
        }

        double bestDistanceSquared = double.PositiveInfinity;
        bestFirst = first.A;
        bestSecond = second.A;

        CheckPointTriangle(first.A, second, flip: false, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
        CheckPointTriangle(first.B, second, flip: false, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
        CheckPointTriangle(first.C, second, flip: false, ref bestDistanceSquared, ref bestFirst, ref bestSecond);

        CheckPointTriangle(second.A, first, flip: true, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
        CheckPointTriangle(second.B, first, flip: true, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
        CheckPointTriangle(second.C, first, flip: true, ref bestDistanceSquared, ref bestFirst, ref bestSecond);

        ReadOnlySpan<(Vec3 P, Vec3 Q)> firstEdges =
            [(first.A, first.B), (first.B, first.C), (first.C, first.A)];
        ReadOnlySpan<(Vec3 P, Vec3 Q)> secondEdges =
            [(second.A, second.B), (second.B, second.C), (second.C, second.A)];

        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                double distanceSquared = SegmentSegmentDistanceSquared(
                    firstEdges[i].P,
                    firstEdges[i].Q,
                    secondEdges[j].P,
                    secondEdges[j].Q,
                    out Vec3 closestFirst,
                    out Vec3 closestSecond);
                if (distanceSquared < bestDistanceSquared)
                {
                    bestDistanceSquared = distanceSquared;
                    bestFirst = closestFirst;
                    bestSecond = closestSecond;
                }
            }
        }

        return bestDistanceSquared;
    }

    /// <summary>
    /// Robust segment-against-triangle intersection test using Möller–Trumbore
    /// on all six triangle edges.
    /// </summary>
    public static bool TrianglesIntersect(in TriData first, in TriData second, out Vec3 intersectionPoint)
    {
        if (!first.Bounds.Intersects(second.Bounds, tolerance: 1e-12))
        {
            intersectionPoint = Vec3.Zero;
            return false;
        }

        if (SegmentIntersectsTriangle(first.A, first.B, second, out intersectionPoint) ||
            SegmentIntersectsTriangle(first.B, first.C, second, out intersectionPoint) ||
            SegmentIntersectsTriangle(first.C, first.A, second, out intersectionPoint) ||
            SegmentIntersectsTriangle(second.A, second.B, first, out intersectionPoint) ||
            SegmentIntersectsTriangle(second.B, second.C, first, out intersectionPoint) ||
            SegmentIntersectsTriangle(second.C, second.A, first, out intersectionPoint))
        {
            return true;
        }

        intersectionPoint = Vec3.Zero;
        return false;
    }

    private static void CheckPointTriangle(
        Vec3 point,
        in TriData triangle,
        bool flip,
        ref double bestDistanceSquared,
        ref Vec3 bestFirst,
        ref Vec3 bestSecond)
    {
        Vec3 closest = ClosestPointOnTriangle(point, triangle.A, triangle.B, triangle.C);
        double distanceSquared = (point - closest).LengthSquared;
        if (distanceSquared < bestDistanceSquared)
        {
            bestDistanceSquared = distanceSquared;
            if (!flip)
            {
                bestFirst = point;
                bestSecond = closest;
            }
            else
            {
                bestFirst = closest;
                bestSecond = point;
            }
        }
    }

    private static bool SegmentIntersectsTriangle(Vec3 start, Vec3 end, in TriData triangle, out Vec3 hit)
    {
        const double Epsilon = 1e-12;
        Vec3 direction = end - start;
        Vec3 edge1 = triangle.B - triangle.A;
        Vec3 edge2 = triangle.C - triangle.A;
        Vec3 h = direction.Cross(edge2);
        double determinant = edge1.Dot(h);

        if (System.Math.Abs(determinant) < Epsilon)
        {
            hit = Vec3.Zero;
            return false;
        }

        double inverseDeterminant = 1.0 / determinant;
        Vec3 s = start - triangle.A;
        double u = inverseDeterminant * s.Dot(h);
        if (u < -Epsilon || u > 1.0 + Epsilon)
        {
            hit = Vec3.Zero;
            return false;
        }

        Vec3 q = s.Cross(edge1);
        double v = inverseDeterminant * direction.Dot(q);
        if (v < -Epsilon || u + v > 1.0 + Epsilon)
        {
            hit = Vec3.Zero;
            return false;
        }

        double t = inverseDeterminant * edge2.Dot(q);
        if (t >= -Epsilon && t <= 1.0 + Epsilon)
        {
            hit = start + (direction * System.Math.Clamp(t, 0.0, 1.0));
            return true;
        }

        hit = Vec3.Zero;
        return false;
    }
}
