using System;
using System.Collections.Immutable;
using System.Linq;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class PrimitiveFactoryTests
{
    private readonly PrimitiveFactory _factory = new();

    [Fact]
    public void Box_Is_Watertight_Outward_And_Semantically_Tagged()
    {
        PolyMesh box = _factory.CreateBox(2.0, 4.0, 6.0);

        Assert.Equal(8, box.Vertices.Length);
        Assert.Equal(6, box.Faces.Length);
        Assert.Equal(new Vec3(-1.0, -2.0, -3.0), box.Bounds.Min);
        Assert.Equal(new Vec3(1.0, 2.0, 3.0), box.Bounds.Max);
        MeshTestData.AssertWatertight(box);
        MeshTestData.AssertClose(48.0, MeshTestData.SignedVolume(box));

        Assert.Equal(1, MeshTestData.FaceCountWithTag(box, "top"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(box, "bottom"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(box, "front"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(box, "back"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(box, "left"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(box, "right"));

        Assert.Equal(Vec3.UnitZ, box.ComputeFaceNormal(0));
        Assert.Equal(-Vec3.UnitZ, box.ComputeFaceNormal(1));
        Assert.Equal(-Vec3.UnitY, box.ComputeFaceNormal(2));
        Assert.Equal(Vec3.UnitY, box.ComputeFaceNormal(3));
        Assert.Equal(-Vec3.UnitX, box.ComputeFaceNormal(4));
        Assert.Equal(Vec3.UnitX, box.ComputeFaceNormal(5));
    }

    [Fact]
    public void Box_Propagates_Operation_Id_To_Every_Face()
    {
        PolyMesh box = _factory.CreateBox(1.0, 1.0, 1.0, opId: 77);

        Assert.All(box.Faces, face => Assert.Equal(77u, face.OpId));
    }

    [Fact]
    public void Box_Rejects_NonPositive_And_NonFinite_Dimensions()
    {
        Assert.True(_factory.CreateBox(0.0, 1.0, 1.0).IsEmpty);
        Assert.True(_factory.CreateBox(1.0, -1.0, 1.0).IsEmpty);
        Assert.True(_factory.CreateBox(1.0, 1.0, double.NaN).IsEmpty);
        Assert.True(_factory.CreateBox(double.PositiveInfinity, 1.0, 1.0).IsEmpty);
        Assert.True(_factory.CreateBox(1e-12, 1.0, 1.0).IsEmpty);
    }

    [Fact]
    public void Cylinder_Matches_Prismatic_Volume_And_Topology()
    {
        const int segments = 32;
        const double radius = 1.0;
        const double height = 2.0;
        PolyMesh cylinder = _factory.CreateCylinder(radius, height, segments);

        Assert.Equal(2 * segments, cylinder.Vertices.Length);
        Assert.Equal(segments + 2, cylinder.Faces.Length);
        Assert.Equal(1, MeshTestData.FaceCountWithTag(cylinder, "top"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(cylinder, "bottom"));
        Assert.Equal(segments, MeshTestData.FaceCountWithTag(cylinder, "side"));
        MeshTestData.AssertWatertight(cylinder);

        double expectedVolume = segments * radius * radius * System.Math.Sin(2.0 * System.Math.PI / segments) * height / 2.0;
        MeshTestData.AssertClose(expectedVolume, MeshTestData.SignedVolume(cylinder));
    }

    [Fact]
    public void Cylinder_Clamps_Segments_To_At_Least_Three()
    {
        PolyMesh cylinder = _factory.CreateCylinder(1.0, 1.0, segments: 1);

        Assert.Equal(6, cylinder.Vertices.Length);
        Assert.Equal(5, cylinder.Faces.Length);
        MeshTestData.AssertWatertight(cylinder);
    }

    [Fact]
    public void Cylinder_Rejects_Invalid_Radius_Or_Height()
    {
        Assert.True(_factory.CreateCylinder(0.0, 1.0).IsEmpty);
        Assert.True(_factory.CreateCylinder(-1.0, 1.0).IsEmpty);
        Assert.True(_factory.CreateCylinder(1.0, 0.0).IsEmpty);
        Assert.True(_factory.CreateCylinder(double.NaN, 1.0).IsEmpty);
        Assert.True(_factory.CreateCylinder(1.0, double.PositiveInfinity).IsEmpty);
    }

    [Theory]
    [InlineData(1.0, 0.0)]
    [InlineData(0.0, 1.0)]
    public void Cone_With_Apex_Is_Watertight_And_Has_No_Degenerate_Cap(double bottomRadius, double topRadius)
    {
        const int segments = 32;
        PolyMesh cone = _factory.CreateCone(bottomRadius, topRadius, 2.0, segments);

        Assert.Equal(segments + 1, cone.Vertices.Length);
        Assert.Equal(segments + 1, cone.Faces.Length);
        Assert.Equal(segments, MeshTestData.FaceCountWithTag(cone, "side"));
        MeshTestData.AssertWatertight(cone);

        double baseRadius = System.Math.Max(bottomRadius, topRadius);
        double baseArea = 0.5 * segments * baseRadius * baseRadius * System.Math.Sin(2.0 * System.Math.PI / segments);
        MeshTestData.AssertClose(baseArea * 2.0 / 3.0, MeshTestData.SignedVolume(cone));
    }

    [Fact]
    public void Frustum_Is_Watertight_With_Two_Caps()
    {
        PolyMesh frustum = _factory.CreateCone(1.0, 0.5, 2.0, segments: 16);

        Assert.Equal(32, frustum.Vertices.Length);
        Assert.Equal(18, frustum.Faces.Length);
        Assert.Equal(1, MeshTestData.FaceCountWithTag(frustum, "top"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(frustum, "bottom"));
        Assert.Equal(16, MeshTestData.FaceCountWithTag(frustum, "side"));
        MeshTestData.AssertWatertight(frustum);
        Assert.True(MeshTestData.SignedVolume(frustum) > 0.0);
    }

    [Fact]
    public void Cone_Rejects_Two_Zero_Radii_And_Invalid_Height()
    {
        Assert.True(_factory.CreateCone(0.0, 0.0, 1.0).IsEmpty);
        Assert.True(_factory.CreateCone(1.0, 1.0, -1.0).IsEmpty);
        Assert.True(_factory.CreateCone(1.0, 1.0, double.NaN).IsEmpty);
    }

    [Fact]
    public void Sphere_Is_Watertight_With_Semantic_Cap_Tags()
    {
        const int segments = 24;
        const int rings = 16;
        PolyMesh sphere = _factory.CreateSphere(1.0, segments, rings);

        Assert.Equal(2 + ((rings - 1) * segments), sphere.Vertices.Length);
        Assert.Equal(segments * rings, sphere.Faces.Length);
        Assert.Equal(segments, MeshTestData.FaceCountWithTag(sphere, "bottom"));
        Assert.Equal(segments, MeshTestData.FaceCountWithTag(sphere, "top"));
        Assert.Equal(segments * (rings - 2), MeshTestData.FaceCountWithTag(sphere, "side"));
        MeshTestData.AssertWatertight(sphere);

        double expected = 4.0 * System.Math.PI / 3.0;
        MeshTestData.AssertClose(expected, MeshTestData.SignedVolume(sphere), relativeTolerance: 0.05);
    }

    [Fact]
    public void Sphere_Rejects_NonPositive_Radius()
    {
        Assert.True(_factory.CreateSphere(0.0).IsEmpty);
        Assert.True(_factory.CreateSphere(-1.0).IsEmpty);
        Assert.True(_factory.CreateSphere(double.NaN).IsEmpty);
    }

    [Fact]
    public void Torus_Is_Watertight_With_Genus_One()
    {
        PolyMesh torus = _factory.CreateTorus(2.0, 0.5, majorSegments: 32, minorSegments: 16);

        Assert.Equal(32 * 16, torus.Vertices.Length);
        Assert.Equal(32 * 16, torus.Faces.Length);
        Assert.Equal(new Vec3(-2.5, -2.5, -0.5), torus.Bounds.Min);
        Assert.Equal(new Vec3(2.5, 2.5, 0.5), torus.Bounds.Max);
        MeshTestData.AssertWatertight(torus);

        int edgeCount = 32 * 16 * 2;
        Assert.Equal(0, torus.Vertices.Length - edgeCount + torus.Faces.Length);

        double expected = 2.0 * System.Math.PI * System.Math.PI * 2.0 * 0.5 * 0.5;
        MeshTestData.AssertClose(expected, MeshTestData.SignedVolume(torus), relativeTolerance: 0.05);
    }

    [Fact]
    public void Torus_Rejects_Degenerate_Or_Self_Intersecting_Radii()
    {
        Assert.True(_factory.CreateTorus(1.0, 0.0).IsEmpty);
        Assert.True(_factory.CreateTorus(1.0, -0.5).IsEmpty);
        Assert.True(_factory.CreateTorus(1.0, 1.0).IsEmpty);
        Assert.True(_factory.CreateTorus(double.NaN, 0.5).IsEmpty);
    }

    [Fact]
    public void Revolve_Of_Open_Rectangle_Matches_Cylinder_Volume()
    {
        const int segments = 32;
        PolyMesh revolve = _factory.CreateRevolve([(1.0, -1.0), (1.0, 1.0)], segments);

        Assert.Equal(2 * segments, revolve.Vertices.Length);
        Assert.Equal(segments + 2, revolve.Faces.Length);
        Assert.Equal(1, MeshTestData.FaceCountWithTag(revolve, "bottom"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(revolve, "top"));
        MeshTestData.AssertWatertight(revolve);

        double expected = segments * System.Math.Sin(2.0 * System.Math.PI / segments);
        MeshTestData.AssertClose(expected, MeshTestData.SignedVolume(revolve));
    }

    [Fact]
    public void Revolve_Of_Two_Cone_Profile_Is_Watertight_Without_Caps()
    {
        PolyMesh revolve = _factory.CreateRevolve([(0.0, -1.0), (1.0, 0.0), (0.0, 1.0)], 32);

        Assert.Equal(34, revolve.Vertices.Length);
        Assert.Equal(64, revolve.Faces.Length);
        Assert.Equal(0, MeshTestData.FaceCountWithTag(revolve, "top"));
        Assert.Equal(0, MeshTestData.FaceCountWithTag(revolve, "bottom"));
        MeshTestData.AssertWatertight(revolve);
    }

    [Fact]
    public void Revolve_Of_Closed_Profile_Forms_A_Tube()
    {
        PolyMesh revolve = _factory.CreateRevolve(
            [(0.5, -0.5), (1.0, -0.5), (1.0, 0.5), (0.5, 0.5), (0.5, -0.5)],
            32);

        Assert.Equal(128, revolve.Vertices.Length);
        Assert.Equal(128, revolve.Faces.Length);
        MeshTestData.AssertWatertight(revolve);
        Assert.Equal(0, revolve.Vertices.Length - 256 + revolve.Faces.Length);
        Assert.True(MeshTestData.SignedVolume(revolve) > 0.0);
    }

    [Fact]
    public void Revolve_Rejects_Malformed_Profiles()
    {
        Assert.True(_factory.CreateRevolve([(1.0, 0.0)]).IsEmpty);
        Assert.True(_factory.CreateRevolve([(-1.0, 0.0), (1.0, 1.0)]).IsEmpty);
        Assert.True(_factory.CreateRevolve([(double.NaN, 0.0), (1.0, 1.0)]).IsEmpty);
        Assert.True(_factory.CreateRevolve([(1.0, 0.0), (1.0, 0.0)]).IsEmpty);
    }

    [Fact]
    public void Loft_Caps_And_Is_Watertight()
    {
        ReadOnlyMemory<Vec3>[] rings =
        [
            new Vec3[] { new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0) },
            new Vec3[] { new(-0.5, -0.5, 2), new(0.5, -0.5, 2), new(0.5, 0.5, 2), new(-0.5, 0.5, 2) }
        ];

        PolyMesh loft = _factory.CreateLoft(rings);

        Assert.Equal(8, loft.Vertices.Length);
        Assert.Equal(6, loft.Faces.Length);
        Assert.Equal(1, MeshTestData.FaceCountWithTag(loft, "bottom"));
        Assert.Equal(1, MeshTestData.FaceCountWithTag(loft, "top"));
        Assert.Equal(4, MeshTestData.FaceCountWithTag(loft, "side"));
        MeshTestData.AssertWatertight(loft);
        MeshTestData.AssertClose(14.0 / 3.0, MeshTestData.SignedVolume(loft));
    }

    [Fact]
    public void Open_Loft_Has_Boundary_Edges()
    {
        ReadOnlyMemory<Vec3>[] rings =
        [
            new Vec3[] { new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0) },
            new Vec3[] { new(-1, -1, 2), new(1, -1, 2), new(1, 1, 2), new(-1, 1, 2) }
        ];

        PolyMesh loft = _factory.CreateLoft(rings, capEnds: false);

        Assert.Equal(4, loft.Faces.Length);
        Assert.Equal(12, CountEdges(loft));
        Assert.True(MeshTestData.SignedVolume(loft) > 0.0);
    }

    [Fact]
    public void Loft_Rejects_Malformed_Rings()
    {
        ReadOnlyMemory<Vec3>[] oneRing =
        [
            new Vec3[] { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0) }
        ];
        ReadOnlyMemory<Vec3>[] mismatched =
        [
            new Vec3[] { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0) },
            new Vec3[] { new(0, 0, 1), new(1, 0, 1) }
        ];
        ReadOnlyMemory<Vec3>[] nonFinite =
        [
            new Vec3[] { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0) },
            new Vec3[] { new(0, 0, 1), new(double.NaN, 0, 1), new(0, 1, 1) }
        ];

        Assert.True(_factory.CreateLoft(oneRing).IsEmpty);
        Assert.True(_factory.CreateLoft(mismatched).IsEmpty);
        Assert.True(_factory.CreateLoft(nonFinite).IsEmpty);
    }

    [Fact]
    public void All_Closed_Primitives_Have_Positive_Signed_Volume()
    {
        PolyMesh[] meshes =
        [
            _factory.CreateBox(1, 1, 1),
            _factory.CreateCylinder(1, 1),
            _factory.CreateCone(1, 0.5, 1),
            _factory.CreateSphere(1),
            _factory.CreateTorus(2, 0.5),
            _factory.CreateRevolve([(0.0, -1.0), (1.0, 0.0), (0.0, 1.0)]),
            _factory.CreateLoft(
            [
                new Vec3[] { new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0) },
                new Vec3[] { new(-1, -1, 1), new(1, -1, 1), new(1, 1, 1), new(-1, 1, 1) }
            ])
        ];

        Assert.All(meshes, mesh =>
        {
            Assert.False(mesh.IsEmpty);
            Assert.True(MeshTestData.SignedVolume(mesh) > 0.0);
        });
    }

    private static int CountEdges(PolyMesh mesh)
    {
        var keys = new System.Collections.Generic.HashSet<ulong>();
        foreach (Face face in mesh.Faces)
        {
            ImmutableArray<int> vertices = face.VertexIndices;
            for (int i = 0; i < vertices.Length; i++)
            {
                keys.Add(EdgeKey.Undirected(vertices[i], vertices[(i + 1) % vertices.Length]));
            }
        }

        return keys.Count;
    }
}
