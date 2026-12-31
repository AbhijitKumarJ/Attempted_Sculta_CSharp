using System;
using System.Collections.Immutable;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Selectors;
using Sculta.Kernel.Selectors.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class HalfEdgeAdjacencyTests
{
    private readonly PrimitiveFactory _factory = new();

    [Fact]
    public void Box_Adjacency_Has_Unique_Sorted_Manifold_Edges()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);
        HalfEdgeAdjacency adjacency = HalfEdgeAdjacency.Build(box);

        Assert.Equal(12, adjacency.Edges.Length);
        Assert.All(adjacency.Edges.ToArray(), edge =>
        {
            Assert.False(edge.IsBoundary);
            Assert.True(edge.VertexA < edge.VertexB);
            Assert.True(edge.FaceA < edge.FaceB);
            Assert.Equal(90.0, edge.DihedralDegrees, 9);
        });

        for (int i = 1; i < adjacency.Edges.Length; i++)
        {
            Assert.True(adjacency.Edges[i - 1].Key < adjacency.Edges[i].Key);
        }
    }

    [Fact]
    public void Open_Triangle_Fan_Has_Boundary_Edges_And_Zero_Dihedral()
    {
        var builder = new PolyMeshBuilder(vertexCapacity: 4, faceCapacity: 2);
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(1, 1, 0));
        int v3 = builder.AddVertex(new Vec3(0, 1, 0));
        builder.AddFace([v0, v1, v2], 0, "surface");
        builder.AddFace([v0, v2, v3], 0, "surface");
        PolyMesh mesh = builder.Build();

        HalfEdgeAdjacency adjacency = HalfEdgeAdjacency.Build(mesh);

        Assert.Equal(5, adjacency.Edges.Length);
        Assert.Equal(4, CountBoundary(adjacency));

        ResolvedEdge shared = default;
        for (int i = 0; i < adjacency.Edges.Length; i++)
        {
            if (!adjacency.Edges[i].IsBoundary)
            {
                shared = adjacency.Edges[i];
                break;
            }
        }

        Assert.Equal(EdgeKey.Undirected(v0, v2), shared.Key);
        Assert.Equal(0.0, shared.DihedralDegrees, 9);
    }

    [Fact]
    public void Adjacency_Uses_Computed_Face_Normals_And_Centroids()
    {
        PolyMesh box = _factory.CreateBox(2, 2, 2);
        HalfEdgeAdjacency adjacency = HalfEdgeAdjacency.Build(box);

        Assert.Equal(box.Faces.Length, adjacency.FaceNormals.Length);
        Assert.Equal(box.Faces.Length, adjacency.FaceCentroids.Length);
        for (int f = 0; f < box.Faces.Length; f++)
        {
            Assert.Equal(box.ComputeFaceNormal(f), adjacency.FaceNormals[f]);
            Assert.Equal(box.ComputeFaceCentroid(f), adjacency.FaceCentroids[f]);
        }
    }

    [Fact]
    public void Empty_Mesh_Has_No_Adjacency_Edges()
    {
        HalfEdgeAdjacency adjacency = HalfEdgeAdjacency.Build(PolyMesh.Empty);

        Assert.Empty(adjacency.Edges.ToArray());
        Assert.Empty(adjacency.FaceNormals.ToArray());
        Assert.Empty(adjacency.FaceCentroids.ToArray());
    }

    private static int CountBoundary(HalfEdgeAdjacency adjacency)
    {
        int count = 0;
        for (int i = 0; i < adjacency.Edges.Length; i++)
        {
            if (adjacency.Edges[i].IsBoundary)
            {
                count++;
            }
        }

        return count;
    }
}
