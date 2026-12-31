using System;
using System.Collections.Generic;
using Sculta.Kernel.Spatial.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Boolean.Internal;

/// <summary>
/// Clips candidate triangles against overlapping cutter planes using
/// stack-inline <see cref="InlineBuffer8{T}"/> buffers and guards against
/// near-parallel grazing splits.
/// </summary>
internal static class GuardedPlaneSplitter
{
    private const double PlaneEps = 1e-7;
    private const double MinAreaSq = 1e-18;
    private const int MaxFragmentsPerTri = 512;

    /// <summary>
    /// Splits a single hit triangle against all overlapping triangles from the
    /// opposing BVH, returning fragments that do not cross any cutter surface.
    /// </summary>
    public static void SplitAgainstCutters(
        in CsgTriangle tri,
        ReadOnlySpan<CsgTriangle> cutters,
        ReadOnlySpan<int> cutterIndices,
        List<CsgTriangle> output)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (cutterIndices.IsEmpty)
        {
            output.Add(tri);
            return;
        }

        var current = new List<CsgTriangle>(8) { tri };
        var next = new List<CsgTriangle>(16);

        for (int ci = 0; ci < cutterIndices.Length; ci++)
        {
            ref readonly CsgTriangle cutter = ref cutters[cutterIndices[ci]];
            Vec3 planeNormal = (cutter.B - cutter.A).Cross(cutter.C - cutter.A);
            double normalLength = planeNormal.Length;
            if (normalLength <= 1e-14)
            {
                continue;
            }

            planeNormal /= normalLength;
            double planeD = planeNormal.Dot(cutter.A);
            Aabb cutterBox = cutter.Bounds.Expand(PlaneEps * 10.0);

            next.Clear();
            for (int i = 0; i < current.Count; i++)
            {
                CsgTriangle fragment = current[i];
                if (!fragment.Bounds.Intersects(cutterBox) ||
                    next.Count >= MaxFragmentsPerTri)
                {
                    next.Add(fragment);
                    continue;
                }

                // Only split when the fragment actually straddles the cutter
                // plane and the triangles are geometrically near each other.
                double da = planeNormal.Dot(fragment.A) - planeD;
                double db = planeNormal.Dot(fragment.B) - planeD;
                double dc = planeNormal.Dot(fragment.C) - planeD;

                bool hasPositive = da > PlaneEps || db > PlaneEps || dc > PlaneEps;
                bool hasNegative = da < -PlaneEps || db < -PlaneEps || dc < -PlaneEps;
                if (!hasPositive || !hasNegative)
                {
                    next.Add(fragment);
                    continue;
                }

                TriData fragmentTriangle = TriData.Create(fragment.A, fragment.B, fragment.C);
                TriData cutterTriangle = TriData.Create(cutter.A, cutter.B, cutter.C);
                if (!TrianglePrimitives.TrianglesIntersect(fragmentTriangle, cutterTriangle, out _))
                {
                    next.Add(fragment);
                    continue;
                }

                SplitTriangleByPlane(fragment, planeNormal, da, db, dc, next);
            }

            (current, next) = (next, current);
        }

        for (int i = 0; i < current.Count; i++)
        {
            output.Add(current[i]);
        }
    }

    private static void SplitTriangleByPlane(
        in CsgTriangle tri,
        Vec3 planeNormal,
        double da,
        double db,
        double dc,
        List<CsgTriangle> destination)
    {
        InlineBuffer8<Vec3> posBuffer = default;
        InlineBuffer8<Vec3> negBuffer = default;
        Span<Vec3> positive = posBuffer;
        Span<Vec3> negative = negBuffer;
        int positiveCount = 0;
        int negativeCount = 0;

        ReadOnlySpan<Vec3> points = [tri.A, tri.B, tri.C];
        ReadOnlySpan<double> distances = [da, db, dc];

        for (int i = 0; i < 3; i++)
        {
            int j = (i + 1) % 3;
            Vec3 p0 = points[i];
            Vec3 p1 = points[j];
            double d0 = distances[i];
            double d1 = distances[j];

            if (d0 >= -PlaneEps)
            {
                positive[positiveCount++] = p0;
            }

            if (d0 <= PlaneEps)
            {
                negative[negativeCount++] = p0;
            }

            bool crosses = (d0 > PlaneEps && d1 < -PlaneEps) ||
                           (d0 < -PlaneEps && d1 > PlaneEps);
            if (crosses)
            {
                double t = d0 / (d0 - d1);
                Vec3 midpoint = Vec3.Lerp(p0, p1, System.Math.Clamp(t, 0.0, 1.0));
                positive[positiveCount++] = midpoint;
                negative[negativeCount++] = midpoint;
            }
        }

        EmitFan(positive[..positiveCount], tri, destination);
        EmitFan(negative[..negativeCount], tri, destination);
    }

    private static void EmitFan(
        ReadOnlySpan<Vec3> polygon,
        in CsgTriangle template,
        List<CsgTriangle> destination)
    {
        if (polygon.Length < 3)
        {
            return;
        }

        Vec3 first = polygon[0];
        for (int i = 1; i < polygon.Length - 1; i++)
        {
            Vec3 second = polygon[i];
            Vec3 third = polygon[i + 1];
            double areaSquared = 0.25 * (second - first).Cross(third - first).LengthSquared;
            if (areaSquared > MinAreaSq)
            {
                destination.Add(template with { A = first, B = second, C = third });
            }
        }
    }
}
