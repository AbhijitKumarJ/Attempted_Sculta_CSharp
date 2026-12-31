using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

/// <summary>
/// Involute-approximated metric spur gear with an optional exact bore. Tooth 0
/// is centered on +X and the solid spans z in [-height/2, +height/2].
/// </summary>
internal static class GearBuilder
{
    public static PolyMesh Build(
        int teeth,
        double module,
        double height,
        double pressureAngleDeg,
        double boreRadius,
        uint opId)
    {
        if (teeth is < 4 or > 200)
        {
            throw new ArgumentOutOfRangeException(
                nameof(teeth),
                string.Create(CultureInfo.InvariantCulture, $"gear: teeth must be in 4..=200 (got {teeth})."));
        }

        if (!double.IsFinite(module) || module <= 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(module), "gear: module must be finite and > 0.");
        }

        if (!double.IsFinite(height) || height <= 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "gear: height must be finite and > 0.");
        }

        if (!double.IsFinite(pressureAngleDeg) || pressureAngleDeg is < 5.0 or > 45.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pressureAngleDeg), "gear: pressure_angle must be in 5..=45 degrees.");
        }

        if (!double.IsFinite(boreRadius) || boreRadius < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(boreRadius), "gear: bore radius must be finite and >= 0.");
        }

        double pitchRadius = 0.5 * module * teeth;
        double addendum = module;
        double dedendum = 1.25 * module;
        double outerRadius = pitchRadius + addendum;
        double rootRadius = System.Math.Max(pitchRadius - dedendum, pitchRadius * 0.25);

        if (boreRadius > 0.0 && boreRadius >= rootRadius - (1e-4 * module))
        {
            throw new ArgumentOutOfRangeException(
                nameof(boreRadius),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"gear: bore radius ({boreRadius:G6}) must be smaller than root radius ({rootRadius:G6})."));
        }

        double alpha = pressureAngleDeg * (System.Math.PI / 180.0);
        double baseRadius = pitchRadius * System.Math.Cos(alpha);
        double invAlpha = System.Math.Tan(alpha) - alpha;

        double toothPitch = (2.0 * System.Math.PI) / teeth;
        double halfToothAtPitch = (toothPitch * 0.25) * 0.96;
        double maxHalfAngle = toothPitch * 0.46;

        const int FlankSteps = 3;
        var profileAngles = new List<(double Angle, double Radius)>(teeth * ((2 * FlankSteps) + 4));

        for (int t = 0; t < teeth; t++)
        {
            double centerAngle = t * toothPitch;
            double rFlankStart = System.Math.Max(rootRadius, baseRadius);

            double EvaluateHalfWidth(double r)
            {
                if (r <= baseRadius + 1e-12)
                {
                    return System.Math.Min(halfToothAtPitch + invAlpha, maxHalfAngle * 0.92);
                }

                double phi = System.Math.Acos(System.Math.Clamp(baseRadius / r, -1.0, 1.0));
                double invPhi = System.Math.Tan(phi) - phi;
                double delta = halfToothAtPitch + invAlpha - invPhi;
                return System.Math.Clamp(delta, toothPitch * 0.02, maxHalfAngle * 0.95);
            }

            double rootHalfAngle = System.Math.Min(EvaluateHalfWidth(rFlankStart) * 1.06, maxHalfAngle);

            profileAngles.Add((centerAngle - rootHalfAngle, rootRadius));

            for (int s = 0; s <= FlankSteps; s++)
            {
                double frac = (double)s / FlankSteps;
                double r = rFlankStart + ((outerRadius - rFlankStart) * frac);
                double d = EvaluateHalfWidth(r);
                profileAngles.Add((centerAngle - d, r));
            }

            for (int s = FlankSteps; s >= 0; s--)
            {
                double frac = (double)s / FlankSteps;
                double r = rFlankStart + ((outerRadius - rFlankStart) * frac);
                double d = EvaluateHalfWidth(r);
                profileAngles.Add((centerAngle + d, r));
            }

            profileAngles.Add((centerAngle + rootHalfAngle, rootRadius));
        }

        int n = profileAngles.Count;
        double hz = height * 0.5;
        bool hasBore = boreRadius > 1e-9;

        var b = new PolyMeshBuilder(
            vertexCapacity: hasBore ? n * 4 : (n * 2) + 2,
            faceCapacity: hasBore ? n * 4 : n * 3);

        var outerBot = new int[n];
        var outerTop = new int[n];
        for (int i = 0; i < n; i++)
        {
            (double a, double r) = profileAngles[i];
            (double sin, double cos) = System.Math.SinCos(a);
            outerBot[i] = b.AddVertex(new Vec3(r * cos, r * sin, -hz));
            outerTop[i] = b.AddVertex(new Vec3(r * cos, r * sin, hz));
        }

        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            b.AddFace([outerBot[i], outerBot[j], outerTop[j], outerTop[i]], opId, "tooth");
        }

        if (hasBore)
        {
            var innerBot = new int[n];
            var innerTop = new int[n];
            for (int i = 0; i < n; i++)
            {
                double a = profileAngles[i].Angle;
                (double sin, double cos) = System.Math.SinCos(a);
                innerBot[i] = b.AddVertex(new Vec3(boreRadius * cos, boreRadius * sin, -hz));
                innerTop[i] = b.AddVertex(new Vec3(boreRadius * cos, boreRadius * sin, hz));
            }

            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                b.AddFace([innerBot[j], innerBot[i], innerTop[i], innerTop[j]], opId, "bore");
                b.AddFace([outerTop[i], outerTop[j], innerTop[j], innerTop[i]], opId, "top");
                b.AddFace([outerBot[j], outerBot[i], innerBot[i], innerBot[j]], opId, "bottom");
            }
        }
        else
        {
            int botCenter = b.AddVertex(new Vec3(0.0, 0.0, -hz));
            int topCenter = b.AddVertex(new Vec3(0.0, 0.0, hz));
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                b.AddFace([botCenter, outerBot[j], outerBot[i]], opId, "bottom");
                b.AddFace([topCenter, outerTop[i], outerTop[j]], opId, "top");
            }
        }

        return b.Build();
    }
}
