using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class CraftsmanshipLinterTests
{
    private readonly PrimitiveFactory _factory = new();
    private readonly MeshInvariantsVerifier _verifier = new();
    private readonly CraftsmanshipLinter _linter;

    public CraftsmanshipLinterTests()
    {
        _linter = new CraftsmanshipLinter(new SpatialQueryService());
    }

    [Fact]
    public void Clean_Box_Produces_Zero_Findings_And_Minimal_Text()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        LintReport report = _linter.Lint([CreatePart("box", box)]);

        Assert.True(report.Clean);
        Assert.Empty(report.Findings);
        Assert.Empty(report.Contacts);
        Assert.Equal("LINT clean", report.Text);
    }

    [Fact]
    public void Raw_Box_Check_Is_Opt_In()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        LintReport without = _linter.Lint([CreatePart("box", box)]);
        LintReport with = _linter.Lint(
            [CreatePart("box", box)],
            new LintOptions(IncludeRawBox: true));

        Assert.DoesNotContain(without.Findings, finding => finding.Code == "RAW_BOX");
        LintFinding finding = Assert.Single(with.Findings);
        Assert.Equal("RAW_BOX", finding.Code);
        Assert.Equal(LintSeverity.Info, finding.Severity);
        Assert.Equal("box", finding.Part);
        Assert.False(with.Clean);
    }

    [Fact]
    public void Thin_Wall_And_Extreme_Aspect_Are_Reported()
    {
        PolyMesh plate = _factory.CreateBox(10, 10, 0.001);

        LintReport report = _linter.Lint([CreatePart("plate", plate)]);

        Assert.Contains(report.Findings, finding => finding.Code == "THIN_WALL");
        Assert.Contains(report.Findings, finding => finding.Code == "EXTREME_ASPECT");
        Assert.All(report.Findings, finding => Assert.Equal(LintSeverity.Warn, finding.Severity));
        Assert.Contains("THIN_WALL", report.Text, StringComparison.Ordinal);
        Assert.Contains("EXTREME_ASPECT", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_Mesh_Is_Flagged_As_Non_Manifold()
    {
        PolyMesh open = BuildOpenQuad();
        MeshInvariants invariants = _verifier.Compute(open);

        LintReport report = _linter.Lint([("open", open, invariants)]);

        LintFinding finding = Assert.Single(report.Findings);
        Assert.Equal("INVALID_SOLID", finding.Code);
        Assert.Equal(LintSeverity.Warn, finding.Severity);
        Assert.Contains("WT=False", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Intersecting_Assembly_Parts_Are_Reported()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        LintReport report = _linter.Lint(
        [
            CreatePart("a", box),
            CreatePart("b", box.Translate(new Vec3(0.5, 0, 0)))
        ]);

        LintFinding finding = Assert.Single(report.Findings);
        Assert.Equal("PART_INTERSECTION", finding.Code);
        Assert.Equal(LintSeverity.Warn, finding.Severity);
        Assert.Equal("a<->b", finding.Part);

        PartContact contact = Assert.Single(report.Contacts);
        Assert.Equal(ContactKind.Intersecting, contact.Kind);
        Assert.Contains("CONTACT a <-> b: INTERSECTING", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Near_Gap_Assembly_Parts_Are_Reported_As_Warning()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        LintReport report = _linter.Lint(
        [
            CreatePart("a", box),
            CreatePart("b", box.Translate(new Vec3(1.002, 0, 0)))
        ]);

        LintFinding finding = Assert.Single(report.Findings);
        Assert.Equal("GRAZING_GAP", finding.Code);
        Assert.Equal(LintSeverity.Warn, finding.Severity);
        Assert.Equal(ContactKind.NearGap, Assert.Single(report.Contacts).Kind);
    }

    [Fact]
    public void Flush_Assembly_Is_Contact_But_Not_A_Finding()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        LintReport report = _linter.Lint(
        [
            CreatePart("a", box),
            CreatePart("b", box.Translate(new Vec3(1, 0, 0)))
        ]);

        Assert.True(report.Clean);
        Assert.Empty(report.Findings);
        PartContact contact = Assert.Single(report.Contacts);
        Assert.Equal(ContactKind.FlushContact, contact.Kind);
        Assert.Equal(0.0, contact.MinDistance, 12);
        Assert.Contains("CONTACT a <-> b: CONTACT", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Findings_Are_Ordered_By_Part_Input_Order()
    {
        PolyMesh thin = _factory.CreateBox(10, 10, 0.001);
        PolyMesh open = BuildOpenQuad();

        LintReport report = _linter.Lint(
        [
            CreatePart("thin", thin),
            ("open", open, _verifier.Compute(open))
        ]);

        int firstThin = IndexOfCode(report.Findings, "THIN_WALL");
        int openFlag = IndexOfCode(report.Findings, "INVALID_SOLID");
        Assert.True(firstThin >= 0 && openFlag >= 0);
        Assert.True(firstThin < openFlag);
    }

    [Fact]
    public void Deterministic_Lint_Runs_Produce_Identical_Reports()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);
        var parts = new List<(string Name, PolyMesh Mesh, MeshInvariants Invariants)>
        {
            CreatePart("a", box),
            CreatePart("b", box.Translate(new Vec3(1.002, 0, 0))),
            CreatePart("c", box.Translate(new Vec3(10, 0, 0)))
        };

        LintReport first = _linter.Lint(parts);
        LintReport second = new CraftsmanshipLinter(new SpatialQueryService()).Lint(parts);

        Assert.Equal(first.Clean, second.Clean);
        Assert.Equal(first.Findings, second.Findings);
        Assert.Equal(first.Contacts, second.Contacts);
        Assert.Equal(first.Text, second.Text);
    }

    [Fact]
    public void Empty_Input_Is_Clean_And_Empty()
    {
        LintReport report = _linter.Lint([]);

        Assert.True(report.Clean);
        Assert.Empty(report.Findings);
        Assert.Empty(report.Contacts);
        Assert.Equal("LINT clean", report.Text);
    }

    [Fact]
    public void Null_Arguments_Are_Rejected()
    {
        Assert.Throws<ArgumentNullException>(() => _linter.Lint(null!));
        Assert.Throws<ArgumentNullException>(() => new CraftsmanshipLinter(null!));
    }

    private (string, PolyMesh, MeshInvariants) CreatePart(string name, PolyMesh mesh) =>
        (name, mesh, _verifier.Compute(mesh));

    private static int IndexOfCode(ImmutableArray<LintFinding> findings, string code)
    {
        for (int i = 0; i < findings.Length; i++)
        {
            if (findings[i].Code == code)
            {
                return i;
            }
        }

        return -1;
    }

    private static PolyMesh BuildOpenQuad()
    {
        var builder = new PolyMeshBuilder(vertexCapacity: 4, faceCapacity: 2);
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(1, 1, 0));
        int v3 = builder.AddVertex(new Vec3(0, 1, 0));
        builder.AddFace([v0, v1, v2], 0, "surface");
        builder.AddFace([v0, v2, v3], 0, "surface");
        return builder.Build();
    }
}
