using System;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Operations;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Selectors;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Rendering;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class RenderMetadataOpsTests
{
    private readonly PrimitiveFactory _factory = new();
    private readonly MeshOperationService _ops;

    public RenderMetadataOpsTests()
    {
        var selectors = new SelectorResolver();
        _ops = new MeshOperationService(selectors, new CsgBooleanEngine(new MeshInvariantsVerifier()));
    }

    [Fact]
    public void Tangents_Attach_Deterministic_Metadata_Without_Touching_Geometry()
    {
        PolyMesh box = _factory.CreateBox(2, 2, 1);
        PolyMesh mikk = _ops.Tangents(box, TangentMode.Mikk);
        PolyMesh radial = _ops.Tangents(box, TangentMode.Radial(new Vec3(1, 2, 3), Vec3.UnitZ));

        Assert.Equal(box.GeometryFingerprint, mikk.GeometryFingerprint);
        Assert.Same(MeshRenderMeta.Empty, box.RenderMeta);
        Assert.Null(box.RenderMeta.Tangents);
        Assert.Equal(TangentKind.Mikk, mikk.RenderMeta.Tangents!.Kind);
        Assert.Equal(new Vec3(0, 0, 1), radial.RenderMeta.Tangents!.Axis);
        Assert.Equal(new Vec3(1, 2, 3), radial.RenderMeta.Tangents!.Origin);
    }

    [Fact]
    public void VColor_Bakes_Per_Corner_Colors_And_Respects_Selector()
    {
        PolyMesh box = _factory.CreateBox(2, 2, 1);
        var parameters = new VColorParams(Color: new ColorRgba(0.5f, 0.25f, 0f, 1f));
        PolyMesh painted = _ops.VColor(box, parameters);

        Assert.All(painted.Faces, face => Assert.True(face.HasColors));
        Assert.Equal(new ColorRgba(0.5f, 0.25f, 0f, 1f), painted.Faces[0].Colors[0]);
        Assert.Equal(box.GeometryFingerprint, painted.GeometryFingerprint);

        PolyMesh topOnly = _ops.VColor(box, parameters with { Selector = new FaceSelector.Top() });
        Assert.True(topOnly.Faces[0].HasColors);
        Assert.All(topOnly.Faces[1..], face => Assert.False(face.HasColors));
    }

    [Fact]
    public void VColor_Gradient_And_Toon_Steps_Are_Deterministic()
    {
        PolyMesh box = _factory.CreateBox(2, 2, 1);
        var parameters = new VColorParams(
            Color: new ColorRgba(1f, 1f, 1f, 1f),
            Low: new Vec3(0, 0, -2),
            High: new Vec3(0, 0, 2),
            Steps: 3);
        PolyMesh first = _ops.VColor(box, parameters);
        PolyMesh second = _ops.VColor(box, parameters);

        for (int f = 0; f < first.Faces.Length; f++)
        {
            Assert.Equal(first.Faces[f].Colors, second.Faces[f].Colors);
        }

        Assert.Throws<ArgumentOutOfRangeException>(
            () => _ops.VColor(box, parameters with { Steps = 1 }));
    }

    [Fact]
    public void Decal_Anchor_Replaces_By_Name_And_Pivot_Resolves()
    {
        PolyMesh box = _factory.CreateBox(2, 4, 6);
        DecalAnchor first = DecalAnchor.Create(
            "label", Vec3.UnitZ, Vec3.UnitZ, Vec3.UnitY, new Vec3(0.5, 0.25, 0.125));
        DecalAnchor second = DecalAnchor.Create(
            "label", new Vec3(0, 0, 3), Vec3.UnitZ, Vec3.UnitY, new Vec3(1, 0.5, 0.25));

        PolyMesh withFirst = _ops.AddDecalAnchor(box, first);
        PolyMesh withSecond = _ops.AddDecalAnchor(withFirst, second);

        Assert.Single(withSecond.RenderMeta.DecalAnchors);
        Assert.Equal(new Vec3(0, 0, 3), withSecond.RenderMeta.DecalAnchors[0].Origin);
        Assert.Equal(Vec3.UnitX, withSecond.RenderMeta.DecalAnchors[0].Right);

        PolyMesh based = _ops.SetPivot(box, Pivot.Base);
        Assert.Equal(new Vec3(0, 0, -3), based.RenderMeta.Pivot!.Resolve(based.Bounds));
        Assert.Equal(box.GeometryFingerprint, based.GeometryFingerprint);
        Assert.Equal(
            Vec3.Zero,
            _ops.SetPivot(box, Pivot.Center).RenderMeta.Pivot!.Resolve(box.Bounds));
    }

    [Fact]
    public void Seam_Selector_Finds_Edges_Created_By_The_Latest_Op()
    {
        var builder = new PolyMeshBuilder(4, 2);
        builder.AddVertex(new Vec3(0, 0, 0));
        builder.AddVertex(new Vec3(1, 0, 0));
        builder.AddVertex(new Vec3(0, 1, 1));
        builder.AddVertex(new Vec3(1, 1, 0));
        builder.AddFace([0, 1, 2], opId: 2, tag: "new");
        builder.AddFace([1, 0, 3], opId: 0, tag: "old");

        PolyMesh mesh = builder.Build();
        var resolver = new SelectorResolver();
        var edges = resolver.SelectEdges(mesh, new EdgeSelector.Seam());

        Assert.Single(edges);
        Assert.False(edges[0].IsBoundary);
    }
}
