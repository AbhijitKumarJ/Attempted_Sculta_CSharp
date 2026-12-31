using System;
using System.Collections.Generic;
using Sculta.Addons.Print.Calibration;
using Sculta.Addons.Print.Geometry;
using Sculta.Kernel.Features;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Addons.Print.Gate;

public enum BoreKind : byte
{
    Through = 0,
    Blind = 1,
}

public sealed record BoreRequirement(
    string Id,
    Vec3 Axis,
    Vec3 CenterMm,
    double PosTolMm = 0.05,
    double? DiameterMm = null,
    double? NominalShaftDiameterMm = null,
    double? RadialClearanceMm = null,
    double DiameterTolMm = 0.05,
    BoreKind Kind = BoreKind.Through,
    double? DepthMm = null,
    double? DepthTolMm = null,
    bool Required = true);

public sealed record BboxRequirement(Vec3 SizeMm, double TolMm = 0.05);

public sealed record MetrologySpec(
    IReadOnlyList<BoreRequirement> Bores,
    BboxRequirement? Bbox = null,
    string Units = "mm");

public sealed record BoreCheckResult(
    string Id,
    bool Passed,
    double? MeasuredDiameterMm,
    double? ExpectedDiameterMm,
    double? PositionErrorMm,
    string? Message,
    FitResolution? Fit = null);

public sealed record MetrologyReport(
    bool Passed,
    bool BboxPassed,
    Vec3 MeasuredSizeMm,
    IReadOnlyList<BoreCheckResult> Bores,
    int MatchedBores,
    int TotalDetectedHoles);

/// <summary>
/// Declarative bore &amp; bbox metrology gate on millimeter meshes with strict 1-to-1 matching
/// so multiple requirements can never be satisfied by the same hole (upstream <c>sculta-print/src/gate.rs</c>).
/// </summary>
public static class MetrologyGateService
{
    private static readonly MeshFeatureExtractor s_extractor = new();

    public static MetrologyReport Evaluate(
        PolyMesh meshMm,
        MetrologySpec spec,
        FitCalibrationProfile? calibration = null,
        string printerId = "bambu_p1s",
        double nozzleMm = 0.4,
        string materialId = "PLA")
    {
        ArgumentNullException.ThrowIfNull(meshMm);
        ArgumentNullException.ThrowIfNull(spec);

        Vec3 measuredSize = meshMm.Bounds.Size;
        bool bboxPassed = true;
        if (spec.Bbox is BboxRequirement reqBox)
        {
            bboxPassed =
                Math.Abs(measuredSize.X - reqBox.SizeMm.X) <= reqBox.TolMm &&
                Math.Abs(measuredSize.Y - reqBox.SizeMm.Y) <= reqBox.TolMm &&
                Math.Abs(measuredSize.Z - reqBox.SizeMm.Z) <= reqBox.TolMm;
        }

        MeshFeatures features = s_extractor.Extract(meshMm);
        var holes = new List<CylindricalFeature>();
        foreach (CylindricalFeature cf in features.Cylinders)
        {
            if (string.Equals(cf.Kind, "hole", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cf.Kind, "bore", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cf.Kind, "concave", StringComparison.OrdinalIgnoreCase))
            {
                holes.Add(cf);
            }
        }

        // Fall back to all cylindrical features if extractor tagged bores differently
        if (holes.Count == 0 && features.Cylinders.Count > 0)
        {
            holes.AddRange(features.Cylinders);
        }

        bool[] used = new bool[holes.Count];
        var results = new List<BoreCheckResult>(spec.Bores.Count);
        int matched = 0;
        bool allPassed = bboxPassed;

        foreach (BoreRequirement req in spec.Bores)
        {
            Vec3 axis = req.Axis.Normalized();
            if (axis.LengthSquared < 1e-12) axis = Vec3.UnitZ;

            FitResolution? fit = null;
            double? expectedDia = req.DiameterMm;
            if (req.NominalShaftDiameterMm is double shaft)
            {
                BoreOrientation orient = FitCalibrationService.OrientationFromAxis(axis);
                fit = FitCalibrationService.ResolveBoreFit(
                    calibration, printerId, nozzleMm, materialId, orient, shaft, req.RadialClearanceMm ?? 0.1);
                expectedDia ??= fit.CompensatedCutterDiameterMm;
            }

            // Strict 1-to-1 matching against unused detected cylindrical holes
            int bestIdx = -1;
            double bestPosErr = double.PositiveInfinity;
            for (int hi = 0; hi < holes.Count; hi++)
            {
                if (used[hi]) continue;
                CylindricalFeature h = holes[hi];
                var hAxis = new Vec3(h.Axis[0], h.Axis[1], h.Axis[2]).Normalized();
                var hCenter = new Vec3(h.Center[0], h.Center[1], h.Center[2]);
                double align = Math.Abs(hAxis.Dot(axis));
                if (align < 0.95) continue;

                Vec3 diff = hCenter - req.CenterMm;
                Vec3 perp = diff - (axis * diff.Dot(axis));
                double posErr = perp.Length;
                if (posErr <= req.PosTolMm && posErr < bestPosErr)
                {
                    bestPosErr = posErr;
                    bestIdx = hi;
                }
            }

            if (bestIdx < 0)
            {
                bool pass = !req.Required;
                if (!pass) allPassed = false;
                results.Add(new BoreCheckResult(req.Id, pass, null, expectedDia, null, "No unmatched bore found within position tolerance.", fit));
                continue;
            }

            used[bestIdx] = true;
            matched++;
            CylindricalFeature match = holes[bestIdx];
            double measuredDia = match.Diameter;
            bool diaOk = expectedDia is null || Math.Abs(measuredDia - expectedDia.Value) <= req.DiameterTolMm;
            bool depthOk = true;
            string? msg = null;

            if (req.Kind == BoreKind.Blind && req.DepthMm is double expDepth)
            {
                double tol = req.DepthTolMm ?? req.DiameterTolMm;
                depthOk = Math.Abs(match.Height - expDepth) <= tol;
                if (!depthOk) msg = $"Depth {match.Height:F3}mm outside {expDepth:F3}±{tol:F3}mm.";
            }

            if (!diaOk)
            {
                msg = (msg is null ? "" : msg + " ") + $"Diameter {measuredDia:F3}mm outside {expectedDia!.Value:F3}±{req.DiameterTolMm:F3}mm.";
            }

            bool ok = diaOk && depthOk;
            if (!ok && req.Required) allPassed = false;
            results.Add(new BoreCheckResult(req.Id, ok, measuredDia, expectedDia, bestPosErr, msg, fit));
        }

        return new MetrologyReport(allPassed, bboxPassed, measuredSize, results, matched, holes.Count);
    }
}
