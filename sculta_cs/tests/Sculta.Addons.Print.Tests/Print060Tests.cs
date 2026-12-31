using System;
using Sculta.Addons.Print.Calibration;
using Sculta.Addons.Print.Gate;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Addons.Print.Tests;

public sealed class Print060Tests
{
    private static readonly PrimitiveFactory s_factory = new();
    private static readonly CsgBooleanEngine s_bool = new(new MeshInvariantsVerifier());

    [Fact]
    public void FitCalibration_Separates_Orientations_Without_Cross_Inheritance()
    {
        var profile = new FitCalibrationProfile(
            "mm",
            [
                new FitCalibrationEntry("bambu_p1s", 0.4, "PLA", BoreOrientation.Vertical, 0.18, "measured"),
            ]);
        profile.Validate();

        FitResolution vert = FitCalibrationService.ResolveBoreFit(
            profile, "bambu_p1s", 0.4, "PLA", BoreOrientation.Vertical, 8.0, 0.1);
        Assert.Equal(CalibrationStatus.Calibrated, vert.CalibrationStatus);
        Assert.Equal(8.2, vert.TargetFinishedBoreDiameterMm, 6);
        Assert.Equal(0.18, vert.DiametralCorrectionMm);
        Assert.Equal(8.38, vert.CompensatedCutterDiameterMm, 6);

        // Horizontal must NEVER inherit Vertical's entry
        FitResolution horiz = FitCalibrationService.ResolveBoreFit(
            profile, "bambu_p1s", 0.4, "PLA", BoreOrientation.Horizontal, 8.0, 0.1);
        Assert.Equal(CalibrationStatus.Missing, horiz.CalibrationStatus);
        Assert.Null(horiz.DiametralCorrectionMm);
        Assert.Equal(8.2, horiz.CompensatedCutterDiameterMm, 6);
    }

    [Fact]
    public void MetrologyGate_Matches_Single_Bore_One_To_One_And_Checks_Bbox()
    {
        PolyMesh plate = s_factory.CreateBox(40.0, 40.0, 10.0);
        PolyMesh hole = s_factory.CreateCylinder(5.0, 14.0, 32);
        PolyMesh drilled = s_bool.Apply(plate, hole, BoolOp.Difference);

        var spec = new MetrologySpec(
            Bores:
            [
                new BoreRequirement("b1", Vec3.UnitZ, new Vec3(0, 0, 0), PosTolMm: 0.5, DiameterMm: 10.0, DiameterTolMm: 0.5),
            ],
            Bbox: new BboxRequirement(new Vec3(40, 40, 10), TolMm: 0.5));

        MetrologyReport report = MetrologyGateService.Evaluate(drilled, spec);
        Assert.True(report.BboxPassed);
        Assert.True(report.Passed);
        Assert.Equal(1, report.MatchedBores);

        // Duplicate requirement on same bore must fail (1-to-1 matching)
        var dupSpec = new MetrologySpec(
            Bores:
            [
                new BoreRequirement("b1", Vec3.UnitZ, Vec3.Zero, PosTolMm: 0.5, DiameterMm: 10.0, DiameterTolMm: 0.5),
                new BoreRequirement("b2", Vec3.UnitZ, Vec3.Zero, PosTolMm: 0.5, DiameterMm: 10.0, DiameterTolMm: 0.5),
            ]);
        MetrologyReport dupReport = MetrologyGateService.Evaluate(drilled, dupSpec);
        Assert.False(dupReport.Passed);
        Assert.Equal(1, dupReport.MatchedBores);
    }
}
