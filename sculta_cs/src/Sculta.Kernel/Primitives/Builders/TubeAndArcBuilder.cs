using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

/// <summary>
/// Twist-free parallel-transport sweep with exact miter-plane joints, shared by
/// the tube and arc-tube generators (and reusable by later curve sweeps).
/// </summary>
internal static class TubeAndArcBuilder
{
    private const double MinMiterCos = 1e-6;

    public static PolyMesh BuildTube(
        ReadOnlySpan<Vec3> points,
        double radius,
        int ringSegments,
        bool closed,
        uint opId)
    {
        if (!double.IsFinite(radius) || radius <= 1e-9)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius),
                string.Create(CultureInfo.InvariantCulture, $"tube requires radius > 0 (got {radius:G6})."));
        }

        if (points.Length < 2)
        {
            throw new ArgumentException("tube requires at least 2 path points.", nameof(points));
        }

        if (points.Length > 256)
        {
            throw new ArgumentException("tube path exceeds maximum of 256 points.", nameof(points));
        }

        for (int i = 0; i < points.Length; i++)
        {
            if (!points[i].IsFinite)
            {
                throw new ArgumentException($"tube: path point {i} is not finite.", nameof(points));
            }
        }

        double sameTolSq = (radius * 1e-6) * (radius * 1e-6);
        var cleaned = new List<Vec3>(points.Length);
        for (int i = 0; i < points.Length; i++)
        {
            if (cleaned.Count == 0 || (points[i] - cleaned[^1]).LengthSquared > sameTolSq)
            {
                cleaned.Add(points[i]);
            }
        }

        bool isClosed = closed;
        if (cleaned.Count >= 3 && (cleaned[0] - cleaned[^1]).LengthSquared <= sameTolSq)
        {
            cleaned.RemoveAt(cleaned.Count - 1);
            isClosed = true;
        }

        if (cleaned.Count < 2 || (isClosed && cleaned.Count < 3))
        {
            throw new ArgumentException(
                $"tube: path has only {cleaned.Count} distinct point(s) after removing repeats.",
                nameof(points));
        }

        int ringSegs = System.Math.Clamp(ringSegments, 6, 64);
        var circle = new (double U, double V)[ringSegs];
        for (int j = 0; j < ringSegs; j++)
        {
            double angle = (2.0 * System.Math.PI * j) / ringSegs;
            (double sin, double cos) = System.Math.SinCos(angle);
            circle[j] = (radius * cos, radius * sin);
        }

        var b = new PolyMeshBuilder(
            vertexCapacity: cleaned.Count * ringSegs,
            faceCapacity: (cleaned.Count * ringSegs) + 2);

        int[][] rings = AddSweepRings(b, cleaned, isClosed, Vec3.UnitY, "tube", _ => circle);
        StitchSweepRings(b, rings, isClosed, opId, "side");
        return MeshWinding.EnsureOutward(b.Build());
    }

    public static PolyMesh BuildArcTube(
        Vec3 center,
        double radiusX,
        double radiusZ,
        double startDeg,
        double endDeg,
        double tubeRadius,
        int arcSegments,
        int ringSegments,
        uint opId)
    {
        if (!center.IsFinite || !double.IsFinite(radiusX) || !double.IsFinite(radiusZ) ||
            radiusX <= 1e-6 || radiusZ <= 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(radiusX), "arc_tube requires finite positive rx and rz.");
        }

        if (!double.IsFinite(startDeg) || !double.IsFinite(endDeg) || System.Math.Abs(endDeg - startDeg) <= 1e-4)
        {
            throw new ArgumentException("arc_tube requires distinct start and end angles.");
        }

        int segs = System.Math.Clamp(arcSegments, 4, 128);
        bool closedLoop = System.Math.Abs(System.Math.Abs(endDeg - startDeg) - 360.0) < 1e-4;
        int pointCount = closedLoop ? segs : segs + 1;
        var path = new Vec3[pointCount];

        for (int i = 0; i < pointCount; i++)
        {
            double t = (double)i / segs;
            double rad = (startDeg + ((endDeg - startDeg) * t)) * (System.Math.PI / 180.0);
            (double sin, double cos) = System.Math.SinCos(rad);
            path[i] = new Vec3(center.X + (radiusX * cos), center.Y, center.Z + (radiusZ * sin));
        }

        return BuildTube(path, tubeRadius, ringSegments, closedLoop, opId);
    }

    /// <summary>
    /// Adds twist-free parallel-transport cross-section rings with exact miter
    /// plane joints. Shared by tube, arc tube, and later curve sweeps.
    /// </summary>
    internal static int[][] AddSweepRings(
        PolyMeshBuilder builder,
        IReadOnlyList<Vec3> path,
        bool closed,
        Vec3 referenceUp,
        string callerName,
        Func<int, (double U, double V)[]> sectionAt)
    {
        int n = path.Count;
        int segCount = closed ? n : n - 1;
        var dirs = new Vec3[segCount];

        for (int k = 0; k < segCount; k++)
        {
            Vec3 d = (path[(k + 1) % n] - path[k]).Normalized();
            if (d.LengthSquared < 1e-12)
            {
                throw new ArgumentException($"{callerName} path contains duplicate adjacent points.");
            }

            dirs[k] = d;
        }

        static Vec3? TurnVector(Vec3 vec, Vec3 from, Vec3 to)
        {
            Vec3 axis = from.Cross(to);
            double sinA = axis.Length;
            if (sinA <= 1e-9)
            {
                return null;
            }

            double cosA = System.Math.Clamp(from.Dot(to), -1.0, 1.0);
            double angle = System.Math.Atan2(sinA, cosA);
            return RotateRodrigues(vec, axis / sinA, angle).Normalized();
        }

        Vec3 seed = closed ? (path[1] - path[n - 1]).Normalized() : dirs[0];
        if (seed.LengthSquared < 1e-12)
        {
            seed = dirs[0];
        }

        Vec3 normal = System.Math.Abs(seed.Dot(referenceUp)) < 0.9
            ? seed.Cross(referenceUp).Normalized()
            : seed.Cross(Vec3.UnitX).Normalized();

        normal = TurnVector(normal, seed, dirs[0]) ?? normal;
        Vec3 binormal = dirs[0].Cross(normal).Normalized();

        var frames = new (Vec3 N, Vec3 B)[segCount];
        frames[0] = (normal, binormal);

        for (int k = 1; k < segCount; k++)
        {
            Vec3? turned = TurnVector(normal, dirs[k - 1], dirs[k]);
            if (turned.HasValue)
            {
                normal = turned.Value;
                binormal = dirs[k].Cross(normal).Normalized();
            }

            frames[k] = (normal, binormal);
        }

        var rings = new int[n][];
        for (int i = 0; i < n; i++)
        {
            (double U, double V)[] profile = sectionAt(i);
            var ring = new int[profile.Length];

            bool isInteriorOrClosed = closed || (i > 0 && i < n - 1);
            if (!isInteriorOrClosed)
            {
                int segIdx = i == 0 ? 0 : segCount - 1;
                (Vec3 fn, Vec3 fb) = frames[segIdx];
                for (int j = 0; j < profile.Length; j++)
                {
                    Vec3 p = path[i] + (fn * profile[j].U) + (fb * profile[j].V);
                    ring[j] = builder.AddVertex(p);
                }
            }
            else
            {
                int prevSeg = (i - 1 + segCount) % segCount;
                int nextSeg = i % segCount;
                Vec3 dPrev = dirs[prevSeg];
                Vec3 dNext = dirs[nextSeg];
                Vec3 miterNormal = (dPrev + dNext).Normalized();

                if (miterNormal.LengthSquared < 1e-12)
                {
                    throw new InvalidOperationException($"{callerName}: path doubles back 180 degrees at point {i}.");
                }

                double denom = dPrev.Dot(miterNormal);
                if (System.Math.Abs(denom) < MinMiterCos)
                {
                    throw new InvalidOperationException($"{callerName}: turn at point {i} is too sharp for a miter joint.");
                }

                (Vec3 fn, Vec3 fb) = frames[prevSeg];
                for (int j = 0; j < profile.Length; j++)
                {
                    Vec3 offset = (fn * profile[j].U) + (fb * profile[j].V);
                    double slide = -offset.Dot(miterNormal) / denom;
                    Vec3 p = path[i] + offset + (dPrev * slide);
                    ring[j] = builder.AddVertex(p);
                }
            }

            rings[i] = ring;
        }

        return rings;
    }

    internal static void StitchSweepRings(
        PolyMeshBuilder builder,
        int[][] rings,
        bool closed,
        uint opId,
        string wallTag)
    {
        int n = rings.Length;
        int m = rings[0].Length;
        int segCount = closed ? n : n - 1;

        for (int i = 0; i < segCount; i++)
        {
            int ni = (i + 1) % n;
            for (int j = 0; j < m; j++)
            {
                int nj = (j + 1) % m;
                builder.AddFace([rings[i][j], rings[i][nj], rings[ni][nj], rings[ni][j]], opId, wallTag);
            }
        }

        if (!closed)
        {
            var startCap = new int[m];
            for (int j = 0; j < m; j++)
            {
                startCap[j] = rings[0][m - 1 - j];
            }

            builder.AddFace(startCap, opId, "bottom");
            builder.AddFace(rings[^1], opId, "top");
        }
    }

    private static Vec3 RotateRodrigues(Vec3 v, Vec3 axis, double angle)
    {
        (double sin, double cos) = System.Math.SinCos(angle);
        return (v * cos) + (axis.Cross(v) * sin) + (axis * (axis.Dot(v) * (1.0 - cos)));
    }
}
