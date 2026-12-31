using System;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class M2DeltaTests
{
    [Fact]
    public void Lint_Profiles_Match_Upstream_Thresholds()
    {
        LintOptions general = LintProfiles.ForProfile(LintProfile.General);
        LintOptions mechanical = LintProfiles.ForProfile(LintProfile.Mechanical);
        LintOptions print = LintProfiles.ForProfile(LintProfile.Print);

        Assert.Equal(45.0, general.ExtremeAspectRatio);
        Assert.Equal(200.0, general.SheetAspectRatio);
        Assert.Equal(3e-4, general.GrazingRatio, 12);
        Assert.Equal(25.0, mechanical.ExtremeAspectRatio);
        Assert.Equal(100.0, mechanical.SheetAspectRatio);
        Assert.Equal(5e-4, mechanical.GrazingRatio, 12);
        Assert.Equal(0.01, print.ThinWallProxyThreshold);
        Assert.Equal(20.0, print.ExtremeAspectRatio);
        Assert.Equal(80.0, print.SheetAspectRatio);
        Assert.Equal(LintProfile.Print, LintProfiles.Parse(" DFM "));
        Assert.Equal("print", LintProfiles.AsStr(LintProfile.Print));
        Assert.Throws<ArgumentException>(() => LintProfiles.Parse("unknown"));
    }

    [Fact]
    public void Boolean_Approximation_Warning_Uses_Stable_Code()
    {
        string warning = BooleanApproximation.Warning(1.5e-5);
        Assert.StartsWith("SCULTA_BOOLEAN_APPROXIMATE:", warning, StringComparison.Ordinal);
        Assert.Contains("1.500000000e-005 model units", warning, StringComparison.Ordinal);
        Assert.Contains("unknown model units", BooleanApproximation.Warning(null), StringComparison.Ordinal);
        Assert.Equal("SCULTA_BOOLEAN_APPROXIMATE", BooleanApproximation.Code);
    }

    [Fact]
    public void Geometry_Fingerprint_Is_Stable_And_Invalidated_By_Edits()
    {
        PolyMesh box = new PrimitiveFactory().CreateBox(2, 3, 4);
        PolyMesh copy = new PrimitiveFactory().CreateBox(2, 3, 4);
        Assert.Equal(box.GeometryFingerprint, copy.GeometryFingerprint);

        PolyMesh moved = box.Translate(new Vec3(1, 0, 0));
        Assert.NotEqual(box.GeometryFingerprint, moved.GeometryFingerprint);

        PolyMesh certified = box.WithCertificates(true, true);
        Assert.Equal(box.GeometryFingerprint, certified.GeometryFingerprint);
        Assert.True(certified.ManifoldCertified);
        Assert.False(moved.ManifoldCertified);
    }

    [Fact]
    public void Certified_Verifier_Matches_Full_Verifier_On_Valid_Proof()
    {
        PolyMesh box = new PrimitiveFactory().CreateBox(2, 3, 4);
        PolyMesh certified = box.WithCertificates(true, true);
        var verifier = new MeshInvariantsVerifier();

        MeshInvariants full = verifier.Compute(certified);
        MeshInvariants fast = verifier.ComputeCertified(certified);
        Assert.Equal(full.Verts, fast.Verts);
        Assert.Equal(full.Edges, fast.Edges);
        Assert.Equal(full.Faces, fast.Faces);
        Assert.Equal(full.Tris, fast.Tris);
        Assert.Equal(full.Watertight, fast.Watertight);
        Assert.Equal(full.NonManifoldEdges, fast.NonManifoldEdges);
        Assert.Equal(full.BoundaryEdges, fast.BoundaryEdges);
        Assert.Equal(full.Euler, fast.Euler);
        Assert.Equal(full.Genus, fast.Genus);
        Assert.Equal(full.ConsistentWinding, fast.ConsistentWinding);
        Assert.Equal(full.DegenerateFaces, fast.DegenerateFaces);
        Assert.Equal(full.NanVerts, fast.NanVerts);
        Assert.Equal(full.Components, fast.Components);
        Assert.Equal(full.SignedVolume, fast.SignedVolume, 12);
        Assert.Equal(full.Volume, fast.Volume, 12);
        Assert.Equal(full.SurfaceArea, fast.SurfaceArea, 12);
        Assert.Equal(full.NonManifoldVerts, fast.NonManifoldVerts);
        Assert.Equal(full.Tags, fast.Tags);
    }
}
