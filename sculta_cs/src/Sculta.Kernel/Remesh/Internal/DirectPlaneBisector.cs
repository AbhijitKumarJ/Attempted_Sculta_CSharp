using System;
using System.Collections.Generic;
using Sculta.Kernel.Operations.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Remesh.Internal;

/// <summary>
/// Exact half-space clipping with shared edge-intersection vertices and
/// multi-loop, hole-aware planar capping.
/// </summary>
internal static class DirectPlaneBisector
{
    public static PolyMesh Bisect(
        PolyMesh mesh,
        Vec3 normal,
        double offset,
        bool clearInner,
        uint opId)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("bisect: empty mesh.");
        }

        if (!normal.IsFinite || !double.IsFinite(offset))
        {
            throw new ArgumentOutOfRangeException(nameof(normal), "bisect normal and offset must be finite.");
        }

        Vec3 n = normal.Normalized();
        if (n.LengthSquared < 1e-12)
        {
            throw new ArgumentException("bisect plane normal cannot be zero.", nameof(normal));
        }

        // Keep the half-space dir . x <= dPlane.
        Vec3 dir = clearInner ? -n : n;
        double dPlane = clearInner ? -offset : offset;

        Aabb bb = mesh.Bounds;
        double scale = System.Math.Max(bb.Size.Length, 1e-6);
        double eps = 1e-9 * scale;

        int nv = mesh.Vertices.Length;
        var signedDist = new double[nv];
        int countPos = 0, countNeg = 0;

        for (int i = 0; i < nv; i++)
        {
            double d = dir.Dot(mesh.Vertices[i]) - dPlane;
            if (System.Math.Abs(d) <= eps)
            {
                d = 0.0;
            }

            signedDist[i] = d;
            if (d > 0.0)
            {
                countPos++;
            }
            else if (d < 0.0)
            {
                countNeg++;
            }
        }

        if (countPos == 0)
        {
            // Entire mesh lies on the kept side.
            return mesh;
        }

        if (countNeg == 0)
        {
            throw new InvalidOperationException("bisect: plane discards the entire solid.");
        }

        var builder = PolyMeshBuilder.FromTemplate(mesh);
        int[] keptVertMap = new int[nv];
        Array.Fill(keptVertMap, -1);

        // Exact shared cut-vertex cache keyed by the undirected original edge.
        var edgeCutMap = new Dictionary<ulong, int>(256, EdgeKeyComparer.Instance);

        int GetKeptVertex(int origIdx)
        {
            int mapped = keptVertMap[origIdx];
            if (mapped < 0)
            {
                mapped = builder.AddVertex(mesh.Vertices[origIdx]);
                keptVertMap[origIdx] = mapped;
            }

            return mapped;
        }

        int GetEdgeCutVertex(int u, int v)
        {
            ulong key = EdgeKey.Undirected(u, v);
            if (edgeCutMap.TryGetValue(key, out int existing))
            {
                return existing;
            }

            double du = signedDist[u];
            double dv = signedDist[v];
            double t = du / (du - dv);
            Vec3 p = Vec3.Lerp(mesh.Vertices[u], mesh.Vertices[v], System.Math.Clamp(t, 0.0, 1.0));

            // Project strictly onto the plane to eliminate floating-point drift.
            p -= dir * (dir.Dot(p) - dPlane);

            int idx = builder.AddVertex(p);
            edgeCutMap[key] = idx;
            return idx;
        }

        ulong nextLineage = mesh.NextLineage;

        Span<int> tri = stackalloc int[3];
        Span<double> dist = stackalloc double[3];
        Span<int> poly = stackalloc int[4];

        // Clip every triangulated face directly against dir . x <= dPlane.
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
                int i0 = fv[0], i1 = fv[k], i2 = fv[k + 1];
                double d0 = signedDist[i0], d1 = signedDist[i1], d2 = signedDist[i2];

                bool out0 = d0 > 0.0;
                bool out1 = d1 > 0.0;
                bool out2 = d2 > 0.0;
                int outCount = (out0 ? 1 : 0) + (out1 ? 1 : 0) + (out2 ? 1 : 0);

                if (outCount == 3)
                {
                    continue;
                }

                if (outCount == 0)
                {
                    int v0 = GetKeptVertex(i0);
                    int v1 = GetKeptVertex(i1);
                    int v2 = GetKeptVertex(i2);
                    builder.AddRawFace(new Face([v0, v1, v2], new LineageId(nextLineage++), f.OpId, f.MaterialId, f.Tags));
                    continue;
                }

                // Clip the triangle into a polygon on the kept side.
                tri[0] = i0;
                tri[1] = i1;
                tri[2] = i2;
                dist[0] = d0;
                dist[1] = d1;
                dist[2] = d2;
                int polyLen = 0;

                for (int e = 0; e < 3; e++)
                {
                    int a = tri[e];
                    int b = tri[(e + 1) % 3];
                    double da = dist[e];
                    double db = dist[(e + 1) % 3];

                    bool aKept = da <= 0.0;
                    bool bKept = db <= 0.0;

                    if (aKept)
                    {
                        int va = GetKeptVertex(a);
                        if (polyLen == 0 || poly[polyLen - 1] != va)
                        {
                            poly[polyLen++] = va;
                        }
                    }

                    if (aKept && !bKept)
                    {
                        int vc = da == 0.0 ? GetKeptVertex(a) : GetEdgeCutVertex(a, b);
                        if (polyLen == 0 || poly[polyLen - 1] != vc)
                        {
                            poly[polyLen++] = vc;
                        }
                    }
                    else if (!aKept && bKept)
                    {
                        int vc = db == 0.0 ? GetKeptVertex(b) : GetEdgeCutVertex(a, b);
                        if (polyLen == 0 || poly[polyLen - 1] != vc)
                        {
                            poly[polyLen++] = vc;
                        }
                    }
                }

                if (polyLen >= 3 && poly[polyLen - 1] == poly[0])
                {
                    polyLen--;
                }

                if (polyLen == 3)
                {
                    if (poly[0] != poly[1] && poly[1] != poly[2] && poly[2] != poly[0])
                    {
                        builder.AddRawFace(new Face(
                            [poly[0], poly[1], poly[2]],
                            new LineageId(nextLineage++),
                            f.OpId,
                            f.MaterialId,
                            f.Tags));
                    }
                }
                else if (polyLen == 4)
                {
                    builder.AddRawFace(new Face(
                        [poly[0], poly[1], poly[2]],
                        new LineageId(nextLineage++),
                        f.OpId,
                        f.MaterialId,
                        f.Tags));
                    builder.AddRawFace(new Face(
                        [poly[0], poly[2], poly[3]],
                        new LineageId(nextLineage++),
                        f.OpId,
                        f.MaterialId,
                        f.Tags));
                }
            }
        }

        // Capture any naked boundary half-edges lying directly on the cut plane.
        PolyMesh openShell = builder.Build();
        var nakedCapEdges = ExtractNakedPlaneBoundaryEdges(openShell, dir, dPlane, eps * 10.0);
        if (nakedCapEdges.Count >= 3)
        {
            var finalBuilder = PolyMeshBuilder.FromMesh(openShell);
            EmitPlanarCapFaces(finalBuilder, openShell, nakedCapEdges, dir, opId, ref nextLineage);
            return MeshBuilderHelpers.EnsureOutwardWinding(finalBuilder.Build());
        }

        return MeshBuilderHelpers.EnsureOutwardWinding(openShell);
    }

    /// <summary>
    /// Extracts all directed half-edges (u -> v) needed to close the open planar cut boundary:
    /// if the clipped shell has a naked half-edge (a -> b) on the plane, the cap requires (b -> a).
    /// </summary>
    private static List<(int From, int To)> ExtractNakedPlaneBoundaryEdges(
        PolyMesh shell,
        Vec3 planeDir,
        double dPlane,
        double planeTol)
    {
        var allEdges = new List<(ulong Packed, int U, int V)>(shell.Faces.Length * 3);
        for (int fi = 0; fi < shell.Faces.Length; fi++)
        {
            var fv = shell.Faces[fi].VertexIndices;
            int m = fv.Length;
            for (int k = 0; k < m; k++)
            {
                int u = fv[k];
                int v = fv[(k + 1) % m];
                if (u != v)
                {
                    allEdges.Add((EdgeKey.DirectedPacked(u, v), u, v));
                }
            }
        }

        allEdges.Sort(static (a, b) => a.Packed.CompareTo(b.Packed));

        var capEdges = new List<(int From, int To)>(128);
        int idx = 0;
        while (idx < allEdges.Count)
        {
            ulong curBase = EdgeKey.UndirectedBase(allEdges[idx].Packed);
            int runEnd = idx + 1;
            while (runEnd < allEdges.Count && EdgeKey.UndirectedBase(allEdges[runEnd].Packed) == curBase)
            {
                runEnd++;
            }

            if (runEnd - idx == 1)
            {
                int u = allEdges[idx].U;
                int v = allEdges[idx].V;
                double du = System.Math.Abs(planeDir.Dot(shell.Vertices[u]) - dPlane);
                double dv = System.Math.Abs(planeDir.Dot(shell.Vertices[v]) - dPlane);
                if (du <= planeTol && dv <= planeTol)
                {
                    // Reverse the shell's naked half-edge so the cap shares the exact opposite half-edge.
                    capEdges.Add((v, u));
                }
            }

            idx = runEnd;
        }

        return capEdges;
    }

    private static void EmitPlanarCapFaces(
        PolyMeshBuilder builder,
        PolyMesh shell,
        List<(int From, int To)> capEdges,
        Vec3 capNormal,
        uint opId,
        ref ulong nextLineage)
    {
        // Build an orthonormal 2D basis (uAxis, vAxis) such that uAxis x vAxis = capNormal.
        Vec3 uAxis = (System.Math.Abs(capNormal.Z) < 0.9
            ? Vec3.UnitZ.Cross(capNormal)
            : Vec3.UnitX.Cross(capNormal)).Normalized();
        Vec3 vAxis = capNormal.Cross(uAxis).Normalized();

        // Chain directed boundary edges into closed loops.
        var outgoing = new Dictionary<int, List<int>>(capEdges.Count);
        for (int i = 0; i < capEdges.Count; i++)
        {
            var (from, to) = capEdges[i];
            if (!outgoing.TryGetValue(from, out var list))
            {
                list = new List<int>(2);
                outgoing[from] = list;
            }

            list.Add(to);
        }

        var usedEdge = new HashSet<ulong>(capEdges.Count, EdgeKeyComparer.Instance);
        var startKeys = new List<int>(outgoing.Keys);
        startKeys.Sort();

        var outerLoops = new List<(List<int> Verts, (double X, double Y)[] Pts)>();
        var holeLoops = new List<(List<int> Verts, (double X, double Y)[] Pts)>();

        for (int sIdx = 0; sIdx < startKeys.Count; sIdx++)
        {
            int start = startKeys[sIdx];
            var startOuts = outgoing[start];
            for (int oi = 0; oi < startOuts.Count; oi++)
            {
                int firstNext = startOuts[oi];
                ulong firstKey = EdgeKey.DirectedPacked(start, firstNext);
                if (!usedEdge.Add(firstKey))
                {
                    continue;
                }

                var loopVerts = new List<int> { start };
                int cur = firstNext;
                int guard = capEdges.Count + 4;

                while (cur != start && guard-- > 0)
                {
                    loopVerts.Add(cur);
                    if (!outgoing.TryGetValue(cur, out var nextList))
                    {
                        break;
                    }

                    int chosen = -1;
                    for (int ni = 0; ni < nextList.Count; ni++)
                    {
                        int cand = nextList[ni];
                        ulong ek = EdgeKey.DirectedPacked(cur, cand);
                        if (usedEdge.Add(ek))
                        {
                            chosen = cand;
                            break;
                        }
                    }

                    if (chosen < 0)
                    {
                        break;
                    }

                    cur = chosen;
                }

                if (cur != start || loopVerts.Count < 3)
                {
                    continue;
                }

                var pts2 = new (double X, double Y)[loopVerts.Count];
                for (int i = 0; i < loopVerts.Count; i++)
                {
                    Vec3 p = shell.Vertices[loopVerts[i]];
                    pts2[i] = (p.Dot(uAxis), p.Dot(vAxis));
                }

                double area = MeshBuilderHelpers.ComputePolygonArea2D(pts2);
                if (area > 1e-12)
                {
                    outerLoops.Add((loopVerts, pts2));
                }
                else if (area < -1e-12)
                {
                    holeLoops.Add((loopVerts, pts2));
                }
            }
        }

        // Assign each CW hole loop to its enclosing CCW outer loop, bridge holes, and ear-clip.
        for (int oi = 0; oi < outerLoops.Count; oi++)
        {
            var outer = outerLoops[oi];
            var attachedHoles = new List<(List<int> Verts, (double X, double Y)[] Pts)>();

            for (int hi = 0; hi < holeLoops.Count; hi++)
            {
                if (ZPrismFootprintExtractor.PointInPolygon2D(holeLoops[hi].Pts[0], outer.Pts))
                {
                    attachedHoles.Add(holeLoops[hi]);
                }
            }

            // Sort holes by descending MaxX for mutual-visibility bridge splicing.
            attachedHoles.Sort(static (a, b) => MaxX(b.Pts).CompareTo(MaxX(a.Pts)));

            var mergedPts = new List<(double X, double Y)>(outer.Pts);
            var mergedIds = new List<int>(outer.Verts);

            for (int hi = 0; hi < attachedHoles.Count; hi++)
            {
                var h = attachedHoles[hi];
                int mIdx = FindRightmostIndex(h.Pts);
                int bridgeIdx = FindVisibleBridgeIndex(mergedPts, h.Pts[mIdx]);

                int nh = h.Pts.Length;
                var nextPts = new List<(double X, double Y)>(mergedPts.Count + nh + 2);
                var nextIds = new List<int>(mergedIds.Count + nh + 2);

                for (int i = 0; i <= bridgeIdx; i++)
                {
                    nextPts.Add(mergedPts[i]);
                    nextIds.Add(mergedIds[i]);
                }

                for (int step = 0; step <= nh; step++)
                {
                    int k = (mIdx + step) % nh;
                    nextPts.Add(h.Pts[k]);
                    nextIds.Add(h.Verts[k]);
                }

                for (int i = bridgeIdx; i < mergedPts.Count; i++)
                {
                    nextPts.Add(mergedPts[i]);
                    nextIds.Add(mergedIds[i]);
                }

                mergedPts = nextPts;
                mergedIds = nextIds;
            }

            TriangulateAndEmitCap(builder, mergedPts, mergedIds, opId, ref nextLineage);
        }
    }

    private static double MaxX(ReadOnlySpan<(double X, double Y)> pts)
    {
        double m = double.NegativeInfinity;
        for (int i = 0; i < pts.Length; i++)
        {
            if (pts[i].X > m)
            {
                m = pts[i].X;
            }
        }

        return m;
    }

    private static int FindRightmostIndex(ReadOnlySpan<(double X, double Y)> pts)
    {
        int best = 0;
        for (int i = 1; i < pts.Length; i++)
        {
            if (pts[i].X > pts[best].X)
            {
                best = i;
            }
        }

        return best;
    }

    private static int FindVisibleBridgeIndex(
        List<(double X, double Y)> outer,
        (double X, double Y) m)
    {
        int n = outer.Count;
        double bestIx = double.PositiveInfinity;
        int bestEdge = -1;
        int exactVert = -1;

        for (int i = 0; i < n; i++)
        {
            var a = outer[i];
            var b = outer[(i + 1) % n];
            if (a.Y > m.Y + 1e-12 || b.Y < m.Y - 1e-12)
            {
                continue;
            }

            if (System.Math.Abs(b.Y - a.Y) < 1e-12)
            {
                continue;
            }

            double t = (m.Y - a.Y) / (b.Y - a.Y);
            if (t < -1e-12 || t > 1.0 + 1e-12)
            {
                continue;
            }

            double ix = a.X + (t * (b.X - a.X));
            if (ix >= m.X - 1e-12 && ix < bestIx)
            {
                bestIx = ix;
                bestEdge = i;
                if (System.Math.Abs(t) < 1e-9)
                {
                    exactVert = i;
                }
                else if (System.Math.Abs(t - 1.0) < 1e-9)
                {
                    exactVert = (i + 1) % n;
                }
                else
                {
                    exactVert = -1;
                }
            }
        }

        if (exactVert >= 0)
        {
            return exactVert;
        }

        if (bestEdge >= 0)
        {
            var ea = outer[bestEdge];
            var eb = outer[(bestEdge + 1) % n];
            return ea.X >= eb.X ? bestEdge : (bestEdge + 1) % n;
        }

        int fallback = 0;
        double bestD2 = double.PositiveInfinity;
        for (int i = 0; i < n; i++)
        {
            double dx = outer[i].X - m.X;
            double dy = outer[i].Y - m.Y;
            double d2 = (dx * dx) + (dy * dy);
            if (d2 < bestD2)
            {
                bestD2 = d2;
                fallback = i;
            }
        }

        return fallback;
    }

    private static void TriangulateAndEmitCap(
        PolyMeshBuilder builder,
        List<(double X, double Y)> poly,
        List<int> ids,
        uint opId,
        ref ulong nextLineage)
    {
        var rem = new List<int>(poly.Count);
        for (int i = 0; i < poly.Count; i++)
        {
            rem.Add(i);
        }

        int guard = (poly.Count * poly.Count) + 16;
        while (rem.Count > 3 && guard-- > 0)
        {
            int m = rem.Count;
            bool clipped = false;

            for (int i = 0; i < m; i++)
            {
                int ip = rem[(i + m - 1) % m];
                int ic = rem[i];
                int inx = rem[(i + 1) % m];

                var a = poly[ip];
                var b = poly[ic];
                var c = poly[inx];
                if (ZPrismFootprintExtractor.Cross2D(a, b, c) <= 1e-11)
                {
                    continue;
                }

                bool hasInside = false;
                for (int r = 0; r < m; r++)
                {
                    int k = rem[r];
                    if (k == ip || k == ic || k == inx)
                    {
                        continue;
                    }

                    var pk = poly[k];
                    if (ids[k] == ids[ip] || ids[k] == ids[ic] || ids[k] == ids[inx])
                    {
                        continue;
                    }

                    double s1 = ((b.X - a.X) * (pk.Y - a.Y)) - ((b.Y - a.Y) * (pk.X - a.X));
                    double s2 = ((c.X - b.X) * (pk.Y - b.Y)) - ((c.Y - b.Y) * (pk.X - b.X));
                    double s3 = ((a.X - c.X) * (pk.Y - c.Y)) - ((a.Y - c.Y) * (pk.X - c.X));
                    if (s1 >= -1e-12 && s2 >= -1e-12 && s3 >= -1e-12)
                    {
                        hasInside = true;
                        break;
                    }
                }

                if (!hasInside)
                {
                    int va = ids[ip], vb = ids[ic], vc = ids[inx];
                    if (va != vb && vb != vc && vc != va)
                    {
                        builder.AddRawFace(new Face([va, vb, vc], new LineageId(nextLineage++), opId, 0, ["bisect_cap"]));
                    }

                    rem.RemoveAt(i);
                    clipped = true;
                    break;
                }
            }

            if (!clipped)
            {
                int bestI = 0;
                double bestA = double.NegativeInfinity;
                for (int i = 0; i < m; i++)
                {
                    double a2 = ZPrismFootprintExtractor.Cross2D(
                        poly[rem[(i + m - 1) % m]],
                        poly[rem[i]],
                        poly[rem[(i + 1) % m]]);
                    if (a2 > bestA)
                    {
                        bestA = a2;
                        bestI = i;
                    }
                }

                int va = ids[rem[(bestI + m - 1) % m]];
                int vb = ids[rem[bestI]];
                int vc = ids[rem[(bestI + 1) % m]];
                if (va != vb && vb != vc && vc != va)
                {
                    builder.AddRawFace(new Face([va, vb, vc], new LineageId(nextLineage++), opId, 0, ["bisect_cap"]));
                }

                rem.RemoveAt(bestI);
            }
        }

        if (rem.Count == 3)
        {
            int va = ids[rem[0]], vb = ids[rem[1]], vc = ids[rem[2]];
            if (va != vb && vb != vc && vc != va)
            {
                builder.AddRawFace(new Face([va, vb, vc], new LineageId(nextLineage++), opId, 0, ["bisect_cap"]));
            }
        }
    }
}
