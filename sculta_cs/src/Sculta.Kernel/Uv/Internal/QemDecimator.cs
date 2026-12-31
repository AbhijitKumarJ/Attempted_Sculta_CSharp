using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Operations.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Uv.Internal;

/// <summary>
/// Garland-Heckbert quadric-error decimation with exact Cramer optimal
/// placement, the Edelsbrunner link condition, a tetrahedron guard, and
/// triangle normal-flip rejection.
/// </summary>
internal static class QemDecimator
{
    private struct Quadric
    {
        public double A00, A01, A02, A03;
        public double A11, A12, A13;
        public double A22, A23;
        public double A33;

        public void AddPlane(Vec3 n, double d, double weight = 1.0)
        {
            double a = n.X, b = n.Y, c = n.Z;
            A00 += weight * a * a;
            A01 += weight * a * b;
            A02 += weight * a * c;
            A03 += weight * a * d;
            A11 += weight * b * b;
            A12 += weight * b * c;
            A13 += weight * b * d;
            A22 += weight * c * c;
            A23 += weight * c * d;
            A33 += weight * d * d;
        }

        public static Quadric operator +(Quadric q1, Quadric q2) => new()
        {
            A00 = q1.A00 + q2.A00,
            A01 = q1.A01 + q2.A01,
            A02 = q1.A02 + q2.A02,
            A03 = q1.A03 + q2.A03,
            A11 = q1.A11 + q2.A11,
            A12 = q1.A12 + q2.A12,
            A13 = q1.A13 + q2.A13,
            A22 = q1.A22 + q2.A22,
            A23 = q1.A23 + q2.A23,
            A33 = q1.A33 + q2.A33
        };

        public readonly double Evaluate(Vec3 p)
        {
            double x = p.X, y = p.Y, z = p.Z;
            double v =
                (A00 * x * x) + (2.0 * A01 * x * y) + (2.0 * A02 * x * z) + (2.0 * A03 * x) +
                (A11 * y * y) + (2.0 * A12 * y * z) + (2.0 * A13 * y) +
                (A22 * z * z) + (2.0 * A23 * z) +
                A33;
            return System.Math.Max(0.0, v);
        }

        public readonly bool TrySolveOptimal(out Vec3 pos)
        {
            // Symmetric 3x3 Cramer solve for A * p = -b.
            double det =
                (A00 * ((A11 * A22) - (A12 * A12))) -
                (A01 * ((A01 * A22) - (A12 * A02))) +
                (A02 * ((A01 * A12) - (A11 * A02)));

            if (!double.IsFinite(det) || System.Math.Abs(det) <= 1e-12)
            {
                pos = default;
                return false;
            }

            double invDet = 1.0 / det;
            double bx = -A03, by = -A13, bz = -A23;

            double dx =
                (bx * ((A11 * A22) - (A12 * A12))) -
                (A01 * ((by * A22) - (A12 * bz))) +
                (A02 * ((by * A12) - (A11 * bz)));

            double dy =
                (A00 * ((by * A22) - (A12 * bz))) -
                (bx * ((A01 * A22) - (A12 * A02))) +
                (A02 * ((A01 * bz) - (by * A02)));

            double dz =
                (A00 * ((A11 * bz) - (by * A12))) -
                (A01 * ((A01 * bz) - (by * A02))) +
                (bx * ((A01 * A12) - (A11 * A02)));

            pos = new Vec3(dx * invDet, dy * invDet, dz * invDet);
            return pos.IsFinite;
        }
    }

    private struct TriSlot
    {
        public int V0, V1, V2;
        public ushort MaterialId;
        public ImmutableArray<string> Tags;
        public bool Alive;
    }

    private readonly record struct CollapseCandidate(int U, int V, int VersionU, int VersionV, Vec3 Pos);

    public static PolyMesh Decimate(PolyMesh mesh, double targetRatio, int? targetFaces, uint opId)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("decimate: empty mesh.");
        }

        // Triangulate into a working triangle soup preserving materials and tags.
        int nv = mesh.Vertices.Length;
        var verts = new Vec3[nv];
        for (int i = 0; i < nv; i++)
        {
            verts[i] = mesh.Vertices[i];
        }

        var tris = new List<TriSlot>(mesh.Faces.Length * 2);
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            var fv = f.VertexIndices;
            if (fv.Length < 3)
            {
                continue;
            }

            for (int k = 1; k < fv.Length - 1; k++)
            {
                int a = fv[0], b = fv[k], c = fv[k + 1];
                if (a != b && b != c && c != a)
                {
                    tris.Add(new TriSlot { V0 = a, V1 = b, V2 = c, MaterialId = f.MaterialId, Tags = f.Tags, Alive = true });
                }
            }
        }

        int aliveFaces = tris.Count;
        int goalFaces = targetFaces.HasValue
            ? System.Math.Max(4, targetFaces.Value)
            : System.Math.Max(4, (int)System.Math.Round(aliveFaces * System.Math.Clamp(targetRatio, 0.05, 1.0)));

        if (aliveFaces <= goalFaces)
        {
            return mesh;
        }

        // Per-vertex incident triangle lists and error quadrics.
        var vTris = new List<int>[nv];
        var quadrics = new Quadric[nv];
        var vVersion = new int[nv];
        var vAlive = new bool[nv];
        Array.Fill(vAlive, true);

        for (int i = 0; i < nv; i++)
        {
            vTris[i] = new List<int>(8);
        }

        for (int ti = 0; ti < tris.Count; ti++)
        {
            var t = tris[ti];
            vTris[t.V0].Add(ti);
            vTris[t.V1].Add(ti);
            vTris[t.V2].Add(ti);

            Vec3 n = (verts[t.V1] - verts[t.V0]).Cross(verts[t.V2] - verts[t.V0]);
            double area2 = n.Length;
            if (area2 > 1e-14)
            {
                Vec3 unitN = n / area2;
                double d = -unitN.Dot(verts[t.V0]);
                quadrics[t.V0].AddPlane(unitN, d, area2);
                quadrics[t.V1].AddPlane(unitN, d, area2);
                quadrics[t.V2].AddPlane(unitN, d, area2);
            }
        }

        // Seed the priority queue with all unique edges deterministically.
        var pq = new PriorityQueue<CollapseCandidate, double>(tris.Count * 2);
        var seenEdges = new HashSet<ulong>(tris.Count * 2, EdgeKeyComparer.Instance);

        void PushEdge(int a, int b)
        {
            if (a == b || !vAlive[a] || !vAlive[b])
            {
                return;
            }

            int u = a < b ? a : b;
            int v = a < b ? b : a;
            Quadric qSum = quadrics[u] + quadrics[v];
            (Vec3 bestPos, double cost) = ChooseOptimalPosition(qSum, verts[u], verts[v]);
            pq.Enqueue(new CollapseCandidate(u, v, vVersion[u], vVersion[v], bestPos), cost);
        }

        for (int ti = 0; ti < tris.Count; ti++)
        {
            var t = tris[ti];
            if (seenEdges.Add(EdgeKey.Undirected(t.V0, t.V1)))
            {
                PushEdge(t.V0, t.V1);
            }

            if (seenEdges.Add(EdgeKey.Undirected(t.V1, t.V2)))
            {
                PushEdge(t.V1, t.V2);
            }

            if (seenEdges.Add(EdgeKey.Undirected(t.V2, t.V0)))
            {
                PushEdge(t.V2, t.V0);
            }
        }

        var nbrU = new HashSet<int>(16);
        var nbrV = new HashSet<int>(16);
        var commonVerts = new List<int>(4);
        var sortedNbrs = new List<int>(16);

        while (aliveFaces > goalFaces && pq.Count > 0)
        {
            CollapseCandidate cand = pq.Dequeue();
            int u = cand.U;
            int v = cand.V;

            if (!vAlive[u] || !vAlive[v] ||
                vVersion[u] != cand.VersionU || vVersion[v] != cand.VersionV)
            {
                continue;
            }

            // Edelsbrunner link condition:
            // 1. Collect the 1-ring vertex neighbors of u and v.
            nbrU.Clear();
            nbrV.Clear();
            int sharedTris = 0;

            var uList = vTris[u];
            for (int i = 0; i < uList.Count; i++)
            {
                var t = tris[uList[i]];
                if (!t.Alive)
                {
                    continue;
                }

                if (t.V0 != u)
                {
                    nbrU.Add(t.V0);
                }

                if (t.V1 != u)
                {
                    nbrU.Add(t.V1);
                }

                if (t.V2 != u)
                {
                    nbrU.Add(t.V2);
                }

                if (t.V0 == v || t.V1 == v || t.V2 == v)
                {
                    sharedTris++;
                }
            }

            if (sharedTris != 2)
            {
                // An interior manifold edge must have exactly two shared faces.
                continue;
            }

            var vList = vTris[v];
            for (int i = 0; i < vList.Count; i++)
            {
                var t = tris[vList[i]];
                if (!t.Alive)
                {
                    continue;
                }

                if (t.V0 != v)
                {
                    nbrV.Add(t.V0);
                }

                if (t.V1 != v)
                {
                    nbrV.Add(t.V1);
                }

                if (t.V2 != v)
                {
                    nbrV.Add(t.V2);
                }
            }

            commonVerts.Clear();
            foreach (int w in nbrU)
            {
                if (nbrV.Contains(w))
                {
                    commonVerts.Add(w);
                }
            }

            commonVerts.Sort();

            // Exact 0-simplex link condition: |Lk(u) intersect Lk(v)| == 2.
            if (commonVerts.Count != 2)
            {
                continue;
            }

            // Exact 1-simplex link-condition guard (prevents collapsing a four-
            // triangle tetrahedron into two degenerate triangles): if the two
            // common vertices share an edge and form a closed four-vertex shell
            // with (u, v), reject.
            int w0 = commonVerts[0];
            int w1 = commonVerts[1];
            if (nbrU.Count == 3 && nbrV.Count == 3 && HasEdgeBetween(tris, vTris[w0], w0, w1))
            {
                continue;
            }

            // Normal-flip and degeneracy check across all surviving triangles
            // incident to u or v.
            if (WouldFlipOrInvert(tris, verts, uList, u, v, cand.Pos) ||
                WouldFlipOrInvert(tris, verts, vList, u, v, cand.Pos))
            {
                continue;
            }

            // Commit the collapse: merge v into u at cand.Pos.
            verts[u] = cand.Pos;
            quadrics[u] = quadrics[u] + quadrics[v];
            vAlive[v] = false;
            vVersion[u]++;

            for (int i = 0; i < vList.Count; i++)
            {
                int ti = vList[i];
                TriSlot t = tris[ti];
                if (!t.Alive)
                {
                    continue;
                }

                if (t.V0 == u || t.V1 == u || t.V2 == u)
                {
                    // Shared triangle collapses away.
                    t.Alive = false;
                    tris[ti] = t;
                    aliveFaces--;
                    continue;
                }

                if (t.V0 == v)
                {
                    t.V0 = u;
                }

                if (t.V1 == v)
                {
                    t.V1 = u;
                }

                if (t.V2 == v)
                {
                    t.V2 = u;
                }

                tris[ti] = t;
                uList.Add(ti);
            }

            // Prune dead slots from uList and re-enqueue updated incident edges.
            int write = 0;
            nbrU.Clear();
            for (int i = 0; i < uList.Count; i++)
            {
                int ti = uList[i];
                if (!tris[ti].Alive)
                {
                    continue;
                }

                uList[write++] = ti;
                var t = tris[ti];
                if (t.V0 != u)
                {
                    nbrU.Add(t.V0);
                }

                if (t.V1 != u)
                {
                    nbrU.Add(t.V1);
                }

                if (t.V2 != u)
                {
                    nbrU.Add(t.V2);
                }
            }

            if (write < uList.Count)
            {
                uList.RemoveRange(write, uList.Count - write);
            }

            // Sort before pushing so heap insertion order never depends on
            // HashSet enumeration order.
            sortedNbrs.Clear();
            foreach (int nb in nbrU)
            {
                sortedNbrs.Add(nb);
            }

            sortedNbrs.Sort();
            for (int i = 0; i < sortedNbrs.Count; i++)
            {
                PushEdge(u, sortedNbrs[i]);
            }
        }

        // Compact surviving vertices and triangles into an immutable PolyMesh.
        var builder = PolyMeshBuilder.FromTemplate(mesh);
        int[] remap = new int[nv];
        Array.Fill(remap, -1);

        ulong nextLineage = mesh.NextLineage;
        for (int ti = 0; ti < tris.Count; ti++)
        {
            var t = tris[ti];
            if (!t.Alive)
            {
                continue;
            }

            int Map(int idx)
            {
                int m = remap[idx];
                if (m < 0)
                {
                    m = builder.AddVertex(verts[idx]);
                    remap[idx] = m;
                }

                return m;
            }

            int a = Map(t.V0);
            int b = Map(t.V1);
            int c = Map(t.V2);
            if (a != b && b != c && c != a)
            {
                builder.AddRawFace(new Face([a, b, c], new LineageId(nextLineage++), opId, t.MaterialId, t.Tags));
            }
        }

        return MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
    }

    private static (Vec3 Pos, double Cost) ChooseOptimalPosition(Quadric q, Vec3 pu, Vec3 pv)
    {
        Vec3 mid = (pu + pv) * 0.5;
        Vec3 bestPos = mid;
        double bestCost = q.Evaluate(mid);

        double cu = q.Evaluate(pu);
        if (cu < bestCost)
        {
            bestCost = cu;
            bestPos = pu;
        }

        double cv = q.Evaluate(pv);
        if (cv < bestCost)
        {
            bestCost = cv;
            bestPos = pv;
        }

        if (q.TrySolveOptimal(out Vec3 opt))
        {
            // Guard against wild extrapolation far outside the collapsed edge's neighborhood.
            double edgeLen = System.Math.Max(pu.DistanceTo(pv), 1e-6);
            if (opt.DistanceTo(mid) <= edgeLen * 2.0)
            {
                double co = q.Evaluate(opt);
                if (co < bestCost)
                {
                    bestCost = co;
                    bestPos = opt;
                }
            }
        }

        return (bestPos, bestCost);
    }

    private static bool HasEdgeBetween(List<TriSlot> tris, List<int> triIndices, int a, int b)
    {
        for (int i = 0; i < triIndices.Count; i++)
        {
            var t = tris[triIndices[i]];
            if (!t.Alive)
            {
                continue;
            }

            bool hasA = t.V0 == a || t.V1 == a || t.V2 == a;
            bool hasB = t.V0 == b || t.V1 == b || t.V2 == b;
            if (hasA && hasB)
            {
                return true;
            }
        }

        return false;
    }

    private static bool WouldFlipOrInvert(
        List<TriSlot> tris,
        Vec3[] verts,
        List<int> incident,
        int u,
        int v,
        Vec3 newPos)
    {
        for (int i = 0; i < incident.Count; i++)
        {
            var t = tris[incident[i]];
            if (!t.Alive)
            {
                continue;
            }

            bool hasU = t.V0 == u || t.V1 == u || t.V2 == u;
            bool hasV = t.V0 == v || t.V1 == v || t.V2 == v;
            if (hasU && hasV)
            {
                continue; // Will be removed.
            }

            Vec3 oldA = verts[t.V0], oldB = verts[t.V1], oldC = verts[t.V2];
            Vec3 oldN = (oldB - oldA).Cross(oldC - oldA).Normalized();
            if (oldN.LengthSquared < 1e-12)
            {
                continue;
            }

            Vec3 newA = (t.V0 == u || t.V0 == v) ? newPos : oldA;
            Vec3 newB = (t.V1 == u || t.V1 == v) ? newPos : oldB;
            Vec3 newC = (t.V2 == u || t.V2 == v) ? newPos : oldC;

            Vec3 newCross = (newB - newA).Cross(newC - newA);
            double newLen = newCross.Length;
            if (newLen <= 1e-14)
            {
                return true;
            }

            Vec3 newN = newCross / newLen;
            if (oldN.Dot(newN) < 0.2)
            {
                return true;
            }
        }

        return false;
    }
}
