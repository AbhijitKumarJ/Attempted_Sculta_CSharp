using System;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

internal static class CylinderAndConeBuilder
{
    private const double MinDim = 1e-9;

    public static PolyMesh BuildCone(
        double bottomRadius,
        double topRadius,
        double height,
        int segments,
        uint opId)
    {
        if (!double.IsFinite(bottomRadius) || !double.IsFinite(topRadius) || !double.IsFinite(height) ||
            bottomRadius < 0.0 || topRadius < 0.0 || height <= MinDim ||
            (bottomRadius <= MinDim && topRadius <= MinDim))
        {
            return PolyMesh.Empty;
        }

        int n = System.Math.Clamp(segments, 3, 256);
        double hz = height * 0.5;
        bool hasBottomRing = bottomRadius > MinDim;
        bool hasTopRing = topRadius > MinDim;

        var b = new PolyMeshBuilder(vertexCapacity: (2 * n) + 2, faceCapacity: n + 2);

        int[]? botRing = hasBottomRing ? new int[n] : null;
        int[]? topRing = hasTopRing ? new int[n] : null;
        int botApex = -1;
        int topApex = -1;

        if (hasBottomRing)
        {
            for (int i = 0; i < n; i++)
            {
                double theta = (2.0 * System.Math.PI * i) / n;
                botRing![i] = b.AddVertex(new Vec3(
                    bottomRadius * System.Math.Cos(theta),
                    bottomRadius * System.Math.Sin(theta),
                    -hz));
            }
        }
        else
        {
            botApex = b.AddVertex(new Vec3(0.0, 0.0, -hz));
        }

        if (hasTopRing)
        {
            for (int i = 0; i < n; i++)
            {
                double theta = (2.0 * System.Math.PI * i) / n;
                topRing![i] = b.AddVertex(new Vec3(
                    topRadius * System.Math.Cos(theta),
                    topRadius * System.Math.Sin(theta),
                    hz));
            }
        }
        else
        {
            topApex = b.AddVertex(new Vec3(0.0, 0.0, hz));
        }

        SurfaceRef? sideSurfRef = null;
        if (n >= AnalyticSurface.MinAnalyticCurvedSegs)
        {
            if (System.Math.Abs(topRadius - bottomRadius) <= 1e-9)
            {
                sideSurfRef = new SurfaceRef(b.AddSurface(AnalyticSurface.Cylinder(Vec3.Zero, Vec3.UnitZ, bottomRadius)), true);
            }
            else if (topRadius > bottomRadius)
            {
                double semiAngle = System.Math.Atan2(topRadius - bottomRadius, height);
                sideSurfRef = new SurfaceRef(b.AddSurface(AnalyticSurface.Cone(new Vec3(0, 0, -hz), Vec3.UnitZ, bottomRadius, semiAngle)), true);
            }
            else
            {
                double semiAngle = System.Math.Atan2(bottomRadius - topRadius, height);
                sideSurfRef = new SurfaceRef(b.AddSurface(AnalyticSurface.Cone(new Vec3(0, 0, hz), -Vec3.UnitZ, topRadius, semiAngle)), true);
            }
        }

        // Side faces: outward CCW when viewed from outside.
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            int fi = b.FaceCount;
            if (hasBottomRing && hasTopRing)
            {
                b.AddFace([botRing![i], botRing[next], topRing![next], topRing[i]], opId, "side");
            }
            else if (hasBottomRing)
            {
                b.AddFace([botRing![i], botRing[next], topApex], opId, "side");
            }
            else
            {
                b.AddFace([botApex, topRing![next], topRing[i]], opId, "side");
            }

            if (sideSurfRef.HasValue)
            {
                b.SetFaceSurface(fi, sideSurfRef);
            }
        }

        // Bottom cap points -Z, so it runs clockwise in XY.
        if (hasBottomRing)
        {
            int fi = b.FaceCount;
            uint sBot = b.AddSurface(AnalyticSurface.Plane(new Vec3(0, 0, -hz), -Vec3.UnitZ));
            Span<int> cap = n <= 64 ? stackalloc int[n] : new int[n];
            for (int i = 0; i < n; i++)
            {
                cap[i] = botRing![n - 1 - i];
            }

            b.AddFace(cap, opId, "bottom");
            b.SetFaceSurface(fi, new SurfaceRef(sBot, true));
        }

        // Top cap points +Z, so it runs counter-clockwise in XY.
        if (hasTopRing)
        {
            int fi = b.FaceCount;
            uint sTop = b.AddSurface(AnalyticSurface.Plane(new Vec3(0, 0, hz), Vec3.UnitZ));
            b.AddFace(topRing.AsSpan(), opId, "top");
            b.SetFaceSurface(fi, new SurfaceRef(sTop, true));
        }

        return b.Build();
    }
}
