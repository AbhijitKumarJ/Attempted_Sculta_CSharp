using System;
using Sculta.Cad.Joints;
using Sculta.Cad.SketchSolver;
using Sculta.Cad.TrimmedSolid;
using Sculta.Cad.Workplanes;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Sketch;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Cad.Tests;

public sealed class Cad060Tests
{
    private static readonly PrimitiveFactory s_factory = new();
    private static readonly MeshInvariantsVerifier s_verifier = new();

    [Fact]
    public void AssemblyJoints_Enforce_Limits_And_Check_Motion_Clearance()
    {
        PolyMesh arm = s_factory.CreateBox(10.0, 2.0, 2.0);
        PolyMesh obstacle = s_factory.CreateBox(4.0, 4.0, 4.0);
        var host = new JointFrame("pivot", "base", new Vec3(0, 0, 0), Vec3.UnitZ);
        var child = new JointFrame("mount", "arm", new Vec3(-5, 0, 0), Vec3.UnitZ);
        var joint = new JointSpec("hinge", host, child, JointKind.Revolute(0.0, 90.0));

        // Exceeds limit
        JointMotionReport over = AssemblyJointService.EvaluateJointMotion(arm, joint, [], 0.0, 120.0, 6);
        Assert.True(over.LimitExceeded);
        Assert.False(over.Clear);

        // Bearing contact ignored => clear
        JointMotionReport ignored = AssemblyJointService.EvaluateJointMotion(
            arm, joint, [("obs", obstacle)], 0.0, 45.0, 4, clearanceTol: 0.1, bearingParts: ["obs"]);
        Assert.True(ignored.Clear);
        Assert.Contains("obs", ignored.BearingContactsIgnored);
    }

    [Fact]
    public void Workplane_Attaches_To_Top_Face_And_Transforms_Local_Mesh()
    {
        PolyMesh plate = s_factory.CreateBox(10.0, 6.0, 2.0);
        Workplane wp = WorkplaneService.AttachToFacePatch("top", "plate", plate, Vec3.UnitZ);
        Assert.InRange(wp.Origin.Z, 0.99, 1.01);
        Assert.InRange(wp.Area, 59.9, 60.1);

        Vec3 world = wp.LocalToWorld(1.0, 2.0, 3.0);
        Vec3 back = wp.WorldToLocal(world);
        Assert.InRange(back.X, 0.999, 1.001);
        Assert.InRange(back.Y, 1.999, 2.001);
        Assert.InRange(back.Z, 2.999, 3.001);

        PersistentFaceRef pref = WorkplaneService.CaptureReference(wp);
        Workplane re = WorkplaneService.ResolveReference("top_re", plate, pref);
        Assert.InRange(re.Origin.Z, 0.99, 1.01);
    }

    [Fact]
    public void SketchConstraintSolver_Solves_Distance_And_Reports_DOF()
    {
        SketchEntity[] entities =
        [
            SketchEntity.Point("p0", 0.0, 0.0, isFixed: true),
            SketchEntity.Point("p1", 8.0, 1.0, isFixed: false),
        ];
        SketchConstraint[] constraints =
        [
            new("h", SketchConstraintKind.Horizontal, new("p0"), new("p1")),
            new("d", SketchConstraintKind.DistanceX, new("p0"), new("p1"), Value: 10.0),
            new("ref_y", SketchConstraintKind.DistanceY, new("p0"), new("p1"), Driving: false),
        ];

        SketchSolveResult result = SketchConstraintSolver.Solve(entities, constraints);
        Assert.True(result.Converged);
        Assert.Equal(0, result.DegreesOfFreedom);
        Assert.Empty(result.ConflictingConstraints);
        Assert.InRange(result.Entities[1].X, 9.999, 10.001);
        Assert.InRange(result.Entities[1].Y, -0.001, 0.001);
        Assert.InRange(result.ReferenceMeasurements["ref_y"], -0.001, 0.001);
    }

    [Fact]
    public void TrimmedSolid_Extrudes_Outer_With_Hole_Watertight()
    {
        var outer = Sketch2D.Rect(10.0, 10.0);
        var hole = Sketch2D.Circle(2.0, Pt2.Zero, 24);
        PolyMesh solid = TrimmedSolidService.ExtrudeTrimmedLoop(new TrimmedPlanarFaceSpec(outer, [hole], 2.0));
        var inv = s_verifier.Compute(solid);
        Assert.True(inv.Watertight);
        Assert.InRange(inv.Volume, 165.0, 185.0);
    }
}
