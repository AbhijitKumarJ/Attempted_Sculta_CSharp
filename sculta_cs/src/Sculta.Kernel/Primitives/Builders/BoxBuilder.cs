using Sculta.Primitives.Analytic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

internal static class BoxBuilder
{
    private const double MinDimension = 1e-9;

    public static PolyMesh Build(double sx, double sy, double sz, uint opId)
    {
        if (!double.IsFinite(sx) || !double.IsFinite(sy) || !double.IsFinite(sz) ||
            sx <= MinDimension || sy <= MinDimension || sz <= MinDimension)
        {
            return PolyMesh.Empty;
        }

        double hx = sx * 0.5;
        double hy = sy * 0.5;
        double hz = sz * 0.5;

        var b = new PolyMeshBuilder(vertexCapacity: 8, faceCapacity: 6);
        int v0 = b.AddVertex(new Vec3(-hx, -hy, -hz));
        int v1 = b.AddVertex(new Vec3(hx, -hy, -hz));
        int v2 = b.AddVertex(new Vec3(hx, hy, -hz));
        int v3 = b.AddVertex(new Vec3(-hx, hy, -hz));
        int v4 = b.AddVertex(new Vec3(-hx, -hy, hz));
        int v5 = b.AddVertex(new Vec3(hx, -hy, hz));
        int v6 = b.AddVertex(new Vec3(hx, hy, hz));
        int v7 = b.AddVertex(new Vec3(-hx, hy, hz));

        uint sTop = b.AddSurface(AnalyticSurface.Plane(new Vec3(0, 0, hz), Vec3.UnitZ));
        uint sBot = b.AddSurface(AnalyticSurface.Plane(new Vec3(0, 0, -hz), -Vec3.UnitZ));
        uint sFront = b.AddSurface(AnalyticSurface.Plane(new Vec3(0, -hy, 0), -Vec3.UnitY));
        uint sBack = b.AddSurface(AnalyticSurface.Plane(new Vec3(0, hy, 0), Vec3.UnitY));
        uint sLeft = b.AddSurface(AnalyticSurface.Plane(new Vec3(-hx, 0, 0), -Vec3.UnitX));
        uint sRight = b.AddSurface(AnalyticSurface.Plane(new Vec3(hx, 0, 0), Vec3.UnitX));

        b.AddFace([v4, v5, v6, v7], opId, "top");
        b.SetFaceSurface(0, new SurfaceRef(sTop, true));
        b.AddFace([v0, v3, v2, v1], opId, "bottom");
        b.SetFaceSurface(1, new SurfaceRef(sBot, true));
        b.AddFace([v0, v1, v5, v4], opId, "front");
        b.SetFaceSurface(2, new SurfaceRef(sFront, true));
        b.AddFace([v2, v3, v7, v6], opId, "back");
        b.SetFaceSurface(3, new SurfaceRef(sBack, true));
        b.AddFace([v3, v0, v4, v7], opId, "left");
        b.SetFaceSurface(4, new SurfaceRef(sLeft, true));
        b.AddFace([v1, v2, v6, v5], opId, "right");
        b.SetFaceSurface(5, new SurfaceRef(sRight, true));
        return b.Build();
    }
}
