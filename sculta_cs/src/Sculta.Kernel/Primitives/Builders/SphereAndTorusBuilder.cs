using System;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

internal static class SphereAndTorusBuilder
{
    private const double MinDim = 1e-9;

    public static PolyMesh BuildSphere(double radius, int segments, int rings, uint opId)
    {
        if (!double.IsFinite(radius) || radius <= MinDim)
        {
            return PolyMesh.Empty;
        }

        int segs = System.Math.Clamp(segments, 4, 256);
        int rngs = System.Math.Clamp(rings, 3, 128);

        var b = new PolyMeshBuilder(
            vertexCapacity: 2 + ((rngs - 1) * segs),
            faceCapacity: rngs * segs);

        int southPole = b.AddVertex(new Vec3(0.0, 0.0, -radius));
        var ringVerts = new int[rngs - 1, segs];

        for (int r = 1; r < rngs; r++)
        {
            double phi = (-0.5 * System.Math.PI) + ((System.Math.PI * r) / rngs);
            double z = radius * System.Math.Sin(phi);
            double ringRadius = radius * System.Math.Cos(phi);

            for (int s = 0; s < segs; s++)
            {
                double theta = (2.0 * System.Math.PI * s) / segs;
                ringVerts[r - 1, s] = b.AddVertex(new Vec3(
                    ringRadius * System.Math.Cos(theta),
                    ringRadius * System.Math.Sin(theta),
                    z));
            }
        }

        int northPole = b.AddVertex(new Vec3(0.0, 0.0, radius));

        for (int s = 0; s < segs; s++)
        {
            int next = (s + 1) % segs;
            b.AddFace([southPole, ringVerts[0, next], ringVerts[0, s]], opId, "bottom");
        }

        for (int r = 0; r < rngs - 2; r++)
        {
            for (int s = 0; s < segs; s++)
            {
                int next = (s + 1) % segs;
                b.AddFace(
                    [ringVerts[r, s], ringVerts[r, next], ringVerts[r + 1, next], ringVerts[r + 1, s]],
                    opId,
                    "side");
            }
        }

        int lastRing = rngs - 2;
        for (int s = 0; s < segs; s++)
        {
            int next = (s + 1) % segs;
            b.AddFace([ringVerts[lastRing, s], ringVerts[lastRing, next], northPole], opId, "top");
        }

        if (segs >= AnalyticSurface.MinAnalyticCurvedSegs)
        {
            var sRef = new SurfaceRef(b.AddSurface(AnalyticSurface.Sphere(Vec3.Zero, radius)), true);
            for (int fi = 0; fi < b.FaceCount; fi++)
            {
                b.SetFaceSurface(fi, sRef);
            }
        }

        return b.Build();
    }

    public static PolyMesh BuildTorus(
        double majorRadius,
        double minorRadius,
        int majorSegments,
        int minorSegments,
        uint opId)
    {
        if (!double.IsFinite(majorRadius) || !double.IsFinite(minorRadius) ||
            minorRadius <= MinDim || majorRadius <= minorRadius + MinDim)
        {
            return PolyMesh.Empty;
        }

        int maj = System.Math.Clamp(majorSegments, 3, 256);
        int min = System.Math.Clamp(minorSegments, 3, 128);

        var b = new PolyMeshBuilder(vertexCapacity: maj * min, faceCapacity: maj * min);
        var grid = new int[maj, min];

        for (int i = 0; i < maj; i++)
        {
            double u = (2.0 * System.Math.PI * i) / maj;
            double cosU = System.Math.Cos(u);
            double sinU = System.Math.Sin(u);

            for (int j = 0; j < min; j++)
            {
                double v = (2.0 * System.Math.PI * j) / min;
                double r = majorRadius + (minorRadius * System.Math.Cos(v));
                double z = minorRadius * System.Math.Sin(v);
                grid[i, j] = b.AddVertex(new Vec3(r * cosU, r * sinU, z));
            }
        }

        for (int i = 0; i < maj; i++)
        {
            int ni = (i + 1) % maj;
            for (int j = 0; j < min; j++)
            {
                int nj = (j + 1) % min;
                b.AddFace([grid[i, j], grid[ni, j], grid[ni, nj], grid[i, nj]], opId, "side");
            }
        }

        if (maj >= AnalyticSurface.MinAnalyticCurvedSegs && min >= AnalyticSurface.MinAnalyticCurvedSegs)
        {
            var sRef = new SurfaceRef(b.AddSurface(AnalyticSurface.Torus(Vec3.Zero, Vec3.UnitZ, majorRadius, minorRadius)), true);
            for (int fi = 0; fi < b.FaceCount; fi++)
            {
                b.SetFaceSurface(fi, sRef);
            }
        }

        return b.Build();
    }
}
