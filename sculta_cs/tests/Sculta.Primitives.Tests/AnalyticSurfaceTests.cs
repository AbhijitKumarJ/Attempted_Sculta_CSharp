using Sculta.Primitives.Analytic;
using Sculta.Primitives.Math;
using Xunit;

namespace Sculta.Primitives.Tests;

public sealed class AnalyticSurfaceTests
{
    [Fact]
    public void Snap3Surfaces_FindsExactCylinderPlaneIntersection()
    {
        var cyl = AnalyticSurface.Cylinder(Vec3.Zero, Vec3.UnitZ, 5.0);
        var plZ = AnalyticSurface.Plane(new Vec3(0, 0, 2), Vec3.UnitZ);
        var plX = AnalyticSurface.Plane(new Vec3(3, 0, 0), Vec3.UnitX);
        Vec3? snapped = AnalyticSolvers.Snap3Surfaces(cyl, plZ, plX, new Vec3(3.05, 3.92, 2.02), 0.5);
        Assert.NotNull(snapped);
        Assert.Equal(3.0, snapped.Value.X, precision: 10);
        Assert.Equal(4.0, snapped.Value.Y, precision: 10);
        Assert.Equal(2.0, snapped.Value.Z, precision: 10);
    }

    [Fact]
    public void Project2Surfaces_HandlesOrthogonalCylinderSaddle()
    {
        var c1 = AnalyticSurface.Cylinder(Vec3.Zero, Vec3.UnitZ, 10.0);
        var c2 = AnalyticSurface.Cylinder(Vec3.Zero, Vec3.UnitX, 10.0);
        Vec3 p = AnalyticSolvers.Project2Surfaces(c1, c2, new Vec3(0.01, 9.95, 0.01), 1.0);
        Assert.True(p.IsFinite);
        Assert.True(System.Math.Abs(c1.SignedDistance(p)) < 1e-6);
        Assert.True(System.Math.Abs(c2.SignedDistance(p)) < 1e-6);
    }

    [Fact]
    public void Cone_MatchesIso10303IncreasingRadiusConvention()
    {
        var cone = AnalyticSurface.Cone(new Vec3(0, 0, 5), -Vec3.UnitZ, 2.0, System.Math.Atan(2.0 / 10.0));
        Assert.True(System.Math.Abs(cone.SignedDistance(new Vec3(2, 0, 5))) < 1e-12);
        Assert.True(System.Math.Abs(cone.SignedDistance(new Vec3(4, 0, -5))) < 1e-12);
        Assert.True(System.Math.Abs(cone.SignedDistance(new Vec3(3, 0, 0))) < 1e-12);
        Vec3 n = cone.UnitNormal(new Vec3(3, 0, 0));
        Assert.True(n.X > 0.9 && n.Z > 0.1);
    }

    [Fact]
    public void Transform_PreservesUniformScaleAndDemotesNonUniformCylinder()
    {
        var cyl = AnalyticSurface.Cylinder(Vec3.Zero, Vec3.UnitZ, 2.0);
        AnalyticSurface? uniform = cyl.Transformed(Transform3D.FromScale(2, 2, 2));
        Assert.NotNull(uniform);
        Assert.Equal(4.0, uniform.Radius, precision: 10);

        AnalyticSurface? stretched = cyl.Transformed(Transform3D.FromScale(2, 1, 1));
        Assert.Null(stretched);
    }
}
