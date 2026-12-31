using System;
using Sculta.Kernel.Curves;
using Sculta.Kernel.Deform;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Remesh;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class CurvesDeformRemeshTests
{
    private readonly PrimitiveFactory _primitives = new();
    private readonly CurveService _curves = new();
    private readonly MeshDeformationService _deform = new();
    private readonly RemeshService _remesh = new();
    private readonly MeshInvariantsVerifier _invariants = new();
    private readonly SpatialQueryService _spatial = new();

    [Fact]
    public void Bezier_Nurbs_And_Advanced_Sweep_Produce_Watertight_Solids()
    {
        Vec3[] ctrl =
        [
            new(0.0, 0.0, 0.0),
            new(1.0, 0.5, 0.2),
            new(2.0, -0.4, 1.0),
            new(3.0, 0.3, 1.8),
            new(4.0, 0.0, 2.0)
        ];
        double[] weights = [1.0, 1.5, 0.8, 1.2, 1.0];

        var bez = _curves.EvaluateBezier3D(ctrl, segments: 20);
        Assert.Equal(21, bez.Length);
        Assert.Equal(ctrl[0], bez[0]);
        Assert.Equal(ctrl[^1], bez[^1]);

        var nurbs = _curves.EvaluateNurbs3D(ctrl, weights, degree: 3, segments: 20);
        Assert.Equal(21, nurbs.Length);
        Assert.Equal(ctrl[0], nurbs[0]);
        Assert.Equal(ctrl[^1], nurbs[^1]);

        (double X, double Y)[] profile =
        [
            (-0.15, -0.10),
            (0.15, -0.10),
            (0.15, 0.10),
            (-0.15, 0.10)
        ];

        PolyMesh plainSweep = _curves.Sweep(profile, nurbs.AsSpan(), scaleEnd: 1.0, twistDeg: 0.0);
        PolyMesh taperedTwist = _curves.Sweep(profile, nurbs.AsSpan(), scaleEnd: 0.6, twistDeg: 60.0);

        Assert.True(_invariants.Compute(plainSweep).PassesStrictGate);
        Assert.True(_invariants.Compute(taperedTwist).PassesStrictGate);
    }

    [Fact]
    public void Extrude2D_With_Two_Holes_Has_Exact_Genus_2_And_3_Section_Loops()
    {
        (double X, double Y)[] outer = [(0, 0), (6, 0), (6, 4), (0, 4)];
        (double X, double Y)[][] holes =
        [
            [(1, 1), (2.5, 1), (2.5, 3), (1, 3)],
            [(3.5, 1), (5, 1), (5, 3), (3.5, 3)]
        ];

        PolyMesh floorplan = _curves.Extrude2D(outer, z0: 0.0, z1: 0.6, holes: holes);
        MeshInvariants inv = _invariants.Compute(floorplan);

        Assert.True(inv.PassesStrictGate);
        Assert.Equal(2, inv.Genus);
        // Area = 6*4 - 2*(1.5*2) = 18.0; Volume = 18.0 * 0.6 = 10.8
        Assert.InRange(inv.Volume, 10.79, 10.81);

        SectionReport sec = _spatial.SliceSectionZ(floorplan, 0.3);
        Assert.Equal(3, sec.Loops);
    }

    [Fact]
    public void Simple_Curve_And_Lattice_Deformers_Maintain_Strict_Watertightness()
    {
        PolyMesh bar = _primitives.CreateBox(0.5, 0.5, 3.0);

        PolyMesh bent = _deform.DeformSimple(bar, SimpleDeformMode.Bend, Axis.Z, angleDeg: 45.0, subdivisions: 12);
        PolyMesh twisted = _deform.DeformSimple(bar, SimpleDeformMode.Twist, Axis.Z, angleDeg: 90.0, subdivisions: 12);
        PolyMesh tapered = _deform.DeformSimple(bar, SimpleDeformMode.Taper, Axis.Z, factor: 0.4, subdivisions: 8);

        Assert.True(_invariants.Compute(bent).PassesStrictGate);
        Assert.True(_invariants.Compute(twisted).PassesStrictGate);
        Assert.True(_invariants.Compute(tapered).PassesStrictGate);

        // Curve deformation along a 3D Bezier rail.
        var path = _curves.EvaluateBezier3D(
            [new(0, 0, 0), new(1, 0, 1.2), new(2.5, 0.8, 1.2), new(3.5, 0, 0)],
            segments: 24);
        PolyMesh beam = _primitives.CreateBox(3.5, 0.3, 0.3);
        PolyMesh curved = _deform.DeformCurve(beam, path.AsSpan(), Axis.X);
        Assert.True(_invariants.Compute(curved).PassesStrictGate);

        // Trilinear FFD lattice.
        PolyMesh box = _primitives.CreateBox(2.0, 1.5, 1.0);
        Vec3[] corners =
        [
            new(-1.0, -0.75, -0.5), // 000
            new(1.0, -0.75, -0.5),  // 100
            new(-1.0, 0.75, -0.5),  // 010
            new(1.0, 0.75, -0.5),   // 110
            new(-0.6, -0.5, 0.8),   // 001
            new(0.8, -0.5, 0.9),    // 101
            new(-0.6, 0.5, 0.8),    // 011
            new(0.8, 0.5, 0.9)      // 111
        ];
        PolyMesh ffd = _deform.DeformLattice(box, corners);
        Assert.True(_invariants.Compute(ffd).PassesStrictGate);
    }

    [Fact]
    public void RemeshVoxel_Is_Watertight_And_Preserves_Center_Across_Scales_And_Translations()
    {
        PolyMesh unitBox = _primitives.CreateBox(1.0, 1.0, 1.0);
        foreach (double vs in new[] { 0.05, 0.1 })
        {
            PolyMesh remeshed = _remesh.RemeshVoxel(unitBox, voxelSize: vs);
            MeshInvariants inv = _invariants.Compute(remeshed);
            Assert.True(inv.PassesStrictGate, $"voxelSize={vs} failed strict gate");
            Assert.True(remeshed.Bounds.Center.Length < 1e-3, $"voxelSize={vs} center drifted to {remeshed.Bounds.Center}");
        }

        PolyMesh shifted = unitBox.Translate(new Vec3(10.0, 10.0, 10.0));
        PolyMesh shiftedRemesh = _remesh.RemeshVoxel(shifted, voxelSize: 0.1);
        Assert.True(_invariants.Compute(shiftedRemesh).PassesStrictGate);
        Assert.True((shiftedRemesh.Bounds.Center - new Vec3(10.0, 10.0, 10.0)).Length < 1e-3);

        PolyMesh sphere = _primitives.CreateSphere(1.0, segments: 16, rings: 12);
        Assert.True(_invariants.Compute(_remesh.RemeshVoxel(sphere, voxelSize: 0.18)).PassesStrictGate);
    }

    [Fact]
    public void DirectBisect_Produces_Watertight_Axis_Oblique_And_Hollow_Cuts()
    {
        PolyMesh cyl = _primitives.CreateCylinder(radius: 0.8, height: 2.0, segments: 24);
        PolyMesh biZ = _remesh.Bisect(cyl, Vec3.UnitZ, offset: 0.25, clearInner: false);
        MeshInvariants invZ = _invariants.Compute(biZ);
        Assert.True(invZ.PassesStrictGate);
        Assert.Equal(0.25, biZ.Bounds.Max.Z, precision: 5);

        PolyMesh box = _primitives.CreateBox(2.0, 1.5, 1.0);
        PolyMesh biOblique = _remesh.Bisect(box, new Vec3(1.0, 1.0, 0.5), offset: 0.1, clearInner: true);
        Assert.True(_invariants.Compute(biOblique).PassesStrictGate);

        // Bisecting a hollow genus-1 pipe tests hole-bridged planar cap triangulation.
        PolyMesh pipe = _primitives.CreatePipe(outerRadius: 1.0, innerRadius: 0.6, height: 2.0, segments: 24);
        PolyMesh halfPipe = _remesh.Bisect(pipe, Vec3.UnitZ, offset: 0.0, clearInner: false);
        MeshInvariants pipeInv = _invariants.Compute(halfPipe);
        Assert.True(pipeInv.PassesStrictGate);
        Assert.Equal(1, pipeInv.Genus);
    }
}
