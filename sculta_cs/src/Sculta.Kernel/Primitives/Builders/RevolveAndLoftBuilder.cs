using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

internal static class RevolveAndLoftBuilder
{
    private const double AxisEps = 1e-9;

    public static PolyMesh BuildRevolve(
        ReadOnlySpan<(double Radius, double Z)> profile,
        int segments,
        uint opId)
    {
        if (profile.Length < 2)
        {
            return PolyMesh.Empty;
        }

        var distinct = new List<(double R, double Z)>(profile.Length);
        for (int i = 0; i < profile.Length; i++)
        {
            (double radius, double z) = profile[i];
            if (!double.IsFinite(radius) || !double.IsFinite(z) || radius < -AxisEps)
            {
                return PolyMesh.Empty;
            }

            radius = System.Math.Max(0.0, radius);
            if (distinct.Count > 0)
            {
                (double prevR, double prevZ) = distinct[^1];
                if (System.Math.Abs(prevR - radius) <= AxisEps &&
                    System.Math.Abs(prevZ - z) <= AxisEps)
                {
                    continue;
                }
            }

            distinct.Add((radius, z));
        }

        if (distinct.Count < 2)
        {
            return PolyMesh.Empty;
        }

        int m = distinct.Count;
        bool closedLoop =
            System.Math.Abs(distinct[0].R - distinct[m - 1].R) <= AxisEps &&
            System.Math.Abs(distinct[0].Z - distinct[m - 1].Z) <= AxisEps;

        if (closedLoop && m < 4)
        {
            return PolyMesh.Empty;
        }

        // Open profiles are expected bottom-to-top. Reversing keeps the bottom cap
        // at the bottom; EnsureOutward then fixes either meridian orientation.
        bool reverseOrder = !closedLoop && distinct[m - 1].Z < distinct[0].Z;
        var pts = new (double R, double Z)[closedLoop ? m - 1 : m];
        for (int i = 0; i < pts.Length; i++)
        {
            pts[i] = reverseOrder ? distinct[m - 1 - i] : distinct[i];
        }

        int n = System.Math.Clamp(segments, 3, 256);
        int ringCount = pts.Length;

        var b = new PolyMeshBuilder(vertexCapacity: ringCount * n, faceCapacity: (ringCount * n) + 2);
        var ringVerts = new int[ringCount][];
        var poleVert = new int[ringCount];

        for (int p = 0; p < ringCount; p++)
        {
            if (pts[p].R <= AxisEps)
            {
                poleVert[p] = b.AddVertex(new Vec3(0.0, 0.0, pts[p].Z));
                ringVerts[p] = [];
            }
            else
            {
                poleVert[p] = -1;
                var ring = new int[n];
                for (int s = 0; s < n; s++)
                {
                    double theta = (2.0 * System.Math.PI * s) / n;
                    ring[s] = b.AddVertex(new Vec3(
                        pts[p].R * System.Math.Cos(theta),
                        pts[p].R * System.Math.Sin(theta),
                        pts[p].Z));
                }
                ringVerts[p] = ring;
            }
        }

        int segPairs = closedLoop ? ringCount : ringCount - 1;
        for (int p = 0; p < segPairs; p++)
        {
            int nextP = (p + 1) % ringCount;
            bool pIsPole = poleVert[p] >= 0;
            bool nextIsPole = poleVert[nextP] >= 0;

            if (pIsPole && nextIsPole)
            {
                continue;
            }

            for (int s = 0; s < n; s++)
            {
                int ns = (s + 1) % n;
                if (!pIsPole && !nextIsPole)
                {
                    b.AddFace(
                        [ringVerts[p][s], ringVerts[p][ns], ringVerts[nextP][ns], ringVerts[nextP][s]],
                        opId,
                        "side");
                }
                else if (pIsPole)
                {
                    b.AddFace([poleVert[p], ringVerts[nextP][ns], ringVerts[nextP][s]], opId, "side");
                }
                else
                {
                    b.AddFace([ringVerts[p][s], ringVerts[p][ns], poleVert[nextP]], opId, "side");
                }
            }
        }

        if (!closedLoop)
        {
            if (poleVert[0] < 0)
            {
                Span<int> cap = n <= 64 ? stackalloc int[n] : new int[n];
                for (int s = 0; s < n; s++)
                {
                    cap[s] = ringVerts[0][n - 1 - s];
                }
                b.AddFace(cap, opId, "bottom");
            }

            int last = ringCount - 1;
            if (poleVert[last] < 0)
            {
                b.AddFace(ringVerts[last].AsSpan(), opId, "top");
            }
        }

        return b.Build();
    }

    public static PolyMesh BuildLoft(
        ReadOnlySpan<ReadOnlyMemory<Vec3>> rings,
        bool capEnds,
        uint opId)
    {
        if (rings.Length < 2)
        {
            return PolyMesh.Empty;
        }

        int segs = rings[0].Length;
        if (segs < 3)
        {
            return PolyMesh.Empty;
        }

        for (int r = 1; r < rings.Length; r++)
        {
            if (rings[r].Length != segs)
            {
                return PolyMesh.Empty;
            }
        }

        var b = new PolyMeshBuilder(
            vertexCapacity: rings.Length * segs,
            faceCapacity: ((rings.Length - 1) * segs) + 2);
        var indices = new int[rings.Length, segs];

        for (int r = 0; r < rings.Length; r++)
        {
            ReadOnlySpan<Vec3> span = rings[r].Span;
            for (int s = 0; s < segs; s++)
            {
                if (!span[s].IsFinite)
                {
                    return PolyMesh.Empty;
                }
                indices[r, s] = b.AddVertex(span[s]);
            }
        }

        for (int r = 0; r < rings.Length - 1; r++)
        {
            for (int s = 0; s < segs; s++)
            {
                int ns = (s + 1) % segs;
                b.AddFace(
                    [indices[r, s], indices[r, ns], indices[r + 1, ns], indices[r + 1, s]],
                    opId,
                    "side");
            }
        }

        if (capEnds)
        {
            Span<int> bottom = segs <= 64 ? stackalloc int[segs] : new int[segs];
            Span<int> top = segs <= 64 ? stackalloc int[segs] : new int[segs];
            int lastRing = rings.Length - 1;

            for (int s = 0; s < segs; s++)
            {
                bottom[s] = indices[0, segs - 1 - s];
                top[s] = indices[lastRing, s];
            }

            b.AddFace(bottom, opId, "bottom");
            b.AddFace(top, opId, "top");
        }

        return b.Build();
    }
}
