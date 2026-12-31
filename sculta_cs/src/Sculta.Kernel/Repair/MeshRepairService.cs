using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Topology;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Repair;

/// <summary>
/// Pure-C# topology-preserving 6-stage mesh healing and repair (upstream <c>repair.rs</c>):
/// 1. Sanitize non-finite/degenerate faces and deduplicate faces
/// 2. Adaptive spatial-hash vertex welding
/// 3. Open-boundary T-junction edge splitting
/// 4. Non-manifold excess-face pruning
/// 5. Connected-component BFS winding propagation &amp; outward orientation
/// 6. Newell-plane ear-clipping boundary hole filling
/// </summary>
public static class MeshRepairService
{
    public static (PolyMesh Mesh, RepairReport Report) Repair(PolyMesh mesh, RepairOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        RepairOptions opts = options ?? new RepairOptions();
        var verifier = new MeshInvariantsVerifier();
        MeshInvariants before = verifier.Compute(mesh);

        int weldedVerts = 0;
        int removedDegen = 0;
        int removedDup = 0;
        int splitTJunc = 0;
        int prunedNm = 0;
        int flippedFaces = 0;
        int holesFilled = 0;
        int fillTris = 0;

        if (mesh.Vertices.IsEmpty || mesh.Faces.IsEmpty)
        {
            return (mesh, new RepairReport(
                0, 0, 0, 0, 0, 0, 0, 0,
                before.Watertight, before.Watertight,
                before.NonManifoldEdges, before.NonManifoldEdges,
                before.BoundaryEdges, before.BoundaryEdges));
        }

        Aabb bb = mesh.Bounds;
        double diag = bb.IsValid ? System.Math.Max(bb.Size.Length, 1e-6) : 1.0;
        double tol = opts.WeldTol > 0.0 && double.IsFinite(opts.WeldTol) ? opts.WeldTol : diag * 1e-6;
        double invTol = 1.0 / System.Math.Max(tol, 1e-12);

        // Stage 1 & 2: Weld finite vertices via 3D spatial hash.
        var verts = new List<Vec3>(mesh.Vertices.Length);
        int[] vRemap = new int[mesh.Vertices.Length];
        Array.Fill(vRemap, -1);
        var grid = new Dictionary<(long, long, long), List<int>>(LongTripleComparer.Instance);

        for (int vi = 0; vi < mesh.Vertices.Length; vi++)
        {
            Vec3 p = mesh.Vertices[vi];
            if (!p.IsFinite)
            {
                continue;
            }

            long gx = (long)System.Math.Round(p.X * invTol);
            long gy = (long)System.Math.Round(p.Y * invTol);
            long gz = (long)System.Math.Round(p.Z * invTol);
            int found = -1;

            for (long dx = -1; dx <= 1 && found < 0; dx++)
            {
                for (long dy = -1; dy <= 1 && found < 0; dy++)
                {
                    for (long dz = -1; dz <= 1; dz++)
                    {
                        if (grid.TryGetValue((gx + dx, gy + dy, gz + dz), out List<int>? bucket))
                        {
                            foreach (int cand in bucket)
                            {
                                if (verts[cand].DistanceTo(p) <= tol)
                                {
                                    found = cand;
                                    break;
                                }
                            }
                        }

                        if (found >= 0) break;
                    }
                }
            }

            if (found >= 0)
            {
                weldedVerts++;
                vRemap[vi] = found;
            }
            else
            {
                int idx = verts.Count;
                verts.Add(p);
                var cell = (gx, gy, gz);
                if (!grid.TryGetValue(cell, out List<int>? bucket))
                {
                    bucket = [];
                    grid[cell] = bucket;
                }

                bucket.Add(idx);
                vRemap[vi] = idx;
            }
        }

        double areaEps = System.Math.Max(diag * diag * 1e-14, 1e-18);
        var seenFaces = new HashSet<string>(StringComparer.Ordinal);
        var faces = new List<(List<int> Ring, ushort MatId, ImmutableArray<string> Tags, LineageId Lineage)>(mesh.Faces.Length);

        foreach (Face f in mesh.Faces)
        {
            var mapped = new List<int>(f.VertexCount);
            bool valid = true;
            foreach (int vi in f.VertexIndices)
            {
                int nv = vRemap[vi];
                if (nv < 0)
                {
                    valid = false;
                    break;
                }

                mapped.Add(nv);
            }

            if (!valid)
            {
                removedDegen++;
                continue;
            }

            List<int> ring = CleanRing(mapped);
            if (ring.Count < 3 || CountUnique(ring) < 3 || FaceAreaVec(verts, ring).Length <= areaEps)
            {
                removedDegen++;
                continue;
            }

            string fkey = CanonicalFaceKey(ring);
            if (!seenFaces.Add(fkey))
            {
                removedDup++;
                continue;
            }

            faces.Add((ring, f.MaterialId, f.Tags, f.Lineage));
        }

        // Stage 3: T-junction splitting on open boundary edges.
        double tjTol = System.Math.Max(tol * 4.0, diag * 1e-5);
        var edgeCounts = new Dictionary<ulong, int>(EdgeKeyComparer.Instance);
        foreach (var (ring, _, _, _) in faces)
        {
            int n = ring.Count;
            for (int i = 0; i < n; i++)
            {
                ulong key = EdgeKey.Undirected(ring[i], ring[(i + 1) % n]);
                edgeCounts[key] = edgeCounts.TryGetValue(key, out int c) ? c + 1 : 1;
            }
        }

        var bndSet = new SortedSet<int>();
        foreach (var (key, cnt) in edgeCounts)
        {
            if (cnt == 1)
            {
                bndSet.Add((int)(key >> 32));
                bndSet.Add((int)(key & 0xFFFF_FFFFUL));
            }
        }

        if (bndSet.Count > 0)
        {
            int[] bndVerts = [.. bndSet];
            for (int fi = 0; fi < faces.Count; fi++)
            {
                List<int> ring = faces[fi].Ring;
                int n = ring.Count;
                var updated = new List<int>(n);
                bool changed = false;

                for (int i = 0; i < n; i++)
                {
                    int a = ring[i];
                    int b = ring[(i + 1) % n];
                    updated.Add(a);
                    if (!edgeCounts.TryGetValue(EdgeKey.Undirected(a, b), out int ec) || ec != 1)
                    {
                        continue;
                    }

                    Vec3 pa = verts[a];
                    Vec3 ab = verts[b] - pa;
                    double len2 = ab.LengthSquared;
                    if (len2 < tjTol * tjTol)
                    {
                        continue;
                    }

                    var splits = new List<(double T, int Vert)>();
                    foreach (int bv in bndVerts)
                    {
                        if (bv == a || bv == b) continue;
                        Vec3 p = verts[bv];
                        double t = (p - pa).Dot(ab) / len2;
                        if (t is <= 1e-5 or >= 1.0 - 1e-5) continue;
                        if (p.DistanceTo(pa + (ab * t)) <= tjTol)
                        {
                            splits.Add((t, bv));
                        }
                    }

                    if (splits.Count > 0)
                    {
                        splits.Sort(static (x, y) => x.T.CompareTo(y.T));
                        foreach (var (_, bv) in splits)
                        {
                            if (updated[^1] != bv)
                            {
                                updated.Add(bv);
                                splitTJunc++;
                                changed = true;
                            }
                        }
                    }
                }

                if (changed)
                {
                    faces[fi] = (CleanRing(updated), faces[fi].MatId, faces[fi].Tags, faces[fi].Lineage);
                }
            }
        }

        // Stage 4: Prune excess faces on non-manifold edges (degree > 2).
        var edgeFaces = new SortedDictionary<ulong, List<int>>();
        for (int fi = 0; fi < faces.Count; fi++)
        {
            List<int> ring = faces[fi].Ring;
            int n = ring.Count;
            for (int i = 0; i < n; i++)
            {
                ulong key = EdgeKey.Undirected(ring[i], ring[(i + 1) % n]);
                if (!edgeFaces.TryGetValue(key, out List<int>? list))
                {
                    list = [];
                    edgeFaces[key] = list;
                }

                list.Add(fi);
            }
        }

        bool[] dropFace = new bool[faces.Count];
        foreach (var (_, fs) in edgeFaces)
        {
            if (fs.Count <= 2) continue;
            var live = fs.Where(fi => !dropFace[fi]).ToList();
            if (live.Count <= 2) continue;

            int FreeEdgeCount(int fi)
            {
                List<int> ring = faces[fi].Ring;
                int n = ring.Count;
                int free = 0;
                for (int i = 0; i < n; i++)
                {
                    ulong k = EdgeKey.Undirected(ring[i], ring[(i + 1) % n]);
                    if (edgeFaces[k].Count(f => !dropFace[f]) <= 1) free++;
                }

                return free;
            }

            live.Sort((a, b) =>
            {
                int cmp = FreeEdgeCount(a).CompareTo(FreeEdgeCount(b));
                if (cmp != 0) return cmp;
                double aa = FaceAreaVec(verts, faces[a].Ring).Length;
                double ab = FaceAreaVec(verts, faces[b].Ring).Length;
                return ab.CompareTo(aa);
            });

            for (int i = 2; i < live.Count; i++)
            {
                dropFace[live[i]] = true;
                prunedNm++;
            }
        }

        if (prunedNm > 0)
        {
            var kept = new List<(List<int> Ring, ushort MatId, ImmutableArray<string> Tags, LineageId Lineage)>(faces.Count - prunedNm);
            for (int fi = 0; fi < faces.Count; fi++)
            {
                if (!dropFace[fi]) kept.Add(faces[fi]);
            }

            faces = kept;
        }

        // Stage 5: Connected-component BFS winding propagation & outward shell orientation.
        if (opts.FixWinding && faces.Count > 0)
        {
            var loops = faces.Select(f => (IReadOnlyList<int>)f.Ring).ToList();
            WindingPlan plan = WindingPlanner.ComputeBestEffort(loops);
            foreach (WindingComponent comp in plan.Components)
            {
                foreach (int fi in comp.Faces)
                {
                    if (plan.Flip[fi])
                    {
                        faces[fi].Ring.Reverse();
                        flippedFaces++;
                    }
                }

                if (comp.Closed)
                {
                    double vol6 = 0.0;
                    foreach (int fi in comp.Faces)
                    {
                        List<int> r = faces[fi].Ring;
                        Vec3 p0 = verts[r[0]];
                        for (int k = 1; k + 1 < r.Count; k++)
                        {
                            vol6 += p0.Dot(verts[r[k]].Cross(verts[r[k + 1]]));
                        }
                    }

                    if (vol6 < 0.0)
                    {
                        foreach (int fi in comp.Faces)
                        {
                            faces[fi].Ring.Reverse();
                            flippedFaces++;
                        }
                    }
                }
            }
        }

        // Stage 6: Trace open boundary loops and fill with Newell ear-clipping triangles.
        if (opts.FillHoles && faces.Count > 0)
        {
            var heCounts = new Dictionary<(int U, int V), int>(IntPairComparer.Instance);
            var undirCounts = new Dictionary<ulong, int>(EdgeKeyComparer.Instance);
            foreach (var (ring, _, _, _) in faces)
            {
                int n = ring.Count;
                for (int i = 0; i < n; i++)
                {
                    int u = ring[i];
                    int v = ring[(i + 1) % n];
                    heCounts[(u, v)] = heCounts.TryGetValue((u, v), out int hc) ? hc + 1 : 1;
                    ulong uk = EdgeKey.Undirected(u, v);
                    undirCounts[uk] = undirCounts.TryGetValue(uk, out int uc) ? uc + 1 : 1;
                }
            }

            var blockedEdges = new HashSet<ulong>(EdgeKeyComparer.Instance);
            foreach (var (e, cnt) in undirCounts)
            {
                if (cnt >= 2) blockedEdges.Add(e);
            }

            var capNext = new SortedDictionary<int, List<int>>();
            foreach (var (ring, _, _, _) in faces)
            {
                int n = ring.Count;
                for (int i = 0; i < n; i++)
                {
                    int u = ring[i];
                    int v = ring[(i + 1) % n];
                    if (heCounts[(u, v)] == 1 && !heCounts.ContainsKey((v, u)))
                    {
                        if (!capNext.TryGetValue(v, out List<int>? list))
                        {
                            list = [];
                            capNext[v] = list;
                        }

                        list.Add(u);
                    }
                }
            }

            var usedHe = new HashSet<(int U, int V)>(IntPairComparer.Instance);
            var addedCaps = new List<(List<int> Ring, ushort MatId, ImmutableArray<string> Tags, LineageId Lineage)>();
            foreach (var (start, outs) in capNext)
            {
                foreach (int firstTo in outs)
                {
                    if (!usedHe.Add((start, firstTo))) continue;
                    var loopVs = new List<int> { start };
                    int cur = firstTo;
                    bool closed = false;
                    int steps = 0;
                    while (steps < 4096)
                    {
                        steps++;
                        if (cur == start)
                        {
                            closed = true;
                            break;
                        }

                        loopVs.Add(cur);
                        if (!capNext.TryGetValue(cur, out List<int>? cands)) break;
                        int nextV = -1;
                        foreach (int nv in cands)
                        {
                            if (!usedHe.Contains((cur, nv)))
                            {
                                nextV = nv;
                                break;
                            }
                        }

                        if (nextV < 0) break;
                        usedHe.Add((cur, nextV));
                        cur = nextV;
                    }

                    if (closed && loopVs.Count >= 3)
                    {
                        List<(int A, int B, int C)> tris = EarClipHole3D(verts, loopVs, blockedEdges);
                        if (tris.Count > 0)
                        {
                            holesFilled++;
                            fillTris += tris.Count;
                            foreach (var (a, b, c) in tris)
                            {
                                blockedEdges.Add(EdgeKey.Undirected(a, b));
                                blockedEdges.Add(EdgeKey.Undirected(b, c));
                                blockedEdges.Add(EdgeKey.Undirected(c, a));
                                addedCaps.Add(([a, b, c], 0, ["repaired"], default));
                            }
                        }
                    }
                }
            }

            faces.AddRange(addedCaps);
        }

        // Compact unreferenced vertices and build frozen PolyMesh.
        int[] compactMap = new int[verts.Count];
        Array.Fill(compactMap, -1);
        var builder = new PolyMeshBuilder(verts.Count, faces.Count)
        {
            SmoothAngleDeg = mesh.SmoothAngleDeg,
            WeightedNormals = mesh.WeightedNormals,
        };
        foreach (MaterialDescriptor mat in mesh.Materials)
        {
            builder.AddMaterial(mat);
        }

        ulong nextLineage = 1;
        foreach (var (ring, matId, tags, _) in faces)
        {
            int[] idx = new int[ring.Count];
            for (int i = 0; i < ring.Count; i++)
            {
                int old = ring[i];
                if (compactMap[old] < 0)
                {
                    compactMap[old] = builder.AddVertex(verts[old]);
                }

                idx[i] = compactMap[old];
            }

            builder.AddRawFace(new Face([.. idx], new LineageId(nextLineage++), 0, matId, tags));
        }

        PolyMesh repaired = builder.Build();
        MeshInvariants after = verifier.Compute(repaired);
        if (opts.FillHoles && after.BoundaryEdges == 0 && after.SignedVolume < 0.0)
        {
            var flipBuilder = new PolyMeshBuilder(repaired.Vertices.Length, repaired.Faces.Length)
            {
                SmoothAngleDeg = repaired.SmoothAngleDeg,
                WeightedNormals = repaired.WeightedNormals,
            };
            foreach (MaterialDescriptor mat in repaired.Materials) flipBuilder.AddMaterial(mat);
            foreach (Vec3 v in repaired.Vertices) flipBuilder.AddVertex(v);
            foreach (Face f in repaired.Faces)
            {
                int[] rev = new int[f.VertexCount];
                for (int i = 0; i < rev.Length; i++) rev[i] = f.VertexIndices[rev.Length - 1 - i];
                flipBuilder.AddRawFace(f with { VertexIndices = [.. rev] });
            }

            repaired = flipBuilder.Build();
            after = verifier.Compute(repaired);
        }

        return (repaired, new RepairReport(
            weldedVerts,
            removedDegen,
            removedDup,
            splitTJunc,
            prunedNm,
            flippedFaces,
            holesFilled,
            fillTris,
            before.Watertight,
            after.Watertight,
            before.NonManifoldEdges,
            after.NonManifoldEdges,
            before.BoundaryEdges,
            after.BoundaryEdges));
    }

    private static List<int> CleanRing(List<int> ring)
    {
        var output = new List<int>(ring.Count);
        foreach (int v in ring)
        {
            if (output.Count == 0 || output[^1] != v)
            {
                output.Add(v);
            }
        }

        while (output.Count >= 2 && output[0] == output[^1])
        {
            output.RemoveAt(output.Count - 1);
        }

        return output;
    }

    private static int CountUnique(List<int> ring)
    {
        int[] tmp = [.. ring];
        Array.Sort(tmp);
        int uniq = 1;
        for (int i = 1; i < tmp.Length; i++)
        {
            if (tmp[i] != tmp[i - 1]) uniq++;
        }

        return uniq;
    }

    private static string CanonicalFaceKey(List<int> ring)
    {
        int[] tmp = [.. ring];
        Array.Sort(tmp);
        return string.Join(',', tmp);
    }

    private static Vec3 FaceAreaVec(List<Vec3> verts, List<int> ring)
    {
        if (ring.Count < 3) return Vec3.Zero;
        Vec3 p0 = verts[ring[0]];
        Vec3 sum = Vec3.Zero;
        for (int i = 1; i + 1 < ring.Count; i++)
        {
            sum += (verts[ring[i]] - p0).Cross(verts[ring[i + 1]] - p0);
        }

        return sum * 0.5;
    }

    private static List<(int A, int B, int C)> EarClipHole3D(
        List<Vec3> verts,
        List<int> loopVs,
        HashSet<ulong> blockedEdges)
    {
        int n = loopVs.Count;
        if (n < 3) return [];
        if (n == 3) return [(loopVs[0], loopVs[1], loopVs[2])];

        Vec3 normal = Vec3.Zero;
        for (int i = 0; i < n; i++)
        {
            Vec3 a = verts[loopVs[i]];
            Vec3 b = verts[loopVs[(i + 1) % n]];
            normal = new Vec3(
                normal.X + ((a.Y - b.Y) * (a.Z + b.Z)),
                normal.Y + ((a.Z - b.Z) * (a.X + b.X)),
                normal.Z + ((a.X - b.X) * (a.Y + b.Y)));
        }

        if (normal.LengthSquared < 1e-18)
        {
            var fan = new List<(int, int, int)>(n - 2);
            for (int i = 1; i + 1 < n; i++) fan.Add((loopVs[0], loopVs[i], loopVs[i + 1]));
            return fan;
        }

        Vec3 nUnit = normal.Normalized();
        Vec3 refAx = System.Math.Abs(nUnit.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY;
        Vec3 uAx = nUnit.Cross(refAx).Normalized();
        Vec3 vAx = nUnit.Cross(uAx);

        Pt2 Proj(int vi)
        {
            Vec3 p = verts[vi];
            return new Pt2(p.Dot(uAx), p.Dot(vAx));
        }

        var rem = new List<int>(loopVs);
        var tris = new List<(int, int, int)>(n - 2);
        int guard = n * n;

        static bool PtInTri(Pt2 p, Pt2 a, Pt2 b, Pt2 c) =>
            (b - a).Cross(p - a) >= -1e-10 &&
            (c - b).Cross(p - b) >= -1e-10 &&
            (a - c).Cross(p - c) >= -1e-10;

        while (rem.Count > 3 && guard-- > 0)
        {
            int m = rem.Count;
            int bestIdx = -1;
            double bestScore = double.PositiveInfinity;

            for (int i = 0; i < m; i++)
            {
                int prev = rem[(i + m - 1) % m];
                int curr = rem[i];
                int next = rem[(i + 1) % m];
                Pt2 a = Proj(prev);
                Pt2 b = Proj(curr);
                Pt2 c = Proj(next);
                if ((b - a).Cross(c - a) <= 1e-12) continue;
                if (blockedEdges.Contains(EdgeKey.Undirected(prev, next))) continue;

                bool containsOther = false;
                for (int j = 0; j < m; j++)
                {
                    int vj = rem[j];
                    if (vj == prev || vj == curr || vj == next) continue;
                    if (PtInTri(Proj(vj), a, b, c))
                    {
                        containsOther = true;
                        break;
                    }
                }

                if (!containsOther)
                {
                    double diagLen = verts[next].DistanceTo(verts[prev]);
                    if (diagLen < bestScore)
                    {
                        bestScore = diagLen;
                        bestIdx = i;
                    }
                }
            }

            if (bestIdx >= 0)
            {
                int prev = rem[(bestIdx + m - 1) % m];
                int curr = rem[bestIdx];
                int next = rem[(bestIdx + 1) % m];
                tris.Add((prev, curr, next));
                rem.RemoveAt(bestIdx);
            }
            else
            {
                int pick = 1;
                for (int i = 0; i < m; i++)
                {
                    if (!blockedEdges.Contains(EdgeKey.Undirected(rem[(i + m - 1) % m], rem[(i + 1) % m])))
                    {
                        pick = i;
                        break;
                    }
                }

                tris.Add((rem[(pick + m - 1) % m], rem[pick], rem[(pick + 1) % m]));
                rem.RemoveAt(pick);
            }
        }

        if (rem.Count == 3)
        {
            tris.Add((rem[0], rem[1], rem[2]));
        }

        return tris;
    }
}
