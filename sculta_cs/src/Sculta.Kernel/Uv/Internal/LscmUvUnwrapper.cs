using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Operations.Internal;
using Sculta.Kernel.Policies;
using Sculta.Kernel.Selectors.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Uv.Internal;

/// <summary>
/// Full LSCM UV pipeline: dihedral chart segmentation, exact planar projection
/// or CSR Jacobi-PCG LSCM, rotating-calipers box alignment, concave/strip
/// bisection, and multi-heuristic MaxRects atlas packing.
/// </summary>
internal static class LscmUvUnwrapper
{
    private const double InvSqrt2 = 0.70710678118654752440;

    private static readonly (double Dx, double Dy, double Px, double Py)[] CutAxes =
    [
        (1.0, 0.0, 0.0, 1.0),
        (0.0, 1.0, -1.0, 0.0),
        (InvSqrt2, InvSqrt2, -InvSqrt2, InvSqrt2),
        (InvSqrt2, -InvSqrt2, InvSqrt2, InvSqrt2)
    ];

    private sealed class Chart
    {
        public required int[] Faces { get; init; }
        public required int[][] FaceLocalVerts { get; init; }
        public required (double U, double V)[] Uvs { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public double Area3D { get; init; }
        public int BadTris { get; set; }
    }

    public static UvUnwrapResult Unwrap(PolyMesh mesh, double angleDeg, float margin, UvPolicy? explicitPolicy)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("unwrap: empty mesh.");
        }

        double safeAngle = double.IsFinite(angleDeg) ? System.Math.Clamp(angleDeg, 5.0, 179.0) : 45.0;
        double safeMargin = float.IsFinite(margin) ? System.Math.Clamp((double)margin, 0.0, 0.08) : 0.01;

        int nf = mesh.Faces.Length;
        var faceN = new Vec3[nf];
        var faceC = new Vec3[nf];
        var faceA = new double[nf];
        double totalArea = 0.0;

        for (int fi = 0; fi < nf; fi++)
        {
            faceN[fi] = mesh.ComputeFaceNormal(fi);
            faceC[fi] = mesh.ComputeFaceCentroid(fi);
            double a = UvStrategyBandit.ComputeFaceArea(mesh, fi);
            faceA[fi] = a;
            totalArea += a;
        }

        HalfEdgeAdjacency adj = HalfEdgeAdjacency.Build(mesh);
        var faceNbrs = BuildFaceNeighbors(nf, adj);

        int arm = explicitPolicy.HasValue
            ? 0
            : UvStrategyBandit.PredictArmCached(mesh, safeAngle, faceN, faceC, faceA, totalArea, adj);
        UvPolicy policy = explicitPolicy ?? UvPolicy.Arms[arm];

        // 1. Segment faces into smooth dihedral open topological disks.
        List<int[]> rawCharts = SegmentCharts(mesh, faceN, faceC, faceA, totalArea, faceNbrs, safeAngle, policy);

        // 2. Solve planar/LSCM parameterization and align via rotating calipers.
        var charts = new List<Chart>(rawCharts.Count);
        for (int i = 0; i < rawCharts.Count; i++)
        {
            Chart ch = SolveChartLscm(mesh, rawCharts[i], faceN, faceA);
            AlignChartRotatingCalipers(ch);
            charts.Add(ch);
        }

        // 3. Pass-1 concave chart bisection (28 candidate cuts ranked by UvSplitPreRanker).
        if (charts.Count <= 256)
        {
            charts = RefineConcaveCharts(mesh, charts, faceN, faceA, faceNbrs, totalArea, policy);
        }

        // 4. Pass-2 elongated strip bisection.
        if (charts.Count <= 256)
        {
            charts = RefineElongatedStrips(mesh, charts, faceN, faceA, faceNbrs, totalArea, policy);
        }

        // 5. Pack charts into [0, 1]^2 via multi-heuristic MaxRects + binary search.
        (double U, double V, bool Rotated)[] placements = PackChartsMaxRects(
            charts, safeMargin, policy, out double atlasSide);

        double invSide = atlasSide > 1e-12 ? 1.0 / atlasSide : 1.0;

        // 6. Populate immutable Face.Uvs and compute final UvStats.
        var faceUvs = new ImmutableArray<UvCoord>[nf];
        double packedFaceArea = 0.0;
        double stretchSum = 0.0;
        double maxStretch = 1.0;
        int triCount = 0;
        int invertedTris = 0;
        double rhoSum = 0.0, rhoSqSum = 0.0, rhoWeight = 0.0;

        for (int ci = 0; ci < charts.Count; ci++)
        {
            Chart ch = charts[ci];
            var (px, py, rotated) = placements[ci];

            var finalUvs = new (double U, double V)[ch.Uvs.Length];
            for (int vi = 0; vi < ch.Uvs.Length; vi++)
            {
                double u = ch.Uvs[vi].U;
                double v = ch.Uvs[vi].V;
                if (rotated)
                {
                    (u, v) = (v, ch.W - u);
                }

                double fu = System.Math.Clamp((px + u) * invSide, 0.0, 1.0);
                double fv = System.Math.Clamp((py + v) * invSide, 0.0, 1.0);
                finalUvs[vi] = (fu, fv);
            }

            for (int lfi = 0; lfi < ch.Faces.Length; lfi++)
            {
                int fi = ch.Faces[lfi];
                int[] lv = ch.FaceLocalVerts[lfi];
                var fvIndices = mesh.Faces[fi].VertexIndices;
                var uvBuilder = ImmutableArray.CreateBuilder<UvCoord>(lv.Length);
                for (int k = 0; k < lv.Length; k++)
                {
                    var uv = finalUvs[lv[k]];
                    uvBuilder.Add(new UvCoord((float)uv.U, (float)uv.V));
                }

                faceUvs[fi] = uvBuilder.MoveToImmutable();

                // Accumulate triangle quality metrics in final [0, 1]^2 space.
                for (int k = 1; k < lv.Length - 1; k++)
                {
                    Vec3 va = mesh.Vertices[fvIndices[0]];
                    Vec3 vb = mesh.Vertices[fvIndices[k]];
                    Vec3 vc = mesh.Vertices[fvIndices[k + 1]];
                    double a3 = 0.5 * (vb - va).Cross(vc - va).Length;

                    var ua = finalUvs[lv[0]];
                    var ub = finalUvs[lv[k]];
                    var uc = finalUvs[lv[k + 1]];
                    double signedA2 = 0.5 * (((ub.U - ua.U) * (uc.V - ua.V)) - ((uc.U - ua.U) * (ub.V - ua.V)));
                    double a2 = System.Math.Abs(signedA2);
                    packedFaceArea += a2;

                    if (a3 > 1e-12)
                    {
                        if (!double.IsFinite(signedA2) || signedA2 <= -1e-12)
                        {
                            invertedTris++;
                        }

                        if (a2 > 1e-12)
                        {
                            double rho = System.Math.Sqrt(a2 / a3);
                            rhoSum += a3 * rho;
                            rhoSqSum += a3 * rho * rho;
                            rhoWeight += a3;

                            double e13 = (vb - va).LengthSquared;
                            double e23 = (vc - va).LengthSquared;
                            double e33 = (vc - vb).LengthSquared;
                            double e12 = DistSq2D(ub, ua);
                            double e22 = DistSq2D(uc, ua);
                            double e32 = DistSq2D(uc, ub);

                            double q3 = (e13 + e23 + e33) / (4.0 * 1.7320508075688772 * a3);
                            double q2 = (e12 + e22 + e32) / (4.0 * 1.7320508075688772 * a2);
                            double str = System.Math.Clamp(
                                System.Math.Max(q2 / System.Math.Max(q3, 1e-9), q3 / System.Math.Max(q2, 1e-9)),
                                1.0,
                                20.0);

                            stretchSum += str;
                            if (str > maxStretch)
                            {
                                maxStretch = str;
                            }

                            triCount++;
                        }
                    }
                }
            }
        }

        // Freeze updated PolyMesh with populated Face.Uvs.
        var builder = PolyMeshBuilder.FromTemplate(mesh);
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            builder.AddVertex(mesh.Vertices[i]);
        }

        for (int fi = 0; fi < nf; fi++)
        {
            Face orig = mesh.Faces[fi];
            builder.AddRawFace(orig with { Uvs = faceUvs[fi] });
        }

        double meanStretch = triCount > 0 ? stretchSum / triCount : 1.0;
        double texelCv = 0.0;
        if (rhoWeight > 1e-12 && rhoSum > 1e-12)
        {
            double meanRho = rhoSum / rhoWeight;
            double varRho = System.Math.Max((rhoSqSum / rhoWeight) - (meanRho * meanRho), 0.0);
            texelCv = System.Math.Sqrt(varRho) / meanRho;
        }

        var stats = new UvStats(
            Charts: charts.Count,
            Utilization: System.Math.Clamp(packedFaceArea, 0.0, 1.0),
            MeanStretch: meanStretch,
            MaxStretch: maxStretch,
            InvertedTris: invertedTris,
            TexelCv: texelCv);

        return new UvUnwrapResult(builder.Build(), stats, arm);
    }

    private static List<int>[] BuildFaceNeighbors(int faceCount, HalfEdgeAdjacency adj)
    {
        var nbrs = new List<int>[faceCount];
        for (int i = 0; i < faceCount; i++)
        {
            nbrs[i] = new List<int>(4);
        }

        var edges = adj.Edges;
        for (int i = 0; i < edges.Length; i++)
        {
            var e = edges[i];
            if (e.FaceA >= 0 && e.FaceB >= 0 && e.FaceA != e.FaceB)
            {
                nbrs[e.FaceA].Add(e.FaceB);
                nbrs[e.FaceB].Add(e.FaceA);
            }
        }

        return nbrs;
    }

    private static List<int[]> SegmentCharts(
        PolyMesh mesh,
        Vec3[] faceN,
        Vec3[] faceC,
        double[] faceA,
        double totalArea,
        List<int>[] faceNbrs,
        double angleDeg,
        UvPolicy policy)
    {
        int nf = mesh.Faces.Length;
        double cosThresh = System.Math.Cos(angleDeg * (System.Math.PI / 180.0));

        // Seed flood-fill in descending face-area order for deterministic major-face charts.
        int[] order = new int[nf];
        for (int i = 0; i < nf; i++)
        {
            order[i] = i;
        }

        Array.Sort(order, (a, b) =>
        {
            int cmp = faceA[b].CompareTo(faceA[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        int[] chartId = new int[nf];
        Array.Fill(chartId, -1);
        var charts = new List<List<int>>();
        var queue = new Queue<int>();

        for (int oi = 0; oi < nf; oi++)
        {
            int seed = order[oi];
            if (chartId[seed] >= 0)
            {
                continue;
            }

            int cid = charts.Count;
            var faces = new List<int>();
            Vec3 avgN = faceN[seed] * System.Math.Max(faceA[seed], 1e-12);
            double wSum = System.Math.Max(faceA[seed], 1e-12);

            chartId[seed] = cid;
            queue.Enqueue(seed);

            while (queue.Count > 0)
            {
                int fi = queue.Dequeue();
                faces.Add(fi);
                Vec3 curUnit = (avgN / wSum).Normalized();

                var nbrs = faceNbrs[fi];
                for (int k = 0; k < nbrs.Count; k++)
                {
                    int nb = nbrs[k];
                    if (chartId[nb] >= 0)
                    {
                        continue;
                    }

                    if (faceN[fi].Dot(faceN[nb]) >= cosThresh &&
                        curUnit.Dot(faceN[nb]) >= policy.SeedDotMin)
                    {
                        chartId[nb] = cid;
                        double w = System.Math.Max(faceA[nb], 1e-12);
                        avgN += faceN[nb] * w;
                        wSum += w;
                        queue.Enqueue(nb);
                    }
                }
            }

            charts.Add(faces);
        }

        // Enforce open topological disks: split any closed chart (no boundary edges,
        // e.g. a sphere) along its principal axis.
        var diskCharts = new List<int[]>(charts.Count);
        for (int i = 0; i < charts.Count; i++)
        {
            int[] arr = [.. charts[i]];
            if (!HasChartBoundary(mesh, arr) && arr.Length >= 4)
            {
                SplitClosedChartAlongPrincipalAxis(arr, faceC, faceNbrs, diskCharts);
            }
            else
            {
                diskCharts.Add(arr);
            }
        }

        return diskCharts;
    }

    private static bool HasChartBoundary(PolyMesh mesh, int[] faces)
    {
        var keys = new List<ulong>(faces.Length * 4);
        for (int i = 0; i < faces.Length; i++)
        {
            var fv = mesh.Faces[faces[i]].VertexIndices;
            for (int k = 0; k < fv.Length; k++)
            {
                keys.Add(EdgeKey.Undirected(fv[k], fv[(k + 1) % fv.Length]));
            }
        }

        keys.Sort();

        int idx = 0;
        while (idx < keys.Count)
        {
            int end = idx + 1;
            while (end < keys.Count && keys[end] == keys[idx])
            {
                end++;
            }

            if (end - idx == 1)
            {
                return true;
            }

            idx = end;
        }

        return false;
    }

    private static void SplitClosedChartAlongPrincipalAxis(
        int[] faces,
        Vec3[] faceC,
        List<int>[] faceNbrs,
        List<int[]> output)
    {
        Vec3 mean = Vec3.Zero;
        for (int i = 0; i < faces.Length; i++)
        {
            mean += faceC[faces[i]];
        }

        mean /= faces.Length;

        // Choose axis of greatest variance (X, Y, or Z).
        double vx = 0, vy = 0, vz = 0;
        for (int i = 0; i < faces.Length; i++)
        {
            Vec3 d = faceC[faces[i]] - mean;
            vx += d.X * d.X;
            vy += d.Y * d.Y;
            vz += d.Z * d.Z;
        }

        Axis splitAxis = vx >= vy && vx >= vz ? Axis.X : (vy >= vz ? Axis.Y : Axis.Z);
        double pivot = mean.Component(splitAxis);

        var sideA = new List<int>(faces.Length / 2);
        var sideB = new List<int>(faces.Length / 2);
        for (int i = 0; i < faces.Length; i++)
        {
            if (faceC[faces[i]].Component(splitAxis) <= pivot)
            {
                sideA.Add(faces[i]);
            }
            else
            {
                sideB.Add(faces[i]);
            }
        }

        if (sideA.Count == 0 || sideB.Count == 0)
        {
            output.Add(faces);
            return;
        }

        foreach (int[] comp in SplitConnectedComponents(sideA, faceNbrs))
        {
            output.Add(comp);
        }

        foreach (int[] comp in SplitConnectedComponents(sideB, faceNbrs))
        {
            output.Add(comp);
        }
    }

    private static List<int[]> SplitConnectedComponents(List<int> faces, List<int>[] faceNbrs)
    {
        var set = new HashSet<int>(faces);
        var seen = new HashSet<int>(faces.Count);
        var comps = new List<int[]>();
        var q = new Queue<int>();

        for (int i = 0; i < faces.Count; i++)
        {
            int start = faces[i];
            if (!seen.Add(start))
            {
                continue;
            }

            var comp = new List<int>();
            q.Enqueue(start);
            while (q.Count > 0)
            {
                int fi = q.Dequeue();
                comp.Add(fi);
                var nbrs = faceNbrs[fi];
                for (int k = 0; k < nbrs.Count; k++)
                {
                    int nb = nbrs[k];
                    if (set.Contains(nb) && seen.Add(nb))
                    {
                        q.Enqueue(nb);
                    }
                }
            }

            comps.Add([.. comp]);
        }

        return comps;
    }

    private static Chart SolveChartLscm(PolyMesh mesh, int[] faces, Vec3[] faceN, double[] faceA)
    {
        var g2l = new Dictionary<int, int>(faces.Length * 3);
        var localToGlobal = new List<int>(faces.Length * 3);
        var faceLocalVerts = new int[faces.Length][];
        double area3D = 0.0;
        Vec3 avgN = Vec3.Zero;

        for (int lfi = 0; lfi < faces.Length; lfi++)
        {
            int fi = faces[lfi];
            double a = faceA[fi];
            area3D += a;
            avgN += faceN[fi] * System.Math.Max(a, 1e-12);

            var fv = mesh.Faces[fi].VertexIndices;
            int[] lv = new int[fv.Length];
            for (int k = 0; k < fv.Length; k++)
            {
                int gv = fv[k];
                if (!g2l.TryGetValue(gv, out int lid))
                {
                    lid = localToGlobal.Count;
                    g2l[gv] = lid;
                    localToGlobal.Add(gv);
                }

                lv[k] = lid;
            }

            faceLocalVerts[lfi] = lv;
        }

        avgN = avgN.Normalized();
        if (avgN.LengthSquared < 1e-12)
        {
            avgN = Vec3.UnitZ;
        }

        // Check if the chart is planar (all normals within ~2.5 degrees of avgN)
        // so an exact zero-distortion projection can be used.
        bool isPlanar = true;
        for (int lfi = 0; lfi < faces.Length; lfi++)
        {
            if (faceN[faces[lfi]].Dot(avgN) < 0.999)
            {
                isPlanar = false;
                break;
            }
        }

        int nv = localToGlobal.Count;
        var uvs = new (double U, double V)[nv];

        if (isPlanar || nv <= 3)
        {
            ProjectPlanar(mesh, localToGlobal, avgN, uvs);
        }
        else
        {
            bool solved = TrySolveSparseLscm(mesh, faces, faceLocalVerts, localToGlobal, uvs);
            if (!solved)
            {
                ProjectPlanar(mesh, localToGlobal, avgN, uvs);
            }
        }

        // Verify orientation and normalize UV scale to match the exact 3D metric
        // area (uniform texel density).
        double signedUvArea = 0.0;
        double absUvArea = 0.0;
        for (int lfi = 0; lfi < faces.Length; lfi++)
        {
            int[] lv = faceLocalVerts[lfi];
            for (int k = 1; k < lv.Length - 1; k++)
            {
                var a = uvs[lv[0]];
                var b = uvs[lv[k]];
                var c = uvs[lv[k + 1]];
                double sa = 0.5 * (((b.U - a.U) * (c.V - a.V)) - ((c.U - a.U) * (b.V - a.V)));
                signedUvArea += sa;
                absUvArea += System.Math.Abs(sa);
            }
        }

        if (signedUvArea < 0.0)
        {
            for (int i = 0; i < nv; i++)
            {
                uvs[i] = (-uvs[i].U, uvs[i].V);
            }
        }

        if (absUvArea > 1e-15 && area3D > 1e-15)
        {
            double sc = System.Math.Sqrt(area3D / absUvArea);
            for (int i = 0; i < nv; i++)
            {
                uvs[i] = (uvs[i].U * sc, uvs[i].V * sc);
            }
        }

        int badTris = CountBadUvTris(mesh, faces, faceLocalVerts, uvs, area3D);

        return new Chart
        {
            Faces = faces,
            FaceLocalVerts = faceLocalVerts,
            Uvs = uvs,
            Area3D = area3D,
            BadTris = badTris
        };
    }

    private static void ProjectPlanar(PolyMesh mesh, List<int> localToGlobal, Vec3 normal, (double U, double V)[] uvs)
    {
        Vec3 uAxis = (System.Math.Abs(normal.Z) < 0.9 ? Vec3.UnitZ.Cross(normal) : Vec3.UnitX.Cross(normal)).Normalized();
        Vec3 vAxis = normal.Cross(uAxis).Normalized();

        for (int i = 0; i < localToGlobal.Count; i++)
        {
            Vec3 p = mesh.Vertices[localToGlobal[i]];
            uvs[i] = (p.Dot(uAxis), p.Dot(vAxis));
        }
    }

    /// <summary>
    /// Least Squares Conformal Maps (Levy et al. 2002) solved via CSR
    /// Jacobi-Preconditioned Conjugate Gradient. Pins the two furthest chart
    /// boundary vertices to (0, 0) and (1, 0) and solves the SPD normal
    /// equations A^T A x = A^T b.
    /// </summary>
    private static bool TrySolveSparseLscm(
        PolyMesh mesh,
        int[] faces,
        int[][] faceLocalVerts,
        List<int> localToGlobal,
        (double U, double V)[] uvs)
    {
        int nv = localToGlobal.Count;
        var tris = new List<(int A, int B, int C)>(faces.Length * 2);
        var edgeCounts = new Dictionary<ulong, int>(faces.Length * 3, EdgeKeyComparer.Instance);

        for (int lfi = 0; lfi < faces.Length; lfi++)
        {
            int[] lv = faceLocalVerts[lfi];
            for (int k = 0; k < lv.Length; k++)
            {
                ulong ek = EdgeKey.Undirected(lv[k], lv[(k + 1) % lv.Length]);
                edgeCounts[ek] = edgeCounts.TryGetValue(ek, out int c) ? c + 1 : 1;
            }

            for (int k = 1; k < lv.Length - 1; k++)
            {
                tris.Add((lv[0], lv[k], lv[k + 1]));
            }
        }

        if (tris.Count == 0)
        {
            return false;
        }

        // Collect boundary vertices (or all vertices if degenerate) and pick the
        // two furthest apart as LSCM pins. Sort the keys before lookup so no
        // result depends on dictionary iteration order.
        var bndVerts = new List<int>(nv);
        var bndSet = new HashSet<int>();
        var boundaryKeys = new List<ulong>(edgeCounts.Count);
        foreach (ulong key in edgeCounts.Keys)
        {
            boundaryKeys.Add(key);
        }

        boundaryKeys.Sort();
        for (int i = 0; i < boundaryKeys.Count; i++)
        {
            ulong key = boundaryKeys[i];
            if (edgeCounts[key] == 1)
            {
                int u = (int)(key >> 32);
                int v = (int)(key & 0xFFFF_FFFFUL);
                if (bndSet.Add(u))
                {
                    bndVerts.Add(u);
                }

                if (bndSet.Add(v))
                {
                    bndVerts.Add(v);
                }
            }
        }

        if (bndVerts.Count < 2)
        {
            for (int i = 0; i < nv; i++)
            {
                bndVerts.Add(i);
            }
        }

        bndVerts.Sort();

        // Two-pass farthest-point search for deterministic diameter pins.
        int pin0 = bndVerts[0];
        double bestD = -1.0;
        Vec3 pSeed = mesh.Vertices[localToGlobal[pin0]];
        for (int i = 0; i < bndVerts.Count; i++)
        {
            double d = pSeed.DistanceSquaredTo(mesh.Vertices[localToGlobal[bndVerts[i]]]);
            if (d > bestD)
            {
                bestD = d;
                pin0 = bndVerts[i];
            }
        }

        int pin1 = pin0;
        bestD = -1.0;
        Vec3 p0 = mesh.Vertices[localToGlobal[pin0]];
        for (int i = 0; i < bndVerts.Count; i++)
        {
            double d = p0.DistanceSquaredTo(mesh.Vertices[localToGlobal[bndVerts[i]]]);
            if (d > bestD)
            {
                bestD = d;
                pin1 = bndVerts[i];
            }
        }

        if (pin0 == pin1 || bestD <= 1e-18)
        {
            return false;
        }

        // Map free vertices to compact unknown indices [0 .. nFree), with two
        // unknowns (u, v) per free vertex.
        int[] vToFree = new int[nv];
        int nFree = 0;
        for (int i = 0; i < nv; i++)
        {
            vToFree[i] = (i == pin0 || i == pin1) ? -1 : nFree++;
        }

        int dim = nFree * 2;
        if (dim == 0)
        {
            uvs[pin0] = (0.0, 0.0);
            uvs[pin1] = (1.0, 0.0);
            return true;
        }

        // Assemble sparse normal equations M * x = rhs where M = A^T A
        // (symmetric positive definite).
        var rowMaps = new Dictionary<int, double>[dim];
        for (int i = 0; i < dim; i++)
        {
            rowMaps[i] = new Dictionary<int, double>(12);
        }

        var rhs = new double[dim];

        void AccumulateRow(ReadOnlySpan<(int VarIdx, double Coeff)> entries, double bVal)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                int ri = entries[i].VarIdx;
                double ci = entries[i].Coeff;
                rhs[ri] += ci * bVal;
                var map = rowMaps[ri];
                for (int j = 0; j < entries.Length; j++)
                {
                    int rj = entries[j].VarIdx;
                    double prod = ci * entries[j].Coeff;
                    map[rj] = map.TryGetValue(rj, out double cur) ? cur + prod : prod;
                }
            }
        }

        Span<(int VarIdx, double Coeff)> rowRe = stackalloc (int, double)[6];
        Span<(int VarIdx, double Coeff)> rowIm = stackalloc (int, double)[6];
        Span<(int V, double Wx, double Wy)> verts = stackalloc (int, double, double)[3];

        for (int ti = 0; ti < tris.Count; ti++)
        {
            var (ia, ib, ic) = tris[ti];
            Vec3 va = mesh.Vertices[localToGlobal[ia]];
            Vec3 vb = mesh.Vertices[localToGlobal[ib]];
            Vec3 vc = mesh.Vertices[localToGlobal[ic]];

            Vec3 e1 = vb - va;
            Vec3 e2 = vc - va;
            double len1 = e1.Length;
            if (len1 <= 1e-12)
            {
                continue;
            }

            Vec3 xLoc = e1 / len1;
            Vec3 triN = e1.Cross(e2);
            double area2 = triN.Length;
            if (area2 <= 1e-14)
            {
                continue;
            }

            Vec3 yLoc = triN.Normalized().Cross(xLoc);

            // Local 2D triangle coordinates: (0,0), (x1,0), (x2,y2).
            double x1 = len1;
            double x2 = e2.Dot(xLoc);
            double y2 = e2.Dot(yLoc);
            double invSqrtArea = 1.0 / System.Math.Sqrt(0.5 * area2);

            // Complex LSCM coefficients W_k = (dx_k, dy_k) / sqrt(area).
            double w0x = (x2 - x1) * invSqrtArea, w0y = y2 * invSqrtArea;
            double w1x = -x2 * invSqrtArea, w1y = -y2 * invSqrtArea;
            double w2x = x1 * invSqrtArea, w2y = 0.0;

            verts[0] = (ia, w0x, w0y);
            verts[1] = (ib, w1x, w1y);
            verts[2] = (ic, w2x, w2y);

            // Real part: sum(wx*u - wy*v) = 0; Imag part: sum(wy*u + wx*v) = 0.
            int lenRe = 0, lenIm = 0;
            double bRe = 0.0, bIm = 0.0;

            for (int k = 0; k < 3; k++)
            {
                int vid = verts[k].V;
                double wx = verts[k].Wx;
                double wy = verts[k].Wy;
                int freeIdx = vToFree[vid];

                if (freeIdx >= 0)
                {
                    int uVar = 2 * freeIdx;
                    int vVar = uVar + 1;
                    rowRe[lenRe++] = (uVar, wx);
                    rowRe[lenRe++] = (vVar, -wy);
                    rowIm[lenIm++] = (uVar, wy);
                    rowIm[lenIm++] = (vVar, wx);
                }
                else
                {
                    double pu = vid == pin1 ? 1.0 : 0.0;
                    double pv = 0.0;
                    bRe -= (wx * pu) - (wy * pv);
                    bIm -= (wy * pu) + (wx * pv);
                }
            }

            AccumulateRow(rowRe[..lenRe], bRe);
            AccumulateRow(rowIm[..lenIm], bIm);
        }

        // Convert to flat CSR format for cache-friendly Jacobi-PCG.
        int nnz = 0;
        for (int i = 0; i < dim; i++)
        {
            nnz += rowMaps[i].Count;
        }

        int[] csrOffsets = new int[dim + 1];
        int[] csrCols = new int[nnz];
        double[] csrVals = new double[nnz];
        double[] invDiag = new double[dim];

        int write = 0;
        var rowScratch = new List<(int Col, double Val)>(16);
        for (int i = 0; i < dim; i++)
        {
            csrOffsets[i] = write;
            rowScratch.Clear();
            foreach (var kvp in rowMaps[i])
            {
                rowScratch.Add((kvp.Key, kvp.Value));
            }

            rowScratch.Sort(static (a, b) => a.Col.CompareTo(b.Col));

            double diag = 0.0;
            for (int k = 0; k < rowScratch.Count; k++)
            {
                csrCols[write] = rowScratch[k].Col;
                csrVals[write] = rowScratch[k].Val;
                if (rowScratch[k].Col == i)
                {
                    diag = rowScratch[k].Val;
                }

                write++;
            }

            invDiag[i] = System.Math.Abs(diag) > 1e-14 ? 1.0 / diag : 1.0;
        }

        csrOffsets[dim] = write;

        // Solve M * x = rhs via Jacobi-Preconditioned Conjugate Gradient.
        var x = new double[dim];
        var r = new double[dim];
        var z = new double[dim];
        var p = new double[dim];
        var ap = new double[dim];

        Array.Copy(rhs, r, dim);
        double rzOld = 0.0;
        double rhsNormSq = 0.0;
        for (int i = 0; i < dim; i++)
        {
            rhsNormSq += rhs[i] * rhs[i];
            z[i] = invDiag[i] * r[i];
            p[i] = z[i];
            rzOld += r[i] * z[i];
        }

        double tolSq = System.Math.Max(rhsNormSq * 1e-12, 1e-20);
        int maxIters = System.Math.Clamp(dim * 2, 64, 512);

        for (int iter = 0; iter < maxIters; iter++)
        {
            if (rzOld <= 1e-24)
            {
                break;
            }

            double pAp = 0.0;
            for (int i = 0; i < dim; i++)
            {
                double sum = 0.0;
                int start = csrOffsets[i];
                int end = csrOffsets[i + 1];
                for (int k = start; k < end; k++)
                {
                    sum += csrVals[k] * p[csrCols[k]];
                }

                ap[i] = sum;
                pAp += p[i] * sum;
            }

            if (pAp <= 1e-24)
            {
                break;
            }

            double alpha = rzOld / pAp;

            double rNormSq = 0.0;
            double rzNew = 0.0;
            for (int i = 0; i < dim; i++)
            {
                x[i] += alpha * p[i];
                r[i] -= alpha * ap[i];
                rNormSq += r[i] * r[i];
                z[i] = invDiag[i] * r[i];
                rzNew += r[i] * z[i];
            }

            if (rNormSq <= tolSq)
            {
                break;
            }

            double beta = rzNew / rzOld;
            for (int i = 0; i < dim; i++)
            {
                p[i] = z[i] + (beta * p[i]);
            }

            rzOld = rzNew;
        }

        for (int i = 0; i < nv; i++)
        {
            int fi = vToFree[i];
            if (fi >= 0)
            {
                double u = x[2 * fi];
                double v = x[(2 * fi) + 1];
                if (!double.IsFinite(u) || !double.IsFinite(v))
                {
                    return false;
                }

                uvs[i] = (u, v);
            }
            else
            {
                uvs[i] = i == pin1 ? (1.0, 0.0) : (0.0, 0.0);
            }
        }

        return true;
    }

    /// <summary>
    /// Computes the exact 2D convex hull (Andrew's monotone chain) and rotates the
    /// chart to its minimum-area oriented bounding box via rotating calipers,
    /// translating the min corner to (0, 0).
    /// </summary>
    private static void AlignChartRotatingCalipers(Chart ch)
    {
        var uvs = ch.Uvs;
        if (uvs.Length == 0)
        {
            ch.W = 0.0;
            ch.H = 0.0;
            return;
        }

        var hull = ComputeConvexHull2D(uvs);
        double bestArea = double.PositiveInfinity;
        double bestCos = 1.0, bestSin = 0.0;
        double bestMinU = 0.0, bestMinV = 0.0, bestW = 0.0, bestH = 0.0;

        int edgeCount = hull.Length >= 2 ? hull.Length : 1;
        for (int i = 0; i < edgeCount; i++)
        {
            double cs = 1.0, sn = 0.0;
            if (hull.Length >= 2)
            {
                var a = hull[i];
                var b = hull[(i + 1) % hull.Length];
                double dx = b.U - a.U;
                double dy = b.V - a.V;
                double len = MeshBuilderHelpers.Hypot(dx, dy);
                if (len <= 1e-12)
                {
                    continue;
                }

                cs = dx / len;
                sn = -dy / len;
            }

            double minU = double.PositiveInfinity, maxU = double.NegativeInfinity;
            double minV = double.PositiveInfinity, maxV = double.NegativeInfinity;
            for (int k = 0; k < hull.Length; k++)
            {
                double ru = (hull[k].U * cs) - (hull[k].V * sn);
                double rv = (hull[k].U * sn) + (hull[k].V * cs);
                if (ru < minU)
                {
                    minU = ru;
                }

                if (ru > maxU)
                {
                    maxU = ru;
                }

                if (rv < minV)
                {
                    minV = rv;
                }

                if (rv > maxV)
                {
                    maxV = rv;
                }
            }

            double w = maxU - minU;
            double h = maxV - minV;
            double area = w * h;
            if (area < bestArea)
            {
                bestArea = area;
                bestCos = cs;
                bestSin = sn;
                bestMinU = minU;
                bestMinV = minV;
                bestW = w;
                bestH = h;
            }
        }

        for (int i = 0; i < uvs.Length; i++)
        {
            double ru = ((uvs[i].U * bestCos) - (uvs[i].V * bestSin)) - bestMinU;
            double rv = ((uvs[i].U * bestSin) + (uvs[i].V * bestCos)) - bestMinV;
            uvs[i] = (ru, rv);
        }

        ch.W = System.Math.Max(bestW, 1e-6);
        ch.H = System.Math.Max(bestH, 1e-6);
    }

    private static (double U, double V)[] ComputeConvexHull2D(ReadOnlySpan<(double U, double V)> pts)
    {
        if (pts.Length <= 2)
        {
            return pts.ToArray();
        }

        var sorted = pts.ToArray();
        Array.Sort(sorted, static (a, b) =>
        {
            int c = a.U.CompareTo(b.U);
            return c != 0 ? c : a.V.CompareTo(b.V);
        });

        var hull = new (double U, double V)[sorted.Length * 2];
        int k = 0;

        static double Cross((double U, double V) o, (double U, double V) a, (double U, double V) b) =>
            ((a.U - o.U) * (b.V - o.V)) - ((a.V - o.V) * (b.U - o.U));

        for (int i = 0; i < sorted.Length; i++)
        {
            while (k >= 2 && Cross(hull[k - 2], hull[k - 1], sorted[i]) <= 0.0)
            {
                k--;
            }

            hull[k++] = sorted[i];
        }

        int lower = k + 1;
        for (int i = sorted.Length - 2; i >= 0; i--)
        {
            while (k >= lower && Cross(hull[k - 2], hull[k - 1], sorted[i]) <= 0.0)
            {
                k--;
            }

            hull[k++] = sorted[i];
        }

        return hull[..(k - 1)];
    }

    private static List<Chart> RefineConcaveCharts(
        PolyMesh mesh,
        List<Chart> input,
        Vec3[] faceN,
        double[] faceA,
        List<int>[] faceNbrs,
        double totalArea,
        UvPolicy policy)
    {
        var output = new List<Chart>(input.Count);
        var stack = new Stack<(Chart Ch, int Depth)>();
        for (int i = input.Count - 1; i >= 0; i--)
        {
            stack.Push((input[i], 0));
        }

        var fracs = UvPolicy.SplitFractions;
        Span<float> cutFeats = stackalloc float[UvSplitPreRanker.SplitFeatureDim];

        while (stack.Count > 0)
        {
            var (ch, depth) = stack.Pop();
            double bbArea = ch.W * ch.H;
            double fill = bbArea > 1e-12 ? ch.Area3D / bbArea : 1.0;
            double waste = System.Math.Max(0.0, bbArea - ch.Area3D);

            if (depth >= policy.SplitMaxDepth ||
                ch.Faces.Length < policy.SplitMinFaces * 2 ||
                fill >= policy.SplitFillThresh ||
                waste < totalArea * policy.WasteFrac ||
                output.Count + stack.Count >= 256)
            {
                output.Add(ch);
                continue;
            }

            // Rank 28 candidate cuts (4 axes x 7 fractions) using UvSplitPreRanker.
            var cands = new List<(int Axis, double CutVal, int Score)>(28);

            for (int axis = 0; axis < 4; axis++)
            {
                var (dx, dy, px, py) = CutAxes[axis];
                double minP = double.PositiveInfinity, maxP = double.NegativeInfinity;
                var proj = new double[ch.Faces.Length];
                var perp = new double[ch.Faces.Length];

                for (int lfi = 0; lfi < ch.Faces.Length; lfi++)
                {
                    int[] lv = ch.FaceLocalVerts[lfi];
                    double su = 0, sv = 0;
                    for (int k = 0; k < lv.Length; k++)
                    {
                        su += ch.Uvs[lv[k]].U;
                        sv += ch.Uvs[lv[k]].V;
                    }

                    double invK = 1.0 / System.Math.Max(1, lv.Length);
                    double cu = su * invK, cv = sv * invK;
                    double pVal = (cu * dx) + (cv * dy);
                    proj[lfi] = pVal;
                    perp[lfi] = (cu * px) + (cv * py);
                    if (pVal < minP)
                    {
                        minP = pVal;
                    }

                    if (pVal > maxP)
                    {
                        maxP = pVal;
                    }
                }

                double span = maxP - minP;
                if (span <= 1e-9)
                {
                    continue;
                }

                for (int fi = 0; fi < fracs.Length; fi++)
                {
                    double cutVal = minP + (span * fracs[fi]);
                    int cntA = 0, cntB = 0;
                    double areaA = 0, areaB = 0;
                    double minPA = double.PositiveInfinity, maxPA = double.NegativeInfinity;
                    double minPB = double.PositiveInfinity, maxPB = double.NegativeInfinity;
                    double minQA = double.PositiveInfinity, maxQA = double.NegativeInfinity;
                    double minQB = double.PositiveInfinity, maxQB = double.NegativeInfinity;

                    for (int lfi = 0; lfi < ch.Faces.Length; lfi++)
                    {
                        double a = faceA[ch.Faces[lfi]];
                        if (proj[lfi] <= cutVal)
                        {
                            cntA++;
                            areaA += a;
                            if (proj[lfi] < minPA)
                            {
                                minPA = proj[lfi];
                            }

                            if (proj[lfi] > maxPA)
                            {
                                maxPA = proj[lfi];
                            }

                            if (perp[lfi] < minQA)
                            {
                                minQA = perp[lfi];
                            }

                            if (perp[lfi] > maxQA)
                            {
                                maxQA = perp[lfi];
                            }
                        }
                        else
                        {
                            cntB++;
                            areaB += a;
                            if (proj[lfi] < minPB)
                            {
                                minPB = proj[lfi];
                            }

                            if (proj[lfi] > maxPB)
                            {
                                maxPB = proj[lfi];
                            }

                            if (perp[lfi] < minQB)
                            {
                                minQB = perp[lfi];
                            }

                            if (perp[lfi] > maxQB)
                            {
                                maxQB = perp[lfi];
                            }
                        }
                    }

                    if (cntA < policy.SplitMinFaces || cntB < policy.SplitMinFaces)
                    {
                        continue;
                    }

                    double bbA = System.Math.Max(maxPA - minPA, 1e-6) * System.Math.Max(maxQA - minQA, 1e-6);
                    double bbB = System.Math.Max(maxPB - minPB, 1e-6) * System.Math.Max(maxQB - minQB, 1e-6);
                    double estGain = (bbArea - (bbA + bbB)) / System.Math.Max(bbArea, 1e-12);

                    cutFeats.Clear();
                    cutFeats[0] = (float)fracs[fi];
                    cutFeats[1] = (float)(axis / 3.0);
                    cutFeats[4] = (float)(areaA / System.Math.Max(ch.Area3D, 1e-12));
                    cutFeats[8] = (float)System.Math.Clamp(estGain, -1.0, 1.0);
                    cutFeats[12] = (float)System.Math.Clamp(
                        System.Math.Min(maxQA - minQA, maxQB - minQB) / System.Math.Max(ch.W, ch.H),
                        0.0,
                        1.0);
                    cutFeats[14] = (float)fill;

                    cands.Add((axis, cutVal, UvSplitPreRanker.ScoreSplitCut(cutFeats)));
                }
            }

            cands.Sort(static (a, b) => b.Score.CompareTo(a.Score));

            // Evaluate the top-3 pre-ranked cuts with exact LSCM + rotating calipers.
            List<Chart>? bestChildren = null;
            double bestChildBb = bbArea * policy.SplitGainRatio;
            int evalLimit = System.Math.Min(3, cands.Count);

            for (int ci = 0; ci < evalLimit; ci++)
            {
                var (axis, cutVal, _) = cands[ci];
                var (dx, dy, _, _) = CutAxes[axis];
                var facesA = new List<int>(ch.Faces.Length / 2);
                var facesB = new List<int>(ch.Faces.Length / 2);

                for (int lfi = 0; lfi < ch.Faces.Length; lfi++)
                {
                    int[] lv = ch.FaceLocalVerts[lfi];
                    double su = 0, sv = 0;
                    for (int k = 0; k < lv.Length; k++)
                    {
                        su += ch.Uvs[lv[k]].U;
                        sv += ch.Uvs[lv[k]].V;
                    }

                    double proj = ((su * dx) + (sv * dy)) / System.Math.Max(1, lv.Length);
                    if (proj <= cutVal)
                    {
                        facesA.Add(ch.Faces[lfi]);
                    }
                    else
                    {
                        facesB.Add(ch.Faces[lfi]);
                    }
                }

                if (facesA.Count == 0 || facesB.Count == 0)
                {
                    continue;
                }

                var children = new List<Chart>();
                double sumBb = 0.0;
                bool ok = true;

                foreach (int[] comp in SplitConnectedComponents(facesA, faceNbrs))
                {
                    Chart c = SolveChartLscm(mesh, comp, faceN, faceA);
                    AlignChartRotatingCalipers(c);
                    if (c.BadTris > ch.BadTris)
                    {
                        ok = false;
                        break;
                    }

                    sumBb += c.W * c.H;
                    children.Add(c);
                }

                if (ok)
                {
                    foreach (int[] comp in SplitConnectedComponents(facesB, faceNbrs))
                    {
                        Chart c = SolveChartLscm(mesh, comp, faceN, faceA);
                        AlignChartRotatingCalipers(c);
                        if (c.BadTris > ch.BadTris)
                        {
                            ok = false;
                            break;
                        }

                        sumBb += c.W * c.H;
                        children.Add(c);
                    }
                }

                if (ok && sumBb < bestChildBb)
                {
                    bestChildBb = sumBb;
                    bestChildren = children;
                }
            }

            if (bestChildren is not null)
            {
                for (int i = bestChildren.Count - 1; i >= 0; i--)
                {
                    stack.Push((bestChildren[i], depth + 1));
                }
            }
            else
            {
                output.Add(ch);
            }
        }

        return output;
    }

    private static List<Chart> RefineElongatedStrips(
        PolyMesh mesh,
        List<Chart> input,
        Vec3[] faceN,
        double[] faceA,
        List<int>[] faceNbrs,
        double totalArea,
        UvPolicy policy)
    {
        double targetMaxSide = System.Math.Sqrt(System.Math.Max(totalArea, 1e-12)) * policy.TargetMaxSideMult;
        var output = new List<Chart>(input.Count);
        var stack = new Stack<(Chart Ch, int Depth)>();
        for (int i = input.Count - 1; i >= 0; i--)
        {
            stack.Push((input[i], 0));
        }

        while (stack.Count > 0)
        {
            var (ch, depth) = stack.Pop();
            double longest = System.Math.Max(ch.W, ch.H);

            if (depth >= policy.StripMaxDepth ||
                longest <= targetMaxSide ||
                ch.Faces.Length < 4 ||
                output.Count + stack.Count >= 256)
            {
                output.Add(ch);
                continue;
            }

            bool splitOnU = ch.W >= ch.H;
            double mid = (splitOnU ? ch.W : ch.H) * 0.5;
            var facesA = new List<int>(ch.Faces.Length / 2);
            var facesB = new List<int>(ch.Faces.Length / 2);

            for (int lfi = 0; lfi < ch.Faces.Length; lfi++)
            {
                int[] lv = ch.FaceLocalVerts[lfi];
                double sum = 0.0;
                for (int k = 0; k < lv.Length; k++)
                {
                    sum += splitOnU ? ch.Uvs[lv[k]].U : ch.Uvs[lv[k]].V;
                }

                if ((sum / lv.Length) <= mid)
                {
                    facesA.Add(ch.Faces[lfi]);
                }
                else
                {
                    facesB.Add(ch.Faces[lfi]);
                }
            }

            if (facesA.Count < 2 || facesB.Count < 2)
            {
                output.Add(ch);
                continue;
            }

            var children = new List<Chart>();
            double worstSide = 0.0;
            bool ok = true;

            foreach (var group in new[] { facesA, facesB })
            {
                foreach (int[] comp in SplitConnectedComponents(group, faceNbrs))
                {
                    Chart c = SolveChartLscm(mesh, comp, faceN, faceA);
                    AlignChartRotatingCalipers(c);
                    if (c.BadTris > ch.BadTris)
                    {
                        ok = false;
                        break;
                    }

                    worstSide = System.Math.Max(worstSide, System.Math.Max(c.W, c.H));
                    children.Add(c);
                }

                if (!ok)
                {
                    break;
                }
            }

            if (ok && worstSide < longest * policy.StripGainRatio)
            {
                for (int i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push((children[i], depth + 1));
                }
            }
            else
            {
                output.Add(ch);
            }
        }

        return output;
    }

    private static (double U, double V, bool Rotated)[] PackChartsMaxRects(
        List<Chart> charts,
        double marginFrac,
        UvPolicy policy,
        out double atlasSide)
    {
        int n = charts.Count;
        var sizes = new (double W, double H)[n];
        double sumArea = 0.0;
        double maxSide = 0.0;
        double totalW = 0.0;

        for (int i = 0; i < n; i++)
        {
            sizes[i] = (charts[i].W, charts[i].H);
            sumArea += charts[i].W * charts[i].H;
            maxSide = System.Math.Max(maxSide, System.Math.Max(charts[i].W, charts[i].H));
            totalW += System.Math.Max(charts[i].W, charts[i].H);
        }

        // Fast upper/lower bounds on the square atlas side.
        double lo = System.Math.Max(System.Math.Sqrt(sumArea), maxSide);
        double hi = System.Math.Max(lo * 1.6, (totalW * 0.55) + maxSide);

        // Expand hi until packing succeeds (guaranteed termination even for >400 charts).
        (double U, double V, bool Rotated)[]? bestPlacements = null;
        for (int expand = 0; expand < 16; expand++)
        {
            double pad = hi * marginFrac;
            if (TryPackMaxRects(sizes, hi, pad, policy, out bestPlacements))
            {
                break;
            }

            lo = hi;
            hi *= 1.5;
        }

        if (bestPlacements is null)
        {
            // Guaranteed row-shelf fallback.
            atlasSide = hi;
            bestPlacements = ShelfFallback(sizes, hi * marginFrac, out atlasSide);
            return bestPlacements;
        }

        // Binary search the tightest square side in 12 iterations.
        double bestSide = hi;
        for (int iter = 0; iter < 12; iter++)
        {
            double mid = 0.5 * (lo + hi);
            double pad = mid * marginFrac;
            if (TryPackMaxRects(sizes, mid, pad, policy, out var cand))
            {
                bestSide = mid;
                bestPlacements = cand;
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        atlasSide = bestSide;
        return bestPlacements;
    }

    private readonly record struct Rect2D(double X, double Y, double W, double H);

    private static bool TryPackMaxRects(
        (double W, double H)[] sizes,
        double bin,
        double pad,
        UvPolicy policy,
        out (double U, double V, bool Rotated)[] placements)
    {
        int n = sizes.Length;
        placements = new (double, double, bool)[n];

        // Build deterministic sort orders (0=maxSide, 1=area, 2=perimeter).
        int[] order = new int[n];
        for (int i = 0; i < n; i++)
        {
            order[i] = i;
        }

        int[] sortSequence = policy.PrimarySort switch
        {
            1 => [1, 0, 2],
            2 => [2, 0, 1],
            _ => [0, 1, 2]
        };

        // For very large chart counts (>128), use a single fast BSSF pass to
        // guarantee sub-millisecond termination.
        int[] heurs = n > 128
            ? [0]
            : policy.PrimaryHeuristic switch
            {
                1 => [1, 0, 2],
                2 => [2, 0, 1],
                _ => [0, 1, 2]
            };

        foreach (int sKind in sortSequence)
        {
            Array.Sort(order, (a, b) =>
            {
                double ka = sKind switch
                {
                    1 => sizes[a].W * sizes[a].H,
                    2 => sizes[a].W + sizes[a].H,
                    _ => System.Math.Max(sizes[a].W, sizes[a].H)
                };
                double kb = sKind switch
                {
                    1 => sizes[b].W * sizes[b].H,
                    2 => sizes[b].W + sizes[b].H,
                    _ => System.Math.Max(sizes[b].W, sizes[b].H)
                };
                int cmp = kb.CompareTo(ka);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });

            foreach (int hKind in heurs)
            {
                if (RunMaxRectsSingle(sizes, order, bin, pad, hKind, placements))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool RunMaxRectsSingle(
        (double W, double H)[] sizes,
        int[] order,
        double bin,
        double pad,
        int heuristic,
        (double U, double V, bool Rotated)[] outPlacements)
    {
        var freeRects = new List<Rect2D>(64) { new(0.0, 0.0, bin, bin) };

        for (int oi = 0; oi < order.Length; oi++)
        {
            int idx = order[oi];
            double rw = sizes[idx].W + pad;
            double rh = sizes[idx].H + pad;

            double bestScore1 = double.PositiveInfinity;
            double bestScore2 = double.PositiveInfinity;
            Rect2D bestNode = default;
            bool bestRot = false;
            bool found = false;

            for (int fi = 0; fi < freeRects.Count; fi++)
            {
                Rect2D fr = freeRects[fi];

                // Unrotated.
                if (rw <= fr.W + 1e-12 && rh <= fr.H + 1e-12)
                {
                    (double s1, double s2) = ScoreFreeRect(fr, rw, rh, heuristic);
                    if (s1 < bestScore1 || (s1 == bestScore1 && s2 < bestScore2))
                    {
                        bestScore1 = s1;
                        bestScore2 = s2;
                        bestNode = new(fr.X, fr.Y, rw, rh);
                        bestRot = false;
                        found = true;
                    }
                }

                // Rotated 90 degrees.
                if (rh <= fr.W + 1e-12 && rw <= fr.H + 1e-12)
                {
                    (double s1, double s2) = ScoreFreeRect(fr, rh, rw, heuristic);
                    if (s1 < bestScore1 || (s1 == bestScore1 && s2 < bestScore2))
                    {
                        bestScore1 = s1;
                        bestScore2 = s2;
                        bestNode = new(fr.X, fr.Y, rh, rw);
                        bestRot = true;
                        found = true;
                    }
                }
            }

            if (!found)
            {
                return false;
            }

            outPlacements[idx] = (bestNode.X + (pad * 0.5), bestNode.Y + (pad * 0.5), bestRot);

            // Split overlapping free rectangles.
            int countBefore = freeRects.Count;
            for (int fi = countBefore - 1; fi >= 0; fi--)
            {
                Rect2D fr = freeRects[fi];
                if (bestNode.X >= fr.X + fr.W - 1e-12 || bestNode.X + bestNode.W <= fr.X + 1e-12 ||
                    bestNode.Y >= fr.Y + fr.H - 1e-12 || bestNode.Y + bestNode.H <= fr.Y + 1e-12)
                {
                    continue;
                }

                freeRects.RemoveAt(fi);

                if (bestNode.Y > fr.Y + 1e-12)
                {
                    freeRects.Add(new(fr.X, fr.Y, fr.W, bestNode.Y - fr.Y));
                }

                if (bestNode.Y + bestNode.H < fr.Y + fr.H - 1e-12)
                {
                    freeRects.Add(new(fr.X, bestNode.Y + bestNode.H, fr.W, (fr.Y + fr.H) - (bestNode.Y + bestNode.H)));
                }

                if (bestNode.X > fr.X + 1e-12)
                {
                    freeRects.Add(new(fr.X, fr.Y, bestNode.X - fr.X, fr.H));
                }

                if (bestNode.X + bestNode.W < fr.X + fr.W - 1e-12)
                {
                    freeRects.Add(new(bestNode.X + bestNode.W, fr.Y, (fr.X + fr.W) - (bestNode.X + bestNode.W), fr.H));
                }
            }

            // Prune contained free rectangles (bounded for large meshes).
            if (freeRects.Count > 1)
            {
                PruneContainedRects(freeRects);
            }
        }

        return true;
    }

    private static (double S1, double S2) ScoreFreeRect(Rect2D fr, double w, double h, int heuristic)
    {
        double remX = System.Math.Abs(fr.W - w);
        double remY = System.Math.Abs(fr.H - h);
        return heuristic switch
        {
            // BLSF (Best Long Side Fit).
            1 => (System.Math.Max(remX, remY), System.Math.Min(remX, remY)),
            // BAF (Best Area Fit).
            2 => ((fr.W * fr.H) - (w * h), System.Math.Min(remX, remY)),
            // BSSF (Best Short Side Fit).
            _ => (System.Math.Min(remX, remY), System.Math.Max(remX, remY))
        };
    }

    private static void PruneContainedRects(List<Rect2D> rects)
    {
        for (int i = 0; i < rects.Count; i++)
        {
            Rect2D a = rects[i];
            for (int j = i + 1; j < rects.Count; j++)
            {
                Rect2D b = rects[j];
                if (IsContained(a, b))
                {
                    rects.RemoveAt(i);
                    i--;
                    break;
                }

                if (IsContained(b, a))
                {
                    rects.RemoveAt(j);
                    j--;
                }
            }
        }
    }

    private static bool IsContained(Rect2D inner, Rect2D outer) =>
        inner.X >= outer.X - 1e-12 &&
        inner.Y >= outer.Y - 1e-12 &&
        inner.X + inner.W <= outer.X + outer.W + 1e-12 &&
        inner.Y + inner.H <= outer.Y + outer.H + 1e-12;

    private static (double U, double V, bool Rotated)[] ShelfFallback(
        (double W, double H)[] sizes,
        double pad,
        out double side)
    {
        int n = sizes.Length;
        double totalArea = 0.0;
        for (int i = 0; i < n; i++)
        {
            totalArea += (sizes[i].W + pad) * (sizes[i].H + pad);
        }

        double rowLimit = System.Math.Sqrt(totalArea) * 1.25;

        var placements = new (double, double, bool)[n];
        double x = 0.0, y = 0.0, rowH = 0.0, maxX = 0.0;
        for (int i = 0; i < n; i++)
        {
            double rw = sizes[i].W + pad;
            double rh = sizes[i].H + pad;
            if (x > 0.0 && x + rw > rowLimit)
            {
                x = 0.0;
                y += rowH;
                rowH = 0.0;
            }

            placements[i] = (x + (pad * 0.5), y + (pad * 0.5), false);
            x += rw;
            if (x > maxX)
            {
                maxX = x;
            }

            if (rh > rowH)
            {
                rowH = rh;
            }
        }

        side = System.Math.Max(maxX, y + rowH);
        return placements;
    }

    private static int CountBadUvTris(
        PolyMesh mesh,
        int[] faces,
        int[][] faceLocalVerts,
        (double U, double V)[] uvs,
        double area3D)
    {
        int bad = 0;
        for (int lfi = 0; lfi < faces.Length; lfi++)
        {
            var fv = mesh.Faces[faces[lfi]].VertexIndices;
            int[] lv = faceLocalVerts[lfi];
            for (int k = 1; k < lv.Length - 1; k++)
            {
                double a3 = 0.5 * (mesh.Vertices[fv[k]] - mesh.Vertices[fv[0]])
                    .Cross(mesh.Vertices[fv[k + 1]] - mesh.Vertices[fv[0]]).Length;
                var ua = uvs[lv[0]];
                var ub = uvs[lv[k]];
                var uc = uvs[lv[k + 1]];
                double sa = 0.5 * (((ub.U - ua.U) * (uc.V - ua.V)) - ((uc.U - ua.U) * (ub.V - ua.V)));
                if (a3 > 1e-12 && (!double.IsFinite(sa) || sa <= 1e-6 * a3))
                {
                    bad++;
                }
            }
        }

        return bad;
    }

    private static double DistSq2D((double U, double V) a, (double U, double V) b)
    {
        double du = a.U - b.U;
        double dv = a.V - b.V;
        return (du * du) + (dv * dv);
    }
}
