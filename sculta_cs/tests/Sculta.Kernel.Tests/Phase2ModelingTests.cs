using System.Collections.Generic;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Repair;
using Sculta.Kernel.Sketch;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class Phase2ModelingTests
{
    [Fact]
    public void Sketch2D_PrimitivesFilletChamferOffsetAndBoolean_ExtrudeWatertight()
    {
        List<Pt2> rect = Sketch2D.Rect(40.0, 20.0, radius: 4.0, segs: 6);
        List<Pt2> slot = Sketch2D.Slot(24.0, 8.0);
        List<Pt2> hex = Sketch2D.RegPoly(6, 10.0);
        Assert.True(Sketch2D.SignedArea(rect) > 0.0);
        Assert.True(Sketch2D.SignedArea(slot) > 0.0);
        Assert.Equal(6, hex.Count);

        List<Pt2> chamfered = Sketch2D.Chamfer(Sketch2D.Rect(20.0, 10.0), 2.0);
        Assert.Equal(8, chamfered.Count);

        List<List<Pt2>> expanded = Sketch2D.Offset(Sketch2D.Rect(20.0, 10.0), 2.0, JoinStyle2d.Round, 6);
        Assert.Single(expanded);
        Assert.True(Sketch2D.SignedArea(expanded[0]) > 200.0);

        List<List<Pt2>> plateWithSlot = Sketch2D.Boolean([rect], [slot], BoolOp2d.Difference);
        Assert.Equal(2, plateWithSlot.Count);

        PolyMesh solid = Sketch2D.ExtrudeRegion(plateWithSlot, 0.0, 5.0);
        MeshInvariants inv = new MeshInvariantsVerifier().Compute(solid);
        Assert.True(inv.PassesStrictGate, $"Expected watertight extruded sketch, got WT={inv.Watertight} NM={inv.NonManifoldEdges} B={inv.BoundaryEdges}");
        Assert.Equal(1, inv.Genus);
    }

    [Fact]
    public void SdfSmoothBoolean_ProducesWatertightGenusZeroUnionWithFillet()
    {
        var prims = new PrimitiveFactory();
        PolyMesh a = prims.CreateBox(2.0, 2.0, 2.0);
        PolyMesh b = prims.CreateCylinder(0.6, 3.0, segments: 24);
        PolyMesh blended = SdfSmoothBoolean.Apply(a, b, SmoothBoolOp.Union, radius: 0.25, voxelSize: 0.14);

        MeshInvariants inv = new MeshInvariantsVerifier().Compute(blended);
        Assert.True(inv.PassesStrictGate, $"WT={inv.Watertight} NM={inv.NonManifoldEdges} B={inv.BoundaryEdges} vol={inv.SignedVolume}");
        Assert.True(inv.Volume > 8.0);
    }

    [Fact]
    public void MeshRepairService_CapsMissingBoxFaceToWatertight()
    {
        PolyMesh box = new PrimitiveFactory().CreateBox(2.0, 2.0, 2.0);
        var builder = new PolyMeshBuilder();
        foreach (Vec3 v in box.Vertices) builder.AddVertex(v);
        for (int i = 0; i < box.Faces.Length - 1; i++) builder.AddFace(box.Faces[i].VertexIndices.AsSpan(), 1);
        PolyMesh openBox = builder.Build();

        var (repaired, rep) = MeshRepairService.Repair(openBox);
        Assert.False(rep.WatertightBefore);
        Assert.True(rep.WatertightAfter);
        Assert.Equal(1, rep.HolesFilled);
        Assert.Equal(0, rep.BoundaryAfter);
        Assert.Equal(0, rep.NonManifoldAfter);
        Assert.True(new MeshInvariantsVerifier().Compute(repaired).PassesStrictGate);
    }

    [Fact]
    public void SpatialQueryService_KinematicSweepsAndConnectivity_Work()
    {
        var prims = new PrimitiveFactory();
        var spatial = new SpatialQueryService();

        PolyMesh baseBlock = prims.CreateBox(2.0, 2.0, 1.0);
        var sliderBuilder = new PolyMeshBuilder();
        foreach (Vec3 v in baseBlock.Vertices) sliderBuilder.AddVertex(v + new Vec3(0.0, 0.0, 1.5));
        foreach (Face f in baseBlock.Faces) sliderBuilder.AddFace(f.VertexIndices.AsSpan(), 1);
        PolyMesh upperBlock = sliderBuilder.Build();

        SweepClearanceReport clearSlide = spatial.ComputeSlideClearance(upperBlock, baseBlock, Vec3.UnitX, 4.0, steps: 8);
        Assert.False(clearSlide.Colliding);
        Assert.True(clearSlide.MinClearance > 0.4);

        SweepClearanceReport hitSlide = spatial.ComputeSlideClearance(upperBlock, baseBlock, -Vec3.UnitZ, 2.0, steps: 8);
        Assert.True(hitSlide.Colliding);

        SweepClearanceReport clearSwing = spatial.ComputeSwingClearance(upperBlock, baseBlock, Vec3.Zero, Vec3.UnitZ, 90.0, steps: 8);
        Assert.False(clearSwing.Colliding);

        var disconnected = spatial.IsAssemblyConnected([("a", baseBlock), ("b", upperBlock)]);
        Assert.False(disconnected.Connected);
        Assert.Equal(2, disconnected.ComponentCount);
    }
}
