using System;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Spatial.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class TrianglePrimitiveTests
{
    [Fact]
    public void Aabb_Point_And_Aabb_Aabb_Distances_Are_Exact()
    {
        var box = new Aabb(new Vec3(0, 0, 0), new Vec3(1, 1, 1));

        Assert.Equal(0.0, TrianglePrimitives.AabbPointDistanceSquared(box, new Vec3(0.5, 0.5, 0.5)), 12);
        Assert.Equal(1.0, TrianglePrimitives.AabbPointDistanceSquared(box, new Vec3(2, 0.5, 0.5)), 12);
        Assert.Equal(3.0, TrianglePrimitives.AabbPointDistanceSquared(box, new Vec3(2, 2, 2)), 12);

        var other = new Aabb(new Vec3(3, 0, 0), new Vec3(4, 1, 1));
        Assert.Equal(4.0, TrianglePrimitives.AabbAabbDistanceSquared(box, other), 12);
        Assert.Equal(4.0, TrianglePrimitives.AabbAabbDistanceSquared(other, box), 12);
        Assert.Equal(0.0, TrianglePrimitives.AabbAabbDistanceSquared(box, box), 12);
    }

    [Fact]
    public void Closest_Point_On_Triangle_Handles_Interior_Edges_And_Vertices()
    {
        Vec3 a = new(0, 0, 0);
        Vec3 b = new(1, 0, 0);
        Vec3 c = new(0, 1, 0);

        Assert.Equal(new Vec3(0.25, 0.25, 0), TrianglePrimitives.ClosestPointOnTriangle(new Vec3(0.25, 0.25, 5), a, b, c));
        Assert.Equal(new Vec3(0.5, 0, 0), TrianglePrimitives.ClosestPointOnTriangle(new Vec3(0.5, -1, 0), a, b, c));
        Assert.Equal(a, TrianglePrimitives.ClosestPointOnTriangle(new Vec3(-1, -1, 0), a, b, c));
        Assert.Equal(a, TrianglePrimitives.ClosestPointOnTriangle(new Vec3(0, 0, 0), a, b, c));
    }

    [Fact]
    public void Segment_Segment_Distance_Handles_Parallel_And_Skew_Segments()
    {
        double parallel = TrianglePrimitives.SegmentSegmentDistanceSquared(
            new Vec3(0, 0, 0),
            new Vec3(1, 0, 0),
            new Vec3(0, 1, 1),
            new Vec3(1, 1, 1),
            out Vec3 parallelA,
            out Vec3 parallelB);
        Assert.Equal(2.0, parallel, 12);
        Assert.Equal(1.0, System.Math.Abs(parallelA.Z - parallelB.Z), 12);

        double crossing = TrianglePrimitives.SegmentSegmentDistanceSquared(
            new Vec3(-1, 0, 0),
            new Vec3(1, 0, 0),
            new Vec3(0, -1, 0),
            new Vec3(0, 1, 0),
            out Vec3 crossingA,
            out Vec3 crossingB);
        Assert.Equal(0.0, crossing, 12);
        Assert.Equal(Vec3.Zero, crossingA);
        Assert.Equal(Vec3.Zero, crossingB);
    }

    [Fact]
    public void Triangle_Triangle_Distance_And_Intersection_Are_Exact()
    {
        TriData lower = TriData.Create(new Vec3(0, 0, 0), new Vec3(2, 0, 0), new Vec3(0, 2, 0));
        TriData upper = TriData.Create(new Vec3(0, 0, 2), new Vec3(2, 0, 2), new Vec3(0, 2, 2));

        double distanceSquared = TrianglePrimitives.TriangleTriangleDistanceSquared(
            lower,
            upper,
            out Vec3 closestLower,
            out Vec3 closestUpper);
        Assert.Equal(4.0, distanceSquared, 12);
        Assert.Equal(2.0, System.Math.Abs(closestLower.Z - closestUpper.Z), 12);

        TriData vertical = TriData.Create(new Vec3(0.5, 0.5, -1), new Vec3(0.5, 0.5, 1), new Vec3(1.5, 0.5, 1));
        Assert.True(TrianglePrimitives.TrianglesIntersect(lower, vertical, out Vec3 hit));
        Assert.Equal(0.0, hit.Z, 12);
        Assert.Equal(0.0, TrianglePrimitives.TriangleTriangleDistanceSquared(lower, vertical, out _, out _), 12);
    }

    [Fact]
    public void Solid_Angle_Of_Cube_At_Center_Is_Four_Pi()
    {
        PolyMesh cube = new PrimitiveFactory().CreateBox(2, 2, 2);
        TriangleBvh bvh = TriangleBvh.Build(cube);
        double sum = 0.0;
        for (int i = 0; i < bvh.Triangles.Length; i++)
        {
            TriData triangle = bvh.Triangles[i];
            sum += TrianglePrimitives.SolidAngle(Vec3.Zero, triangle.A, triangle.B, triangle.C);
        }

        MeshTestData.AssertClose(4.0 * System.Math.PI, sum, relativeTolerance: 1e-9);
    }

    [Fact]
    public void Solid_Angle_Rejects_Point_On_Vertex()
    {
        Vec3 a = new(0, 0, 0);
        Vec3 b = new(1, 0, 0);
        Vec3 c = new(0, 1, 0);

        Assert.Equal(0.0, TrianglePrimitives.SolidAngle(a, a, b, c));
    }
}
