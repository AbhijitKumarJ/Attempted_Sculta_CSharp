using System;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Operations;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Selectors;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class OperationsAndMechanicalTests
{
    private readonly PrimitiveFactory _primitives = new();
    private readonly SelectorResolver _selectors = new();
    private readonly MeshInvariantsVerifier _invariants = new();
    private readonly SpatialQueryService _spatial = new();
    private readonly CsgBooleanEngine _boolean;
    private readonly MeshOperationService _ops;

    public OperationsAndMechanicalTests()
    {
        _boolean = new CsgBooleanEngine(_invariants);
        _ops = new MeshOperationService(_selectors, _boolean);
    }

    [Fact]
    public void Mechanical_Primitives_All_Pass_Strict_Watertight_Gate()
    {
        PolyMesh pipe = _primitives.CreatePipe(outerRadius: 1.0, innerRadius: 0.6, height: 2.0, segments: 32);
        PolyMesh gearSolid = _primitives.CreateGear(teeth: 16, module: 0.2, height: 0.5);
        PolyMesh gearBored = _primitives.CreateGear(teeth: 16, module: 0.2, height: 0.5, boreRadius: 0.5);
        PolyMesh thread = _primitives.CreateThread(
            minorRadius: 2.4, majorRadius: 3.0, pitch: 1.0, turns: 4.0, segmentsPerTurn: 24);
        PolyMesh tube = _primitives.CreateTube(
            [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(1, 1, 1)], radius: 0.12, ringSegments: 12);
        PolyMesh arcHandle = _primitives.CreateArcTube(
            new Vec3(0.5, 0, 0.5), radiusX: 0.25, radiusZ: 0.28, startDeg: -90, endDeg: 90, tubeRadius: 0.06);
        PolyMesh label = _primitives.CreateText3D("SCULTA-04", height: 1.0, depth: 0.2);

        MeshInvariants pipeInv = _invariants.Compute(pipe);
        Assert.True(pipeInv.PassesStrictGate);
        Assert.Equal(1, pipeInv.Genus);

        MeshInvariants gearSolidInv = _invariants.Compute(gearSolid);
        Assert.True(gearSolidInv.PassesStrictGate);
        Assert.Equal(0, gearSolidInv.Genus);

        MeshInvariants gearBoredInv = _invariants.Compute(gearBored);
        Assert.True(gearBoredInv.PassesStrictGate);
        Assert.Equal(1, gearBoredInv.Genus);

        Assert.True(_invariants.Compute(thread).PassesStrictGate);
        Assert.True(_invariants.Compute(tube).PassesStrictGate);
        Assert.True(_invariants.Compute(arcHandle).PassesStrictGate);
        Assert.True(_invariants.Compute(label).PassesStrictGate);
    }

    [Fact]
    public void Meshing_Spur_Gears_Have_Positive_Clearance_At_Canonical_Center_Distance()
    {
        const double module = 1.0;
        const int z1 = 12;
        const int z2 = 16;

        PolyMesh g1 = _primitives.CreateGear(z1, module, height: 5.0, boreRadius: 2.0);
        double centerDist = module * (z1 + z2) * 0.5;
        Transform3D placeG2 = Transform3D.Compose(
            Transform3D.FromTranslation(new Vec3(centerDist, 0.0, 0.0)),
            Transform3D.FromAxisAngle(Axis.Z, (180.0 / z2) * (System.Math.PI / 180.0)));
        PolyMesh g2 = _primitives.CreateGear(z2, module, height: 5.0, boreRadius: 2.0).Transform(placeG2);

        ClearanceReport clr = _spatial.ComputeClearance(g1, g2);
        Assert.False(clr.Intersecting);
        Assert.True(clr.MinDistance > 0.0);
    }

    [Fact]
    public void Chained_TopRim_And_BottomRim_Bevel_Matches_OuterRim_On_Hex_Nut()
    {
        PolyMesh hex = _primitives.CreateCylinder(radius: 1.0, height: 0.8, segments: 6);

        PolyMesh chainedTopThenBot = _ops.Bevel(
            _ops.Bevel(hex, new EdgeSelector.TopRim(), 0.1, segments: 1).Mesh,
            new EdgeSelector.BottomRim(), 0.1, segments: 1).Mesh;

        PolyMesh chainedBotThenTop = _ops.Bevel(
            _ops.Bevel(hex, new EdgeSelector.BottomRim(), 0.1, segments: 1).Mesh,
            new EdgeSelector.TopRim(), 0.1, segments: 1).Mesh;

        PolyMesh outerRim = _ops.Bevel(hex, new EdgeSelector.OuterRim(), 0.1, segments: 1).Mesh;

        MeshInvariants inv1 = _invariants.Compute(chainedTopThenBot);
        MeshInvariants inv2 = _invariants.Compute(chainedBotThenTop);
        MeshInvariants invOuter = _invariants.Compute(outerRim);

        Assert.True(inv1.PassesStrictGate);
        Assert.True(inv2.PassesStrictGate);
        Assert.True(invOuter.PassesStrictGate);

        Assert.Equal(invOuter.Volume, inv1.Volume, precision: 6);
        Assert.Equal(invOuter.Volume, inv2.Volume, precision: 6);
        Assert.Equal(1.0, chainedTopThenBot.Bounds.Max.X, precision: 6);
    }

    [Fact]
    public void Bevel_Clamps_Width_On_Thin_Bar_And_Warns_On_General_Fallback()
    {
        PolyMesh thinBar = _primitives.CreateBox(0.2, 4.0, 4.0);
        BevelResult clamped = _ops.Bevel(thinBar, new EdgeSelector.TopRim(), width: 0.5, segments: 3);
        Assert.True(_invariants.Compute(clamped.Mesh).PassesStrictGate);
        Assert.NotNull(clamped.Warning);
        Assert.Contains("clamped", clamped.Warning, StringComparison.OrdinalIgnoreCase);

        PolyMesh cube = _primitives.CreateBox(2.0, 2.0, 2.0);
        BevelResult general = _ops.Bevel(cube, new EdgeSelector.All(), width: 0.3, segments: 4);
        Assert.True(_invariants.Compute(general.Mesh).PassesStrictGate);
        Assert.NotNull(general.Warning);
        Assert.Contains("fell back to 1-segment chamfer", general.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Extrude_Inset_Subsurf_And_Shell_Maintain_Watertight_Solids()
    {
        PolyMesh box = _primitives.CreateBox(2.0, 2.0, 1.0);

        PolyMesh extruded = _ops.Extrude(box, new FaceSelector.Top(), distance: 0.5);
        MeshInvariants extInv = _invariants.Compute(extruded);
        Assert.True(extInv.PassesStrictGate);
        Assert.InRange(extInv.Volume, 5.99, 6.01);

        PolyMesh inset = _ops.Inset(box, new FaceSelector.Top(), amount: 0.25, depth: 0.2);
        Assert.True(_invariants.Compute(inset).PassesStrictGate);

        PolyMesh pocketed = _ops.Extrude(inset, new FaceSelector.Tag("inset"), distance: -0.4);
        MeshInvariants pockInv = _invariants.Compute(pocketed);
        Assert.True(pockInv.PassesStrictGate);
        Assert.True(pockInv.Volume < extInv.Volume);

        PolyMesh subCreased = _ops.SubdivideCatmullClark(box, levels: 2, preserveCreases: true);
        Assert.True(_invariants.Compute(subCreased).PassesStrictGate);

        PolyMesh shelled = _ops.Shell(box, thickness: 0.15, openTop: true);
        MeshInvariants shellInv = _invariants.Compute(shelled);
        Assert.True(shellInv.PassesStrictGate);
        Assert.True(shellInv.Volume < 4.0);
    }

    [Fact]
    public void Solidify_Builds_OpenTop_Enclosure_And_Rejects_Inverting_Thickness()
    {
        PolyMesh housing = _primitives.CreateBox(2.0, 2.0, 1.2);
        PolyMesh enclosure = _ops.Solidify(housing, thickness: 0.12, offset: -1.0, openTop: true);

        MeshInvariants inv = _invariants.Compute(enclosure);
        Assert.True(inv.PassesStrictGate);
        Assert.True(inv.Volume < 4.8);

        PolyMesh thin = _primitives.CreateBox(0.4, 0.4, 1.0);
        Assert.Throws<InvalidOperationException>(() =>
            _ops.Solidify(thin, thickness: 0.35, offset: -1.0, openTop: true));
    }

    [Fact]
    public void Patterns_Mirror_And_Relational_Placement_Produce_Exact_Coordinates()
    {
        PolyMesh pillar = _primitives.CreateBox(0.5, 0.5, 1.0);
        PolyMesh basePlate = _primitives.CreateBox(4.0, 4.0, 0.4);

        PolyMesh placed = _ops.PlaceOn(pillar, basePlate, gap: 0.0);
        Assert.Equal(0.2, placed.Bounds.Min.Z, precision: 6);
        Assert.Equal(0.0, _spatial.ComputeClearance(basePlate, placed).MinDistance, precision: 6);

        PolyMesh aligned = _ops.AlignZ0(basePlate, 0.0);
        Assert.Equal(0.0, aligned.Bounds.Min.Z, precision: 6);

        PolyMesh linear = _ops.PatternLinear(pillar, count: 4, step: new Vec3(1.5, 0, 0));
        MeshInvariants linInv = _invariants.Compute(linear);
        Assert.True(linInv.PassesStrictGate);
        Assert.Equal(4, linInv.Components);
        Assert.InRange(linInv.Volume, 0.99, 1.01);

        PolyMesh radial = _ops.PatternRadial(pillar, count: 6, radius: 2.0, axis: Axis.Z);
        MeshInvariants radInv = _invariants.Compute(radial);
        Assert.True(radInv.PassesStrictGate);
        Assert.Equal(6, radInv.Components);

        PolyMesh shifted = _primitives.CreateBox(2.0, 1.0, 1.0).Translate(new Vec3(0.5, 0, 0));
        PolyMesh mirrored = _ops.Mirror(shifted, Axis.X, unionWithOriginal: true);
        MeshInvariants mirInv = _invariants.Compute(mirrored);
        Assert.True(mirInv.PassesStrictGate);
        Assert.InRange(mirInv.Volume, 2.95, 3.05);
    }

    [Fact]
    public void Bevel_Vertical_After_Hole_Cut_Matches_Bevel_Before_Cut()
    {
        PolyMesh hole = _primitives.CreateCylinder(radius: 0.5, height: 1.0, segments: 32);

        PolyMesh cutThenBevel = _ops.Bevel(
            _boolean.Apply(_primitives.CreateBox(4.0, 2.0, 0.4), hole, BoolOp.Difference),
            new EdgeSelector.Vertical(), width: 0.2, segments: 3).Mesh;

        PolyMesh bevelThenCut = _boolean.Apply(
            _ops.Bevel(_primitives.CreateBox(4.0, 2.0, 0.4), new EdgeSelector.Vertical(), width: 0.2, segments: 3).Mesh,
            hole, BoolOp.Difference);

        MeshInvariants invAfter = _invariants.Compute(cutThenBevel);
        MeshInvariants invBefore = _invariants.Compute(bevelThenCut);

        Assert.True(invAfter.PassesStrictGate);
        Assert.Equal(1, invAfter.Genus);
        Assert.InRange(System.Math.Abs(invAfter.Volume - invBefore.Volume), 0.0, 1e-3);

        SectionReport sec = _spatial.SliceSectionZ(cutThenBevel, 0.0);
        Assert.Equal(2, sec.Loops);
    }

    [Fact]
    public void Bevel_General_Polyhedron_Supports_Partial_Edge_Sets_And_Is_Deterministic()
    {
        PolyMesh box = _primitives.CreateBox(2.0, 1.0, 1.0);
        var topFrontEdge = new EdgeSelector.And(
            new EdgeSelector.TopRim(),
            new EdgeSelector.BetweenTags("top", "front"));

        BevelResult partial = _ops.Bevel(box, topFrontEdge, width: 0.15, segments: 1);
        MeshInvariants partialInv = _invariants.Compute(partial.Mesh);
        Assert.True(partialInv.PassesStrictGate);
        Assert.True(partialInv.Volume < 2.0);

        PolyMesh first = _ops.Bevel(box, new EdgeSelector.All(), width: 0.1, segments: 1).Mesh;
        Assert.True(_invariants.Compute(first).PassesStrictGate);

        for (int run = 0; run < 8; run++)
        {
            PolyMesh repeat = _ops.Bevel(box, new EdgeSelector.All(), width: 0.1, segments: 1).Mesh;
            Assert.Equal(first.Vertices.Length, repeat.Vertices.Length);
            Assert.Equal(first.Faces.Length, repeat.Faces.Length);
            for (int i = 0; i < first.Vertices.Length; i++)
            {
                Assert.Equal(first.Vertices[i], repeat.Vertices[i]);
            }
        }
    }
}
