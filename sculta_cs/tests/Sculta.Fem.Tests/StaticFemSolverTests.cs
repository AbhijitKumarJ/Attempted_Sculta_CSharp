using System;
using Sculta.Fem;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Fem.Tests;

public sealed class StaticFemSolverTests
{
    private static readonly PrimitiveFactory s_factory = new();

    [Fact]
    public void AxialBar_Matches_Analytical_Elongation_Order_Of_Magnitude()
    {
        // 100 x 10 x 10 mm aluminum bar under 1000 N axial tension along +X
        // Analytical delta_L = F*L / (E*A) = 1000 * 100 / (68900 * 100) = 0.01451 mm
        // Analytical stress  = F / A = 1000 / 100 = 10.0 MPa
        PolyMesh bar = s_factory.CreateBox(100.0, 10.0, 10.0);
        FemReport report = StaticFemSolver.Solve(bar, new FemOptions(
            Material: "alu6061",
            Fixed: BoundaryPlane.MinX,
            LoadFace: BoundaryPlane.MaxX,
            ForceN: new Vec3(1000.0, 0.0, 0.0),
            MaxGridCells: 10,
            MinGridCells: 2,
            TargetSafetyFactor: 2.0));

        Assert.True(report.Pass);
        Assert.True(report.RelativeResidual < 1e-6);
        Assert.InRange(report.MaxDisplacementMm, 0.010, 0.020);
        Assert.InRange(report.MaxVonMisesMpa, 6.0, 18.0);
        Assert.True(report.SafetyFactor > 10.0);
    }

    [Fact]
    public void Validation_Rejects_Same_Face_And_Unknown_Material()
    {
        PolyMesh box = s_factory.CreateBox(10.0, 10.0, 10.0);
        Assert.Throws<FemException>(() => StaticFemSolver.Solve(box, new FemOptions(
            "alu6061", BoundaryPlane.MinX, BoundaryPlane.MinX, new Vec3(100, 0, 0))));
        Assert.Throws<FemException>(() => StaticFemSolver.Solve(box, new FemOptions(
            "adamantium", BoundaryPlane.MinX, BoundaryPlane.MaxX, new Vec3(100, 0, 0))));
    }
}
