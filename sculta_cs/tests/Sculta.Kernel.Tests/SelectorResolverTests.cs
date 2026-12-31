using System;
using System.Collections.Immutable;
using System.Linq;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Selectors;
using Sculta.Primitives.Math;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class SelectorResolverTests
{
    private readonly PrimitiveFactory _factory = new();
    private readonly SelectorResolver _resolver = new();

    [Fact]
    public void Box_Face_Selectors_Resolve_Semantic_Cardinals()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        Assert.Equal([0, 1, 2, 3, 4, 5], FaceIndices(box, new FaceSelector.All()));
        Assert.Equal([0], FaceIndices(box, new FaceSelector.Top()));
        Assert.Equal([1], FaceIndices(box, new FaceSelector.Bottom()));
        Assert.Equal([2], FaceIndices(box, new FaceSelector.Front()));
        Assert.Equal([3], FaceIndices(box, new FaceSelector.Back()));
        Assert.Equal([4], FaceIndices(box, new FaceSelector.Left()));
        Assert.Equal([5], FaceIndices(box, new FaceSelector.Right()));
        Assert.Equal([2, 3, 4, 5], FaceIndices(box, new FaceSelector.Sides()));

        Assert.Equal([0], FaceIndices(box, new FaceSelector.Tag("top")));
        Assert.Equal([0], FaceIndices(box, new FaceSelector.Normal(Vec3.UnitZ, 1.0)));
        Assert.Equal([1], FaceIndices(box, new FaceSelector.Normal(-Vec3.UnitZ, 1.0)));
        Assert.Equal([2], FaceIndices(box, new FaceSelector.Normal(-Vec3.UnitY, 1.0)));
    }

    [Fact]
    public void Box_Face_Selectors_Resolve_Extrema_And_Coordinates()
    {
        PolyMesh box = _factory.CreateBox(2, 4, 6);

        Assert.Equal([0], FaceIndices(box, new FaceSelector.MaxZ()));
        Assert.Equal([1], FaceIndices(box, new FaceSelector.MinZ()));
        Assert.Equal([5], FaceIndices(box, new FaceSelector.MaxX()));
        Assert.Equal([4], FaceIndices(box, new FaceSelector.MinX()));
        Assert.Equal([3], FaceIndices(box, new FaceSelector.MaxY()));
        Assert.Equal([2], FaceIndices(box, new FaceSelector.MinY()));
        Assert.Equal([0], FaceIndices(box, new FaceSelector.CoordGreaterThan(Axis.Z, 2.9)));
        Assert.Equal([1], FaceIndices(box, new FaceSelector.CoordLessThan(Axis.Z, -2.9)));
    }

    [Fact]
    public void Face_Selector_Composition_Is_Set_Algebra()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        Assert.Equal(
            [0],
            FaceIndices(box, new FaceSelector.And(new FaceSelector.Top(), new FaceSelector.Tag("top"))));
        Assert.Equal(
            [0, 1],
            FaceIndices(box, new FaceSelector.Or(new FaceSelector.Top(), new FaceSelector.Bottom())));
        Assert.Equal(
            [1, 2, 3, 4, 5],
            FaceIndices(box, new FaceSelector.Not(new FaceSelector.Top())));
        Assert.Empty(FaceIndices(box, new FaceSelector.Not(new FaceSelector.All())));
        Assert.Empty(FaceIndices(box, new FaceSelector.And(new FaceSelector.Top(), new FaceSelector.Bottom())));
    }

    [Fact]
    public void Face_Selector_Operation_Filter_Uses_Face_OpId()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1, opId: 9);

        Assert.Equal([0, 1, 2, 3, 4, 5], FaceIndices(box, new FaceSelector.Op(9)));
        Assert.Empty(FaceIndices(box, new FaceSelector.Op(10)));
    }

    [Fact]
    public void Box_Edge_Selectors_Resolve_Rims_And_Sharp_Corners()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        Assert.Equal(12, EdgeKeys(box, new EdgeSelector.All()).Length);
        Assert.Equal(4, EdgeKeys(box, new EdgeSelector.Vertical()).Length);
        Assert.Equal(8, EdgeKeys(box, new EdgeSelector.Horizontal()).Length);
        Assert.Equal(4, EdgeKeys(box, new EdgeSelector.TopRim()).Length);
        Assert.Equal(4, EdgeKeys(box, new EdgeSelector.BottomRim()).Length);
        Assert.Equal(8, EdgeKeys(box, new EdgeSelector.OuterRim()).Length);
        Assert.Equal(12, EdgeKeys(box, new EdgeSelector.Sharp(30.0)).Length);
        Assert.Empty(EdgeKeys(box, new EdgeSelector.Boundary()));
        Assert.Equal(4, EdgeKeys(box, new EdgeSelector.Tag("top")).Length);
        Assert.Equal(4, EdgeKeys(box, new EdgeSelector.OnFaces(new FaceSelector.Tag("top"))).Length);
        Assert.Single(EdgeKeys(box, new EdgeSelector.BetweenTags("top", "front")));
        Assert.Single(EdgeKeys(box, new EdgeSelector.Between(new FaceSelector.Top(), new FaceSelector.Front())));
        Assert.Empty(EdgeKeys(box, new EdgeSelector.Between(new FaceSelector.Top(), new FaceSelector.Bottom())));
    }

    [Fact]
    public void Edge_Selector_Composition_Is_Set_Algebra()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        Assert.Equal(
            4,
            EdgeKeys(box, new EdgeSelector.And(new EdgeSelector.Horizontal(), new EdgeSelector.TopRim())).Length);
        Assert.Equal(
            8,
            EdgeKeys(box, new EdgeSelector.Or(new EdgeSelector.Vertical(), new EdgeSelector.TopRim())).Length);
        Assert.Equal(12, EdgeKeys(box, new EdgeSelector.Not(new EdgeSelector.Boundary())).Length);
        Assert.Empty(EdgeKeys(box, new EdgeSelector.Not(new EdgeSelector.All())));
    }

    [Fact]
    public void Cylinder_Rims_And_Smooth_Vertical_Guard_Are_Exact()
    {
        const int segments = 32;
        PolyMesh cylinder = _factory.CreateCylinder(1.0, 2.0, segments);

        Assert.Equal(segments, EdgeKeys(cylinder, new EdgeSelector.TopRim()).Length);
        Assert.Equal(segments, EdgeKeys(cylinder, new EdgeSelector.BottomRim()).Length);
        Assert.Equal(2 * segments, EdgeKeys(cylinder, new EdgeSelector.OuterRim()).Length);
        Assert.Empty(EdgeKeys(cylinder, new EdgeSelector.Vertical()));
        Assert.Empty(EdgeKeys(cylinder, new EdgeSelector.Boundary()));
        Assert.Equal(
            segments,
            EdgeKeys(cylinder, new EdgeSelector.BetweenTags("top", "side")).Length);
        Assert.Equal(
            segments,
            EdgeKeys(cylinder, new EdgeSelector.Between(new FaceSelector.Top(), new FaceSelector.Sides())).Length);
        Assert.Equal(
            2 * segments,
            EdgeKeys(cylinder, new EdgeSelector.OnFaces(new FaceSelector.Top())).Length
            + EdgeKeys(cylinder, new EdgeSelector.OnFaces(new FaceSelector.Bottom())).Length);
    }

    [Fact]
    public void Edge_Results_Are_Sorted_By_Canonical_Key()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);
        ResolvedEdge[] edges = _resolver.SelectEdges(box, new EdgeSelector.All()).ToArray();

        for (int i = 1; i < edges.Length; i++)
        {
            Assert.True(edges[i - 1].Key < edges[i].Key);
        }

        Assert.All(edges, edge => Assert.True(edge.VertexA < edge.VertexB));
        Assert.All(edges, edge => Assert.True(edge.FaceA < edge.FaceB));
    }

    [Fact]
    public void Resolver_Is_Deterministic_Across_Repeated_Calls()
    {
        PolyMesh box = _factory.CreateBox(2, 3, 4);

        int[] firstFaces = FaceIndices(box, new FaceSelector.All());
        int[] secondFaces = FaceIndices(box, new FaceSelector.All());
        ulong[] firstEdges = EdgeKeys(box, new EdgeSelector.All());
        ulong[] secondEdges = EdgeKeys(box, new EdgeSelector.All());

        Assert.Equal(firstFaces, secondFaces);
        Assert.Equal(firstEdges, secondEdges);
    }

    [Fact]
    public void Empty_Mesh_Resolves_To_Empty_Results()
    {
        Assert.Empty(_resolver.SelectFaces(PolyMesh.Empty, new FaceSelector.All()));
        Assert.Empty(_resolver.SelectEdges(PolyMesh.Empty, new EdgeSelector.All()));
    }

    [Fact]
    public void Null_Arguments_Are_Rejected()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);

        Assert.Throws<ArgumentNullException>(() => _resolver.SelectFaces(null!, new FaceSelector.All()));
        Assert.Throws<ArgumentNullException>(() => _resolver.SelectFaces(box, null!));
        Assert.Throws<ArgumentNullException>(() => _resolver.SelectEdges(null!, new EdgeSelector.All()));
        Assert.Throws<ArgumentNullException>(() => _resolver.SelectEdges(box, null!));
    }

    [Fact]
    public void Tag_Selectors_On_Sphere_Resolve_Cap_Faces()
    {
        PolyMesh sphere = _factory.CreateSphere(1.0, 24, 16);
        ImmutableArray<int> topByTag = _resolver.SelectFaces(sphere, new FaceSelector.Tag("top"));
        ImmutableArray<int> bottomByTag = _resolver.SelectFaces(sphere, new FaceSelector.Tag("bottom"));
        ImmutableArray<int> topByNormal = _resolver.SelectFaces(sphere, new FaceSelector.Top());
        ImmutableArray<int> bottomByNormal = _resolver.SelectFaces(sphere, new FaceSelector.Bottom());

        Assert.Equal(24, topByTag.Length);
        Assert.Equal(24, bottomByTag.Length);
        Assert.Equal(96, topByNormal.Length);
        Assert.Equal(96, bottomByNormal.Length);
        Assert.All(topByTag, index => Assert.Contains(index, topByNormal));
        Assert.All(bottomByTag, index => Assert.Contains(index, bottomByNormal));
    }

    private int[] FaceIndices(PolyMesh mesh, FaceSelector selector) =>
        _resolver.SelectFaces(mesh, selector).ToArray();

    private ulong[] EdgeKeys(PolyMesh mesh, EdgeSelector selector)
    {
        ImmutableArray<ResolvedEdge> edges = _resolver.SelectEdges(mesh, selector);
        var keys = new ulong[edges.Length];
        for (int i = 0; i < edges.Length; i++)
        {
            keys[i] = edges[i].Key;
        }

        return keys;
    }
}
