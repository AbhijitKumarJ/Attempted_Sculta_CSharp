using System;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class IcosphereTests
{
    private readonly PrimitiveFactory _factory = new();

    [Theory]
    [InlineData(0, 20, 12)]
    [InlineData(1, 80, 42)]
    [InlineData(2, 320, 162)]
    [InlineData(3, 1280, 642)]
    [InlineData(4, 5120, 2562)]
    [InlineData(5, 20480, 10242)]
    public void Counts_Follow_Subdivision(int subdiv, int faces, int vertices)
    {
        PolyMesh mesh = _factory.CreateIcosphere(1.0, subdiv);

        Assert.Equal(faces, mesh.Faces.Length);
        Assert.Equal(vertices, mesh.Vertices.Length);
        Assert.All(mesh.Faces, face => Assert.Equal(3, face.VertexCount));
        MeshTestData.AssertWatertight(mesh);

        int edges = faces * 3 / 2;
        Assert.Equal(2, vertices - edges + faces); // Euler characteristic of a sphere.
    }

    [Fact]
    public void Vertices_Lie_On_Radius_And_Volume_Grows_With_Subdivision()
    {
        const double radius = 2.5;
        PolyMesh coarse = _factory.CreateIcosphere(radius, 1);
        PolyMesh fine = _factory.CreateIcosphere(radius, 3);

        foreach (Vec3 v in fine.Vertices)
        {
            Assert.Equal(radius, v.Length, 12);
        }

        Assert.True(MeshTestData.SignedVolume(fine) > MeshTestData.SignedVolume(coarse));
        double sphere = (4.0 / 3.0) * Math.PI * radius * radius * radius;
        Assert.True(MeshTestData.SignedVolume(fine) < sphere);
    }

    [Fact]
    public void Generation_Is_Deterministic_And_Tagged()
    {
        PolyMesh first = _factory.CreateIcosphere(1.0, 2);
        PolyMesh second = _factory.CreateIcosphere(1.0, 2);

        Assert.Equal(first.GeometryFingerprint, second.GeometryFingerprint);
        Assert.All(first.Faces, face => Assert.True(face.HasTag("surface")));
        Assert.True(first.ManifoldCertified);
    }

    [Fact]
    public void Invalid_Radius_Is_Empty_And_Excess_Subdiv_Is_Clamped()
    {
        Assert.True(_factory.CreateIcosphere(0.0, 1).IsEmpty);
        Assert.True(_factory.CreateIcosphere(double.NaN, 1).IsEmpty);
        Assert.True(_factory.CreateIcosphere(-1.0, 1).IsEmpty);

        PolyMesh clamped = _factory.CreateIcosphere(1.0, 8);
        Assert.Equal(20_480, clamped.Faces.Length);

        PolyMesh defaultLevel = _factory.CreateIcosphere(1.0);
        Assert.Equal(80, defaultLevel.Faces.Length);
    }
}
