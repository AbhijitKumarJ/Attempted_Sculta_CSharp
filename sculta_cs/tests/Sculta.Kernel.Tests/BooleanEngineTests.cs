using System;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class BooleanEngineTests
{
    private readonly PrimitiveFactory _primitives = new();
    private readonly MeshInvariantsVerifier _invariants = new();
    private readonly CsgBooleanEngine _boolean;

    public BooleanEngineTests()
    {
        _boolean = new CsgBooleanEngine(_invariants);
    }

    [Fact]
    public void Difference_And_Intersection_Of_Offset_Cubes_Are_Watertight()
    {
        PolyMesh a = _primitives.CreateBox(2, 2, 2);
        PolyMesh b = _primitives.CreateBox(2, 2, 2).Translate(new Vec3(1, 0, 0));

        MeshInvariants difference = _invariants.Compute(
            _boolean.Apply(a, b, BoolOp.Difference));
        MeshInvariants intersection = _invariants.Compute(
            _boolean.Apply(a, b, BoolOp.Intersection));

        Assert.True(difference.PassesStrictGate);
        Assert.Equal(0, difference.Genus);
        Assert.InRange(difference.Volume, 3.99, 4.01);

        Assert.True(intersection.PassesStrictGate);
        Assert.Equal(0, intersection.Genus);
        Assert.InRange(intersection.Volume, 3.99, 4.01);
    }

    [Fact]
    public void Difference_With_A_Fully_Enclosed_Tool_Produces_A_Closed_Cavity()
    {
        PolyMesh block = _primitives.CreateBox(2, 2, 2);
        PolyMesh cavity = _primitives.CreateBox(0.5, 0.5, 0.5);

        MeshInvariants inv = _invariants.Compute(
            _boolean.Apply(block, cavity, BoolOp.Difference));

        Assert.True(inv.PassesStrictGate);
        Assert.True(inv.Watertight);
        Assert.Equal(2, inv.Components);
        Assert.InRange(inv.Volume, 7.87, 7.88);
    }

    [Fact]
    public void Difference_With_A_Coplanar_Touching_Tool_Preserves_The_Target()
    {
        PolyMesh target = _primitives.CreateBox(2, 2, 2);
        // The tool bottom sits exactly on the target top face at z = 1.
        PolyMesh tool = _primitives.CreateBox(1, 1, 1).Translate(new Vec3(0, 0, 1.5));

        MeshInvariants inv = _invariants.Compute(
            _boolean.Apply(target, tool, BoolOp.Difference));

        Assert.True(inv.PassesStrictGate);
        Assert.Equal(1, inv.Components);
        Assert.InRange(inv.Volume, 7.99, 8.01);
    }

    [Fact]
    public void Blind_Pocket_Is_Watertight_And_Removes_Only_The_Pocket_Depth()
    {
        PolyMesh plate = _primitives.CreateBox(2, 2, 0.4);
        PolyMesh pocket = _primitives.CreateCylinder(0.3, 0.6, segments: 24)
            .Translate(new Vec3(0, 0, 0.4));

        MeshInvariants inv = _invariants.Compute(
            _boolean.Apply(plate, pocket, BoolOp.Difference));

        Assert.True(inv.PassesStrictGate);
        Assert.Equal(0, inv.Genus);
        Assert.InRange(inv.Volume, 1.5710, 1.5730);
    }

    [Fact]
    public void Off_Axis_Bolt_Hole_Row_Requires_Chained_T_Junction_Repair()
    {
        PolyMesh plate = _primitives.CreateBox(4.0, 2.0, 0.4);
        PolyMesh boltHole = _primitives.CreateCylinder(0.25, 1.0, segments: 16);

        MeshInvariants inv = _invariants.Compute(
            _boolean.Apply(plate, boltHole.Translate(new Vec3(-1.4, -0.5, 0)), BoolOp.Difference));

        Assert.True(inv.PassesStrictGate);
        Assert.Equal(1, inv.Genus);
        Assert.InRange(inv.Volume, 3.12, 3.13);
    }
}
