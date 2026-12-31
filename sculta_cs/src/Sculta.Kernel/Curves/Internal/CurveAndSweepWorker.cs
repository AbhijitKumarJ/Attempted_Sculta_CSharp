using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Operations.Internal;
using Sculta.Kernel.Primitives.Builders;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Curves.Internal;

/// <summary>
/// De Casteljau Bézier evaluation, clamped Cox-de Boor NURBS evaluation,
/// hole-bridged 2D extrusion, and tapered/twisted parallel-transport sweeps.
/// </summary>
internal static class CurveAndSweepWorker
{
    public static ImmutableArray<Vec3> EvaluateBezier3D(ReadOnlySpan<Vec3> ctrl, int segments)
    {
        if (ctrl.Length < 2)
        {
            throw new ArgumentException("bezier requires at least 2 control points.", nameof(ctrl));
        }

        if (ctrl.Length > 64)
        {
            throw new ArgumentException("bezier exceeds 64 control points.", nameof(ctrl));
        }

        for (int i = 0; i < ctrl.Length; i++)
        {
            if (!ctrl[i].IsFinite)
            {
                throw new ArgumentException($"bezier: control point {i} is not finite.", nameof(ctrl));
            }
        }

        int segs = System.Math.Clamp(segments, 4, 128);
        var builder = ImmutableArray.CreateBuilder<Vec3>(segs + 1);
        var work = new Vec3[ctrl.Length];

        for (int i = 0; i <= segs; i++)
        {
            double t = (double)i / segs;
            double omt = 1.0 - t;
            ctrl.CopyTo(work);

            for (int n = ctrl.Length; n > 1; n--)
            {
                for (int j = 0; j < n - 1; j++)
                {
                    work[j] = (work[j] * omt) + (work[j + 1] * t);
                }
            }

            builder.Add(work[0]);
        }

        return builder.MoveToImmutable();
    }

    public static ImmutableArray<Vec3> EvaluateNurbs3D(
        ReadOnlySpan<Vec3> ctrl,
        ReadOnlySpan<double> weights,
        int degree,
        int segments)
    {
        int n = ctrl.Length;
        if (n < 2)
        {
            throw new ArgumentException("nurbs requires at least 2 control points.", nameof(ctrl));
        }

        if (n > 128)
        {
            throw new ArgumentException("nurbs exceeds 128 control points.", nameof(ctrl));
        }

        for (int i = 0; i < n; i++)
        {
            if (!ctrl[i].IsFinite)
            {
                throw new ArgumentException($"nurbs: control point {i} is not finite.", nameof(ctrl));
            }
        }

        int p = System.Math.Clamp(degree, 1, System.Math.Min(n - 1, 5));
        int segs = System.Math.Clamp(segments, 4, 128);

        // Clamped uniform knot vector of length n + p + 1.
        int m = n + p;
        var knots = new double[m + 1];
        int internalSpans = System.Math.Max(1, m - (2 * p));
        for (int i = 0; i <= m; i++)
        {
            if (i <= p)
            {
                knots[i] = 0.0;
            }
            else if (i >= m - p)
            {
                knots[i] = 1.0;
            }
            else
            {
                knots[i] = (double)(i - p) / internalSpans;
            }
        }

        var builder = ImmutableArray.CreateBuilder<Vec3>(segs + 1);
        var basis = new double[n];
        var nextBasis = new double[n];

        for (int s = 0; s <= segs; s++)
        {
            if (s == segs)
            {
                builder.Add(ctrl[n - 1]);
                continue;
            }

            double u = (double)s / segs;
            Array.Clear(basis);
            for (int i = 0; i < n; i++)
            {
                if (u >= knots[i] && u < knots[i + 1])
                {
                    basis[i] = 1.0;
                }
            }

            for (int d = 1; d <= p; d++)
            {
                Array.Clear(nextBasis);
                for (int i = 0; i < n; i++)
                {
                    double d1 = knots[i + d] - knots[i];
                    double t1 = System.Math.Abs(d1) > 1e-12
                        ? ((u - knots[i]) / d1) * basis[i]
                        : 0.0;

                    double t2 = 0.0;
                    if (i + 1 < n)
                    {
                        double d2 = knots[i + d + 1] - knots[i + 1];
                        if (System.Math.Abs(d2) > 1e-12)
                        {
                            t2 = ((knots[i + d + 1] - u) / d2) * basis[i + 1];
                        }
                    }

                    nextBasis[i] = t1 + t2;
                }

                (basis, nextBasis) = (nextBasis, basis);
            }

            Vec3 num = Vec3.Zero;
            double den = 0.0;
            for (int i = 0; i < n; i++)
            {
                double w = (i < weights.Length && double.IsFinite(weights[i]))
                    ? System.Math.Max(weights[i], 1e-6)
                    : 1.0;
                double bw = basis[i] * w;
                num += ctrl[i] * bw;
                den += bw;
            }

            builder.Add(System.Math.Abs(den) > 1e-12 ? num / den : ctrl[n - 1]);
        }

        return builder.MoveToImmutable();
    }

    public static PolyMesh Extrude2D(
        ReadOnlySpan<(double X, double Y)> outerLoop,
        double z0,
        double z1,
        IReadOnlyList<(double X, double Y)[]>? holes,
        uint opId)
    {
        if (outerLoop.Length < 3)
        {
            throw new ArgumentException("extrude2d requires an outer polygon with at least 3 points.", nameof(outerLoop));
        }

        if (!double.IsFinite(z0) || !double.IsFinite(z1) || z1 <= z0 + 1e-9)
        {
            throw new ArgumentOutOfRangeException(nameof(z1), "extrude2d requires finite z1 > z0.");
        }

        for (int i = 0; i < outerLoop.Length; i++)
        {
            if (!double.IsFinite(outerLoop[i].X) || !double.IsFinite(outerLoop[i].Y))
            {
                throw new ArgumentException($"extrude2d: outer point {i} is not finite.", nameof(outerLoop));
            }
        }

        if (holes is not null && holes.Count > 32)
        {
            throw new ArgumentException("extrude2d exceeds maximum of 32 inner holes.", nameof(holes));
        }

        return Extrude2DWorker.ExtrudeWithHoles(
            outerLoop,
            holes ?? Array.Empty<(double X, double Y)[]>(),
            z0,
            z1,
            materialTemplate: null,
            materialId: 0,
            opId: opId,
            wallTag: "side");
    }

    public static PolyMesh Sweep(
        ReadOnlySpan<(double X, double Y)> profile2D,
        ReadOnlySpan<Vec3> path,
        double scaleEnd,
        double twistDeg,
        bool closed,
        uint opId)
    {
        if (profile2D.Length < 3)
        {
            throw new ArgumentException("sweep requires a 2D profile with at least 3 points.", nameof(profile2D));
        }

        if (path.Length < 2)
        {
            throw new ArgumentException("sweep requires a 3D path with at least 2 points.", nameof(path));
        }

        if (path.Length > 256)
        {
            throw new ArgumentException("sweep path exceeds maximum of 256 points.", nameof(path));
        }

        if (!double.IsFinite(scaleEnd) || scaleEnd <= 1e-4)
        {
            throw new ArgumentOutOfRangeException(nameof(scaleEnd), "sweep scale_end must be finite and > 0.");
        }

        if (!double.IsFinite(twistDeg))
        {
            throw new ArgumentOutOfRangeException(nameof(twistDeg), "sweep twist_deg must be finite.");
        }

        for (int i = 0; i < path.Length; i++)
        {
            if (!path[i].IsFinite)
            {
                throw new ArgumentException($"sweep: path point {i} is not finite.", nameof(path));
            }
        }

        // Normalize profile to CCW in 2D.
        var prof = new (double U, double V)[profile2D.Length];
        if (MeshBuilderHelpers.ComputePolygonArea2D(profile2D) < 0.0)
        {
            for (int i = 0; i < profile2D.Length; i++)
            {
                prof[i] = profile2D[profile2D.Length - 1 - i];
            }
        }
        else
        {
            profile2D.CopyTo(prof);
        }

        // Remove duplicate adjacent path points and auto-detect closed loops.
        var cleaned = new List<Vec3>(path.Length);
        for (int i = 0; i < path.Length; i++)
        {
            if (cleaned.Count == 0 || (path[i] - cleaned[^1]).LengthSquared > 1e-14)
            {
                cleaned.Add(path[i]);
            }
        }

        bool isClosed = closed;
        if (cleaned.Count >= 3 && (cleaned[0] - cleaned[^1]).LengthSquared <= 1e-14)
        {
            cleaned.RemoveAt(cleaned.Count - 1);
            isClosed = true;
        }

        if (cleaned.Count < 2 || (isClosed && cleaned.Count < 3))
        {
            throw new ArgumentException("sweep: path has too few distinct points.", nameof(path));
        }

        int n = cleaned.Count;
        double twistRad = twistDeg * (System.Math.PI / 180.0);
        bool hasTransform = System.Math.Abs(scaleEnd - 1.0) > 1e-12 || System.Math.Abs(twistRad) > 1e-12;

        // Precompute arc-length parameter t in [0, 1] for smooth taper and twist progression.
        double[] arcT = new double[n];
        if (hasTransform)
        {
            double totalLen = 0.0;
            for (int i = 1; i < n; i++)
            {
                totalLen += cleaned[i].DistanceTo(cleaned[i - 1]);
                arcT[i] = totalLen;
            }

            if (totalLen > 1e-12)
            {
                for (int i = 1; i < n; i++)
                {
                    arcT[i] /= totalLen;
                }
            }
        }

        var builder = new PolyMeshBuilder(
            vertexCapacity: n * prof.Length,
            faceCapacity: (n * prof.Length) + 2);

        int[][] rings = TubeAndArcBuilder.AddSweepRings(
            builder,
            cleaned,
            isClosed,
            Vec3.UnitZ,
            "sweep",
            idx =>
            {
                if (!hasTransform)
                {
                    return prof;
                }

                double t = arcT[idx];
                double sc = 1.0 + ((scaleEnd - 1.0) * t);
                double ang = twistRad * t;
                (double sin, double cos) = System.Math.SinCos(ang);

                var transformed = new (double U, double V)[prof.Length];
                for (int j = 0; j < prof.Length; j++)
                {
                    double u = prof[j].U * sc;
                    double v = prof[j].V * sc;
                    transformed[j] = ((u * cos) - (v * sin), (u * sin) + (v * cos));
                }

                return transformed;
            });

        TubeAndArcBuilder.StitchSweepRings(builder, rings, isClosed, opId, "sweep");
        return MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
    }
}
