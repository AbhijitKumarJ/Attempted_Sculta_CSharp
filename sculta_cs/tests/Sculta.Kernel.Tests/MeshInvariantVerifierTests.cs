using System;
using System.Collections.Immutable;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class MeshInvariantVerifierTests
{
    private readonly PrimitiveFactory _factory = new();
    private readonly MeshInvariantsVerifier _verifier = new();

    [Fact]
    public void Box_Report_Matches_Exact_Cuboid_Values()
    {
        PolyMesh box = _factory.CreateBox(1, 2, 3);
        MeshInvariants report = _verifier.Compute(box);

        Assert.Equal(8, report.Verts);
        Assert.Equal(12, report.Edges);
        Assert.Equal(6, report.Faces);
        Assert.Equal(12, report.Tris);
        Assert.True(report.Watertight);
        Assert.Equal(0, report.NonManifoldEdges);
        Assert.Equal(0, report.NonManifoldVerts);
        Assert.Equal(0, report.BoundaryEdges);
        Assert.Equal(2, report.Euler);
        Assert.Equal(0, report.Genus);
        Assert.True(report.ConsistentWinding);
        Assert.Equal(0, report.DegenerateFaces);
        Assert.Equal(0, report.NanVerts);
        Assert.Equal(1, report.Components);
        Assert.Equal(6.0, report.SignedVolume, 9);
        Assert.Equal(6.0, report.Volume, 9);
        Assert.Equal(22.0, report.SurfaceArea, 9);
        Assert.Equal([-0.5, -1.0, -1.5], report.BboxMin);
        Assert.Equal([0.5, 1.0, 1.5], report.BboxMax);
        Assert.Equal([1.0, 2.0, 3.0], report.Size);
        Assert.Equal(1, report.Tags["top"]);
        Assert.Equal(1, report.Tags["bottom"]);
        Assert.True(report.PassesStrictGate);
    }

    [Fact]
    public void Torus_Report_Detects_Genus_One()
    {
        MeshInvariants report = _verifier.Compute(_factory.CreateTorus(2, 0.5, 32, 16));

        Assert.True(report.Watertight);
        Assert.Equal(0, report.Euler);
        Assert.Equal(1, report.Genus);
        Assert.Equal(1, report.Components);
        Assert.True(report.SignedVolume > 0.0);
        Assert.True(report.PassesStrictGate);
    }

    [Theory]
    [MemberData(nameof(ClosedPrimitives))]
    public void Closed_Primitives_Pass_Strict_Gate(string name, Func<PolyMesh> create)
    {
        MeshInvariants report = _verifier.Compute(create());

        Assert.True(report.Watertight, name);
        Assert.Equal(0, report.NonManifoldEdges);
        Assert.Equal(0, report.NonManifoldVerts);
        Assert.Equal(0, report.BoundaryEdges);
        Assert.Equal(0, report.NanVerts);
        Assert.Equal(1, report.Components);
        Assert.True(report.SignedVolume > 0.0);
        Assert.True(report.PassesStrictGate, name);
    }

    public static TheoryData<string, Func<PolyMesh>> ClosedPrimitives => new()
    {
        { "box", () => new PrimitiveFactory().CreateBox(1, 1, 1) },
        { "cylinder", () => new PrimitiveFactory().CreateCylinder(1, 1, 32) },
        { "cone", () => new PrimitiveFactory().CreateCone(1, 0, 1, 32) },
        { "frustum", () => new PrimitiveFactory().CreateCone(1, 0.5, 1, 32) },
        { "sphere", () => new PrimitiveFactory().CreateSphere(1, 24, 16) },
        { "torus", () => new PrimitiveFactory().CreateTorus(2, 0.5, 32, 16) },
        { "revolve", () => new PrimitiveFactory().CreateRevolve([(0.0, -1.0), (1.0, 0.0), (0.0, 1.0)], 32) },
        {
            "loft",
            () => new PrimitiveFactory().CreateLoft(
            [
                new Vec3[] { new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0) },
                new Vec3[] { new(-1, -1, 1), new(1, -1, 1), new(1, 1, 1), new(-1, 1, 1) }
            ])
        }
    };

    [Fact]
    public void Empty_Mesh_Report_Is_Zeroed_And_Fails_Strict_Gate()
    {
        MeshInvariants report = _verifier.Compute(PolyMesh.Empty);

        Assert.Equal(0, report.Verts);
        Assert.Equal(0, report.Edges);
        Assert.Equal(0, report.Faces);
        Assert.Equal(0, report.Tris);
        Assert.False(report.Watertight);
        Assert.False(report.ConsistentWinding);
        Assert.Equal(0, report.Components);
        Assert.Equal(0.0, report.Volume);
        Assert.Equal([0.0, 0.0, 0.0], report.BboxMin);
        Assert.Equal([0.0, 0.0, 0.0], report.BboxMax);
        Assert.Equal([0.0, 0.0, 0.0], report.Size);
        Assert.Empty(report.Tags);
        Assert.False(report.PassesStrictGate);
    }

    [Fact]
    public void Open_Quad_Reports_Boundary_And_Fails_Watertightness()
    {
        PolyMesh mesh = BuildOpenQuad();
        MeshInvariants report = _verifier.Compute(mesh);

        Assert.Equal(4, report.Verts);
        Assert.Equal(5, report.Edges);
        Assert.Equal(2, report.Faces);
        Assert.Equal(2, report.Tris);
        Assert.False(report.Watertight);
        Assert.Equal(4, report.BoundaryEdges);
        Assert.Equal(0, report.NonManifoldEdges);
        Assert.Equal(0, report.NonManifoldVerts);
        Assert.True(report.ConsistentWinding);
        Assert.Equal(1, report.Components);
        Assert.Equal(1, report.Euler);
        Assert.Equal(1.0, report.SurfaceArea, 9);
        Assert.False(report.PassesStrictGate);
    }

    [Fact]
    public void Inconsistent_Shared_Edge_Is_Detected()
    {
        var builder = new PolyMeshBuilder(vertexCapacity: 4, faceCapacity: 2);
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(1, 1, 0));
        int v3 = builder.AddVertex(new Vec3(0, 1, 0));
        builder.AddFace([v0, v1, v2], 0, "surface");
        builder.AddFace([v0, v3, v2], 0, "surface");

        MeshInvariants report = _verifier.Compute(builder.Build());

        Assert.False(report.Watertight);
        Assert.False(report.ConsistentWinding);
        Assert.Equal(4, report.BoundaryEdges);
    }

    [Fact]
    public void NonManifold_Edge_With_Three_Faces_Is_Detected()
    {
        var builder = new PolyMeshBuilder(vertexCapacity: 5, faceCapacity: 3);
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(0, 1, 0));
        int v3 = builder.AddVertex(new Vec3(0, 0, 1));
        int v4 = builder.AddVertex(new Vec3(0, -1, 0));
        builder.AddFace([v0, v1, v2], 0, "surface");
        builder.AddFace([v1, v0, v3], 0, "surface");
        builder.AddFace([v0, v1, v4], 0, "surface");

        MeshInvariants report = _verifier.Compute(builder.Build());

        Assert.False(report.Watertight);
        Assert.Equal(1, report.NonManifoldEdges);
        Assert.False(report.ConsistentWinding);
    }

    [Fact]
    public void Pinched_Vertex_Between_Two_Closed_Tetrahedra_Is_Detected()
    {
        PolyMesh mesh = BuildTwoTetrahedraSharingOneVertex();
        MeshInvariants report = _verifier.Compute(mesh);

        Assert.False(report.Watertight);
        Assert.Equal(0, report.BoundaryEdges);
        Assert.Equal(0, report.NonManifoldEdges);
        Assert.Equal(1, report.NonManifoldVerts);
        Assert.False(report.PassesStrictGate);
    }

    [Fact]
    public void Two_Disjoint_Boxes_Report_Two_Components()
    {
        PolyMesh mesh = CombineMeshes(
            _factory.CreateBox(1, 1, 1),
            _factory.CreateBox(1, 1, 1).Translate(new Vec3(3, 0, 0)));
        MeshInvariants report = _verifier.Compute(mesh);

        Assert.True(report.Watertight);
        Assert.Equal(2, report.Components);
        Assert.Equal(16, report.Verts);
        Assert.Equal(24, report.Edges);
        Assert.Equal(12, report.Faces);
        Assert.Equal(4, report.Euler);
        Assert.Equal(0, report.Genus);
        Assert.Equal(2.0, report.Volume, 9);
        Assert.True(report.PassesStrictGate);
    }

    [Fact]
    public void Inverted_Box_Has_Negative_Signed_Volume_And_Fails_Strict_Gate()
    {
        PolyMesh inverted = BuildInvertedBox();
        MeshInvariants report = _verifier.Compute(inverted);

        Assert.True(report.Watertight);
        Assert.True(report.ConsistentWinding);
        Assert.Equal(-1.0, report.SignedVolume, 9);
        Assert.Equal(1.0, report.Volume, 9);
        Assert.False(report.PassesStrictGate);
    }

    [Fact]
    public void NonFinite_Vertex_Is_Counted_And_Excluded_From_Bounds()
    {
        var builder = new PolyMeshBuilder(vertexCapacity: 3, faceCapacity: 1);
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(double.NaN, 1, 0));
        builder.AddFace([v0, v1, v2], 0, "surface");

        MeshInvariants report = _verifier.Compute(builder.Build());

        Assert.Equal(1, report.NanVerts);
        Assert.Equal([0.0, 0.0, 0.0], report.BboxMin);
        Assert.Equal([1.0, 0.0, 0.0], report.BboxMax);
        Assert.False(report.Watertight);
        Assert.False(report.PassesStrictGate);
    }

    [Fact]
    public void Collinear_Triangle_Is_Reported_Degenerate()
    {
        var builder = new PolyMeshBuilder(vertexCapacity: 3, faceCapacity: 1);
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(2, 0, 0));
        builder.AddFace([v0, v1, v2], 0, "surface");

        MeshInvariants report = _verifier.Compute(builder.Build());

        Assert.Equal(1, report.DegenerateFaces);
        Assert.Equal(0.0, report.SurfaceArea);
        Assert.False(report.Watertight);
    }

    [Fact]
    public void Null_Mesh_Is_Rejected()
    {
        Assert.Throws<ArgumentNullException>(() => _verifier.Compute(null!));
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

    private static PolyMesh BuildInvertedBox()
    {
        var builder = new PolyMeshBuilder(vertexCapacity: 8, faceCapacity: 6);
        int v0 = builder.AddVertex(new Vec3(-0.5, -0.5, -0.5));
        int v1 = builder.AddVertex(new Vec3(0.5, -0.5, -0.5));
        int v2 = builder.AddVertex(new Vec3(0.5, 0.5, -0.5));
        int v3 = builder.AddVertex(new Vec3(-0.5, 0.5, -0.5));
        int v4 = builder.AddVertex(new Vec3(-0.5, -0.5, 0.5));
        int v5 = builder.AddVertex(new Vec3(0.5, -0.5, 0.5));
        int v6 = builder.AddVertex(new Vec3(0.5, 0.5, 0.5));
        int v7 = builder.AddVertex(new Vec3(-0.5, 0.5, 0.5));

        builder.AddFace([v7, v6, v5, v4], 0, "top");
        builder.AddFace([v1, v2, v3, v0], 0, "bottom");
        builder.AddFace([v4, v5, v1, v0], 0, "front");
        builder.AddFace([v6, v7, v3, v2], 0, "back");
        builder.AddFace([v7, v4, v0, v3], 0, "left");
        builder.AddFace([v5, v6, v2, v1], 0, "right");
        return builder.Build();
    }

    private static PolyMesh BuildTwoTetrahedraSharingOneVertex()
    {
        var builder = new PolyMeshBuilder(vertexCapacity: 7, faceCapacity: 8);
        int shared = builder.AddVertex(new Vec3(0, 0, 0));
        int b1 = builder.AddVertex(new Vec3(1, 0, 0));
        int c1 = builder.AddVertex(new Vec3(0, 1, 0));
        int d1 = builder.AddVertex(new Vec3(0, 0, 1));
        int b2 = builder.AddVertex(new Vec3(3, 2, 0));
        int c2 = builder.AddVertex(new Vec3(2, 3, 0));
        int d2 = builder.AddVertex(new Vec3(2, 2, 1));

        builder.AddFace([shared, c1, b1], 0, "surface");
        builder.AddFace([shared, b1, d1], 0, "surface");
        builder.AddFace([shared, d1, c1], 0, "surface");
        builder.AddFace([b1, d1, c1], 0, "surface");

        builder.AddFace([shared, c2, b2], 0, "surface");
        builder.AddFace([shared, b2, d2], 0, "surface");
        builder.AddFace([shared, d2, c2], 0, "surface");
        builder.AddFace([b2, d2, c2], 0, "surface");

        return builder.Build();
    }

    private static PolyMesh CombineMeshes(PolyMesh first, PolyMesh second)
    {
        var builder = new PolyMeshBuilder(
            vertexCapacity: first.Vertices.Length + second.Vertices.Length,
            faceCapacity: first.Faces.Length + second.Faces.Length);

        int firstOffset = 0;
        for (int i = 0; i < first.Vertices.Length; i++)
        {
            builder.AddVertex(first.Vertices[i]);
        }

        int secondOffset = first.Vertices.Length;
        for (int i = 0; i < second.Vertices.Length; i++)
        {
            builder.AddVertex(second.Vertices[i]);
        }

        AddFaces(builder, first, firstOffset);
        AddFaces(builder, second, secondOffset);
        return builder.Build();
    }

    private static void AddFaces(PolyMeshBuilder builder, PolyMesh source, int offset)
    {
        for (int f = 0; f < source.Faces.Length; f++)
        {
            Face face = source.Faces[f];
            var indices = new int[face.VertexIndices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = face.VertexIndices[i] + offset;
            }

            builder.AddFaceWithTags(indices.ToImmutableArray(), face.OpId, face.Tags, face.MaterialId);
        }
    }
}
