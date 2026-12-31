using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Invariants;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Topology;

/// <summary>Result of <see cref="QuadRingCutter.Cut"/>.</summary>
public sealed record QuadRingCut(
    PolyMesh Mesh,
    ImmutableArray<int> SourceFaces,
    ImmutableArray<(int U, int V)> Edges);

/// <summary>
/// Directed quad-ring loop cuts with face ancestry and per-corner attribute interpolation
/// (upstream <c>quad_ring.rs</c>).
/// </summary>
public static class QuadRingCutter
{
    private const int MaxGeneratedVerts = 1_000_000;

    public static QuadRingCut Cut(
        PolyMesh mesh,
        int seedA,
        int seedB,
        ReadOnlySpan<double> fractions,
        uint opId = 1)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (fractions.IsEmpty)
        {
            throw new ArgumentException("cut_quad_ring: fractions must not be empty.", nameof(fractions));
        }

        double prevT = 0.0;
        for (int i = 0; i < fractions.Length; i++)
        {
            double t = fractions[i];
            if (!double.IsFinite(t) || t <= 0.0 || t >= 1.0 || t <= prevT)
            {
                throw new ArgumentException(
                    $"cut_quad_ring: fractions must be finite, strictly in (0, 1), and strictly increasing (bad value {t}).",
                    nameof(fractions));
            }

            prevT = t;
        }

        int nv = mesh.Vertices.Length;
        if (seedA == seedB || (uint)seedA >= (uint)nv || (uint)seedB >= (uint)nv)
        {
            throw new ArgumentException($"cut_quad_ring: invalid seed edge [{seedA}, {seedB}].");
        }

        MeshInvariants inv = new MeshInvariantsVerifier().Compute(mesh);
        if (!inv.Watertight || !inv.ConsistentWinding || inv.BoundaryEdges > 0 || inv.NonManifoldEdges > 0 || inv.NonManifoldVerts > 0)
        {
            throw new InvalidOperationException("cut_quad_ring: input mesh must be a closed oriented solid.");
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            if (!f.Uvs.IsDefaultOrEmpty && f.Uvs.Length != f.VertexCount)
            {
                throw new InvalidOperationException($"cut_quad_ring: incomplete UV array on face {fi}.");
            }

            if (!f.Colors.IsDefaultOrEmpty && f.Colors.Length != f.VertexCount)
            {
                throw new InvalidOperationException($"cut_quad_ring: incomplete color array on face {fi}.");
            }
        }

        var heMap = new Dictionary<(int U, int V), (int Face, int Corner)>(IntPairComparer.Instance);
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            int n = fv.Length;
            for (int ci = 0; ci < n; ci++)
            {
                var key = (fv[ci], fv[(ci + 1) % n]);
                if (!heMap.TryAdd(key, (fi, ci)))
                {
                    throw new InvalidOperationException(
                        $"cut_quad_ring: duplicate directed edge ({key.Item1}, {key.Item2}).");
                }
            }
        }

        if (!heMap.ContainsKey((seedA, seedB)) || !heMap.ContainsKey((seedB, seedA)))
        {
            throw new InvalidOperationException($"cut_quad_ring: [{seedA}, {seedB}] is not a mesh edge.");
        }

        double charLen = System.Math.Max(mesh.Bounds.Size.Length, 1.0);
        double planeTol = 1e-5 * charLen;
        double surfTol = 1e-4 * charLen;

        var ringEdges = new List<(int A, int B)>();
        var ringQuads = new List<(int Face, int CornerA)>();
        var visitedEdges = new HashSet<ulong>(EdgeKeyComparer.Instance);
        var visitedFaces = new HashSet<int>();

        int curA = seedA;
        int curB = seedB;
        while (true)
        {
            if (!visitedEdges.Add(EdgeKey.Undirected(curA, curB)))
            {
                throw new InvalidOperationException("cut_quad_ring: ring revisited an edge without closing cleanly.");
            }

            ringEdges.Add((curA, curB));
            if (!heMap.TryGetValue((curA, curB), out (int Face, int Corner) hit))
            {
                throw new InvalidOperationException("cut_quad_ring: broken half-edge adjacency.");
            }

            if (!visitedFaces.Add(hit.Face))
            {
                throw new InvalidOperationException("cut_quad_ring: quad ring self-intersects.");
            }

            if (!IsConvexPlanarQuad(mesh, hit.Face, planeTol))
            {
                throw new InvalidOperationException($"cut_quad_ring: face {hit.Face} is not a convex planar quad.");
            }

            ringQuads.Add((hit.Face, hit.Corner));
            ImmutableArray<int> fv = mesh.Faces[hit.Face].VertexIndices;
            int nextB = fv[(hit.Corner + 2) & 3];
            int nextA = fv[(hit.Corner + 3) & 3];
            if (nextA == seedA && nextB == seedB)
            {
                break;
            }

            if (nextA == seedB && nextB == seedA)
            {
                throw new InvalidOperationException("cut_quad_ring: Mobius/reversed orientation around quad ring.");
            }

            curA = nextA;
            curB = nextB;
        }

        var usedVerts = new HashSet<int>(ringEdges.Count * 2);
        foreach ((int a, int b) in ringEdges)
        {
            if (!usedVerts.Add(a) || !usedVerts.Add(b))
            {
                throw new InvalidOperationException("cut_quad_ring: ring edges share a repeated endpoint.");
            }
        }

        int k = fractions.Length;
        int nRing = ringEdges.Count;
        long newVertCount = (long)nRing * k;
        if (newVertCount > MaxGeneratedVerts)
        {
            throw new InvalidOperationException(
                $"cut_quad_ring: generated vertex count ({newVertCount}) exceeds limit ({MaxGeneratedVerts}).");
        }

        var builder = new PolyMeshBuilder(nv + (int)newVertCount, mesh.Faces.Length + (int)newVertCount)
        {
            SmoothAngleDeg = mesh.SmoothAngleDeg,
            WeightedNormals = mesh.WeightedNormals,
        };
        foreach (Vec3 p in mesh.Vertices) builder.AddVertex(p);
        foreach (MaterialDescriptor m in mesh.Materials) builder.AddMaterial(m);
        foreach (AnalyticSurface s in mesh.Surfaces) builder.AddSurface(s);

        var edgeSamples = new int[nRing][];
        for (int ei = 0; ei < nRing; ei++)
        {
            var (a, b) = ringEdges[ei];
            Vec3 pa = mesh.Vertices[a];
            Vec3 pb = mesh.Vertices[b];
            int fLeft = ringQuads[ei].Face;
            int fRight = ringQuads[(ei + nRing - 1) % nRing].Face;
            int[] vids = new int[k];

            for (int j = 0; j < k; j++)
            {
                Vec3 p = Vec3.Lerp(pa, pb, fractions[j]);
                CheckAnalytic(mesh, fLeft, p, surfTol);
                CheckAnalytic(mesh, fRight, p, surfTol);
                vids[j] = builder.AddVertex(p);
            }

            edgeSamples[ei] = vids;
        }

        var ringFacePos = new Dictionary<int, int>(nRing);
        for (int pos = 0; pos < nRing; pos++)
        {
            ringFacePos[ringQuads[pos].Face] = pos;
        }

        var sourceFaces = ImmutableArray.CreateBuilder<int>(mesh.Faces.Length + (nRing * k));
        Span<int> quadVerts = stackalloc int[4];

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            if (!ringFacePos.TryGetValue(fi, out int pos))
            {
                int outIdx = builder.FaceCount;
                builder.AddFace(f.VertexIndices.AsSpan(), f.OpId, materialId: f.MaterialId, explicitLineage: f.Lineage, uvs: f.Uvs, colors: f.Colors);
                if (f.Surface.HasValue) builder.SetFaceSurface(outIdx, f.Surface);
                sourceFaces.Add(fi);
                continue;
            }

            int ciA = ringQuads[pos].CornerA;
            int ciB = (ciA + 1) & 3;
            int ciC = (ciA + 2) & 3;
            int ciD = (ciA + 3) & 3;

            int va = f.VertexIndices[ciA];
            int vb = f.VertexIndices[ciB];
            int vc = f.VertexIndices[ciC];
            int vd = f.VertexIndices[ciD];
            int[] leftV = edgeSamples[pos];
            int[] rightV = edgeSamples[(pos + 1) % nRing];

            var leftChain = new (int Vid, double T)[k + 2];
            var rightChain = new int[k + 2];
            leftChain[0] = (va, 0.0);
            rightChain[0] = vd;
            for (int j = 0; j < k; j++)
            {
                leftChain[j + 1] = (leftV[j], fractions[j]);
                rightChain[j + 1] = rightV[j];
            }

            leftChain[k + 1] = (vb, 1.0);
            rightChain[k + 1] = vc;

            for (int band = 0; band <= k; band++)
            {
                quadVerts[0] = leftChain[band].Vid;
                quadVerts[1] = leftChain[band + 1].Vid;
                quadVerts[2] = rightChain[band + 1];
                quadVerts[3] = rightChain[band];

                double t0 = leftChain[band].T;
                double t1 = leftChain[band + 1].T;

                ImmutableArray<UvCoord> uvs = default;
                if (f.HasUvs)
                {
                    UvCoord ua = f.Uvs[ciA];
                    UvCoord ub = f.Uvs[ciB];
                    UvCoord uc = f.Uvs[ciC];
                    UvCoord ud = f.Uvs[ciD];
                    uvs = [LerpUv(ua, ub, t0), LerpUv(ua, ub, t1), LerpUv(ud, uc, t1), LerpUv(ud, uc, t0)];
                }

                ImmutableArray<ColorRgba> cols = default;
                if (f.HasColors)
                {
                    ColorRgba ca = f.Colors[ciA];
                    ColorRgba cb = f.Colors[ciB];
                    ColorRgba cc = f.Colors[ciC];
                    ColorRgba cd = f.Colors[ciD];
                    cols = [LerpColor(ca, cb, t0), LerpColor(ca, cb, t1), LerpColor(cd, cc, t1), LerpColor(cd, cc, t0)];
                }

                int outIdx = builder.FaceCount;
                builder.AddFace(quadVerts, opId, materialId: f.MaterialId, uvs: uvs, colors: cols);
                if (f.Surface.HasValue) builder.SetFaceSurface(outIdx, f.Surface);
                sourceFaces.Add(fi);
            }
        }

        var edges = ImmutableArray.CreateBuilder<(int U, int V)>(nRing * k);
        for (int j = 0; j < k; j++)
        {
            for (int pos = 0; pos < nRing; pos++)
            {
                edges.Add((edgeSamples[pos][j], edgeSamples[(pos + 1) % nRing][j]));
            }
        }

        return new QuadRingCut(builder.Build(), sourceFaces.MoveToImmutable(), edges.MoveToImmutable());
    }

    private static void CheckAnalytic(PolyMesh mesh, int fi, Vec3 p, double surfTol)
    {
        if (mesh.Faces[fi].Surface is SurfaceRef sr && sr.Id < mesh.Surfaces.Length)
        {
            if (System.Math.Abs(mesh.Surfaces[(int)sr.Id].SignedDistance(p)) > surfTol)
            {
                throw new InvalidOperationException(
                    $"cut_quad_ring: sample on face {fi} departs from analytic surface.");
            }
        }
    }

    private static bool IsConvexPlanarQuad(PolyMesh mesh, int fi, double planeTol)
    {
        Face f = mesh.Faces[fi];
        if (f.VertexCount != 4)
        {
            return false;
        }

        Vec3 p0 = mesh.Vertices[f.VertexIndices[0]];
        Vec3 p1 = mesh.Vertices[f.VertexIndices[1]];
        Vec3 p2 = mesh.Vertices[f.VertexIndices[2]];
        Vec3 p3 = mesh.Vertices[f.VertexIndices[3]];
        Vec3 n = ((p1 - p0).Cross(p2 - p0)) + ((p2 - p0).Cross(p3 - p0));
        double nl = n.Length;
        if (!double.IsFinite(nl) || nl <= 1e-12)
        {
            return false;
        }

        Vec3 unitN = n / nl;
        Vec3 c = (p0 + p1 + p2 + p3) * 0.25;
        if (System.Math.Abs((p0 - c).Dot(unitN)) > planeTol ||
            System.Math.Abs((p1 - c).Dot(unitN)) > planeTol ||
            System.Math.Abs((p2 - c).Dot(unitN)) > planeTol ||
            System.Math.Abs((p3 - c).Dot(unitN)) > planeTol)
        {
            return false;
        }

        Vec3[] p = [p0, p1, p2, p3];
        for (int i = 0; i < 4; i++)
        {
            Vec3 e1 = p[(i + 1) & 3] - p[i];
            Vec3 e2 = p[(i + 2) & 3] - p[(i + 1) & 3];
            if (e1.Cross(e2).Dot(unitN) <= 1e-12)
            {
                return false;
            }
        }

        return true;
    }

    private static UvCoord LerpUv(UvCoord a, UvCoord b, double t)
    {
        double s = 1.0 - t;
        return new UvCoord((float)((a.U * s) + (b.U * t)), (float)((a.V * s) + (b.V * t)));
    }

    private static ColorRgba LerpColor(ColorRgba a, ColorRgba b, double t)
    {
        double s = 1.0 - t;
        return new ColorRgba(
            (float)((a.R * s) + (b.R * t)),
            (float)((a.G * s) + (b.G * t)),
            (float)((a.B * s) + (b.B * t)),
            (float)((a.A * s) + (b.A * t)));
    }
}
