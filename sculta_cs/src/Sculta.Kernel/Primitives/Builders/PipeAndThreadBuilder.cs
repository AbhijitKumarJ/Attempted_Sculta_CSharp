using System;
using System.Globalization;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

/// <summary>
/// Exact genus-1 annular pipe and a helical V-thread shaft. Both generators are
/// watertight by construction and never invoke CSG.
/// </summary>
internal static class PipeAndThreadBuilder
{
    public static PolyMesh BuildPipe(
        double outerRadius,
        double innerRadius,
        double height,
        int segments,
        uint opId)
    {
        if (!double.IsFinite(outerRadius) || !double.IsFinite(innerRadius) ||
            outerRadius <= 1e-6 || innerRadius <= 1e-6 || innerRadius >= outerRadius - 1e-6)
        {
            throw new ArgumentOutOfRangeException(
                nameof(innerRadius),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"pipe requires 0 < r_in ({innerRadius:G6}) < r_out ({outerRadius:G6})."));
        }

        if (!double.IsFinite(height) || height <= 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "pipe height must be finite and positive.");
        }

        int segs = System.Math.Clamp(segments, 6, 128);
        double hz = height * 0.5;

        var b = new PolyMeshBuilder(vertexCapacity: segs * 4, faceCapacity: segs * 4);
        var ob = new int[segs];
        var ot = new int[segs];
        var ib = new int[segs];
        var it = new int[segs];

        for (int i = 0; i < segs; i++)
        {
            double angle = (2.0 * System.Math.PI * i) / segs;
            (double sin, double cos) = System.Math.SinCos(angle);
            ob[i] = b.AddVertex(new Vec3(outerRadius * cos, outerRadius * sin, -hz));
            ot[i] = b.AddVertex(new Vec3(outerRadius * cos, outerRadius * sin, hz));
            ib[i] = b.AddVertex(new Vec3(innerRadius * cos, innerRadius * sin, -hz));
            it[i] = b.AddVertex(new Vec3(innerRadius * cos, innerRadius * sin, hz));
        }

        for (int i = 0; i < segs; i++)
        {
            int j = (i + 1) % segs;
            b.AddFace([ob[i], ob[j], ot[j], ot[i]], opId, "side");
            b.AddFace([ib[j], ib[i], it[i], it[j]], opId, "bore");
            b.AddFace([ot[i], ot[j], it[j], it[i]], opId, "top");
            b.AddFace([ob[j], ob[i], ib[i], ib[j]], opId, "bottom");
        }

        return b.Build();
    }

    public static PolyMesh BuildThread(
        double minorRadius,
        double majorRadius,
        double pitch,
        double turns,
        int segmentsPerTurn,
        uint opId)
    {
        if (!double.IsFinite(minorRadius) || !double.IsFinite(majorRadius) ||
            minorRadius <= 1e-5 || majorRadius <= minorRadius + 1e-5)
        {
            throw new ArgumentOutOfRangeException(nameof(majorRadius), "thread requires 0 < r_minor < r_major.");
        }

        if (!double.IsFinite(pitch) || !double.IsFinite(turns) || pitch <= 1e-5 || turns <= 0.25)
        {
            throw new ArgumentOutOfRangeException(nameof(pitch), "thread requires pitch > 0 and turns > 0.25.");
        }

        int segs = System.Math.Clamp(segmentsPerTurn, 12, 96);
        double height = pitch * turns;
        const int RingsPerPitch = 8;
        int nRings = System.Math.Clamp((int)System.Math.Ceiling(turns * RingsPerPitch), 8, 128);
        double depth = majorRadius - minorRadius;

        var b = new PolyMeshBuilder(
            vertexCapacity: ((nRings + 1) * segs) + 2,
            faceCapacity: (nRings * segs) + (2 * segs));

        var grid = new int[nRings + 1, segs];
        double runout = System.Math.Min(0.5 * pitch, height * 0.2);

        for (int r = 0; r <= nRings; r++)
        {
            double z = (height * r) / nRings;
            double envBot = runout > 1e-12 ? System.Math.Clamp(z / runout, 0.0, 1.0) : 1.0;
            double envTop = runout > 1e-12 ? System.Math.Clamp((height - z) / runout, 0.0, 1.0) : 1.0;
            double env = SmoothStep(System.Math.Min(envBot, envTop));

            for (int s = 0; s < segs; s++)
            {
                double theta = (2.0 * System.Math.PI * s) / segs;
                double phase = (z / pitch) - (theta / (2.0 * System.Math.PI));
                phase -= System.Math.Floor(phase);

                double tri = 1.0 - System.Math.Abs((2.0 * phase) - 1.0);
                double profile = System.Math.Clamp((tri - 0.12) / 0.76, 0.0, 1.0);
                double rad = minorRadius + (depth * profile * env);

                (double sin, double cos) = System.Math.SinCos(theta);
                grid[r, s] = b.AddVertex(new Vec3(rad * cos, rad * sin, z));
            }
        }

        int botCenter = b.AddVertex(new Vec3(0.0, 0.0, 0.0));
        int topCenter = b.AddVertex(new Vec3(0.0, 0.0, height));

        for (int r = 0; r < nRings; r++)
        {
            for (int s = 0; s < segs; s++)
            {
                int ns = (s + 1) % segs;
                b.AddFace([grid[r, s], grid[r, ns], grid[r + 1, ns], grid[r + 1, s]], opId, "thread");
            }
        }

        for (int s = 0; s < segs; s++)
        {
            int ns = (s + 1) % segs;
            b.AddFace([botCenter, grid[0, ns], grid[0, s]], opId, "bottom");
            b.AddFace([topCenter, grid[nRings, s], grid[nRings, ns]], opId, "top");
        }

        return b.Build();
    }

    private static double SmoothStep(double t) => t * t * (3.0 - (2.0 * t));
}
