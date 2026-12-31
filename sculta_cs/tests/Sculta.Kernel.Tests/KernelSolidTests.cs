using System;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Selectors;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class KernelSolidTests
{
    private readonly PrimitiveFactory _primitives = new();
    private readonly SelectorResolver _selectors = new();
    private readonly MeshInvariantsVerifier _invariants = new();
    private readonly SpatialQueryService _spatial = new();
    private readonly CsgBooleanEngine _boolean;
    private readonly CraftsmanshipLinter _linter;

    public KernelSolidTests()
    {
        _boolean = new CsgBooleanEngine(_invariants);
        _linter = new CraftsmanshipLinter(_spatial);
    }

    [Fact]
    public void All_Core_Primitives_Pass_Strict_Watertight_Gate()
    {
        PolyMesh[] solids =
        [
            _primitives.CreateBox(4, 2, 0.4),
            _primitives.CreateCylinder(0.5, 1.0, segments: 24),
            _primitives.CreateCone(0.6, 0.0, 1.2, segments: 24),
            _primitives.CreateSphere(1.0, segments: 24, rings: 16),
            _primitives.CreateTorus(1.0, 0.3, majorSegments: 24, minorSegments: 12),
            _primitives.CreateRevolve([(0.6, 0.0), (0.6, 0.4), (0.3, 1.0), (0.0, 1.2)], segments: 24)
        ];

        for (int i = 0; i < solids.Length; i++)
        {
            MeshInvariants inv = _invariants.Compute(solids[i]);
            Assert.True(
                inv.PassesStrictGate,
                $"Primitive index {i} failed strict gate: WT={inv.Watertight} NM={inv.NonManifoldEdges} B={inv.BoundaryEdges}");
        }

        // Torus specifically has Euler genus 1.
        MeshInvariants torusInv = _invariants.Compute(solids[4]);
        Assert.Equal(1, torusInv.Genus);
    }

    [Fact]
    public void SelectorResolver_Guards_Vertical_Edges_On_Smooth_Cylinders()
    {
        PolyMesh box = _primitives.CreateBox(2, 2, 2);
        PolyMesh cyl = _primitives.CreateCylinder(1.0, 2.0, segments: 32);

        var boxVertical = _selectors.SelectEdges(box, new EdgeSelector.Vertical());
        var cylVertical = _selectors.SelectEdges(cyl, new EdgeSelector.Vertical());
        var cylTopRim = _selectors.SelectEdges(cyl, new EdgeSelector.TopRim());

        Assert.Equal(4, boxVertical.Length);
        Assert.Empty(cylVertical); // 11.25 deg dihedral < 20 deg guard
        Assert.Equal(32, cylTopRim.Length);
    }

    [Fact]
    public void Csg_Coplanar_Union_Of_Two_Offset_Cubes_Has_Exact_Volume_12()
    {
        PolyMesh a = _primitives.CreateBox(2, 2, 2);
        PolyMesh b = _primitives.CreateBox(2, 2, 2).Translate(new Vec3(1, 0, 0));

        PolyMesh union = _boolean.Apply(a, b, BoolOp.Union);
        MeshInvariants inv = _invariants.Compute(union);

        Assert.True(inv.PassesStrictGate);
        Assert.InRange(inv.Volume, 11.95, 12.05);
    }

    [Fact]
    public void Csg_Canonical_Five_Hole_Flange_Has_Genus_5_And_Section_6_Loops()
    {
        PolyMesh plate = _primitives.CreateBox(4.0, 2.0, 0.4);
        PolyMesh centerHole = _primitives.CreateCylinder(0.5, 1.0, segments: 24);
        PolyMesh boltHole = _primitives.CreateCylinder(0.25, 1.0, segments: 16);

        PolyMesh withCenter = _boolean.Apply(plate, centerHole, BoolOp.Difference);
        PolyMesh[] bolts =
        [
            boltHole.Translate(new(-1.4, -0.5, 0)),
            boltHole.Translate(new(-1.4, 0.5, 0)),
            boltHole.Translate(new(1.4, -0.5, 0)),
            boltHole.Translate(new(1.4, 0.5, 0))
        ];

        PolyMesh flange = _boolean.ApplyBatch(withCenter, bolts, BoolOp.Difference);
        MeshInvariants inv = _invariants.Compute(flange);

        Assert.True(inv.PassesStrictGate);
        Assert.Equal(5, inv.Genus);

        // Analytical volume: 4*2*0.4 - 0.4*(pi*0.5^2 + 4*pi*0.25^2) ~= 2.572
        Assert.InRange(inv.Volume, 2.50, 2.65);

        SectionReport sec = _spatial.SliceSectionZ(flange, 0.0);
        Assert.Equal(6, sec.Loops); // 1 outer perimeter + 5 holes
        Assert.InRange(sec.Area, 6.25, 6.60);
    }

    [Fact]
    public void Spatial_And_Lint_Classify_Flush_NearGap_And_Intersecting_Assemblies()
    {
        PolyMesh basePart = _primitives.CreateBox(2, 2, 1);
        PolyMesh flushTop = _primitives.CreateBox(1, 1, 1).Translate(new(0, 0, 1.0));
        PolyMesh nearGapPart = _primitives.CreateBox(1, 1, 1).Translate(new(0, 0, 1.002));
        PolyMesh overlappingPart = _primitives.CreateBox(1, 1, 1).Translate(new(0, 0, 0.8));

        Assert.Equal(0.0, _spatial.ComputeClearance(basePart, flushTop).MinDistance, precision: 6);
        Assert.InRange(_spatial.ComputeClearance(basePart, nearGapPart).MinDistance, 0.0019, 0.0021);
        Assert.True(_spatial.ComputeClearance(basePart, overlappingPart).Intersecting);

        LintReport cleanReport = _linter.Lint(
        [
            ("base", basePart, _invariants.Compute(basePart)),
            ("cap", flushTop, _invariants.Compute(flushTop))
        ]);
        Assert.True(cleanReport.Clean);
        Assert.Single(cleanReport.Contacts);
        Assert.Equal(ContactKind.FlushContact, cleanReport.Contacts[0].Kind);

        LintReport badReport = _linter.Lint(
        [
            ("base", basePart, _invariants.Compute(basePart)),
            ("overlap", overlappingPart, _invariants.Compute(overlappingPart))
        ]);
        Assert.False(badReport.Clean);
        Assert.Contains(badReport.Findings, f => f.Code == "PART_INTERSECTION");
    }
}
