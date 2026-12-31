using System;
using System.Collections.Generic;
using Sculta.Kernel.Operations.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Remesh.Internal;

/// <summary>
/// Exact X-scanline Jordan-curve parity voxelizer plus Surface Nets dual
/// contouring and flat-CSR Taubin smoothing.
/// </summary>
internal static class SurfaceNetsVoxelizer
{
    private const int MaxGridResolution = 128;
    private const double TaubinLambda = 0.45;
    private const double TaubinMu = -0.47;
    private const int TaubinPasses = 3;

    public static PolyMesh Remesh(PolyMesh mesh, double voxelSize, uint opId)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("remesh: empty mesh.");
        }

        Aabb bb = mesh.Bounds;
        Vec3 sz = bb.Size;
        double diag = System.Math.Max(sz.Length, 1e-4);

        double h = (double.IsFinite(voxelSize) && voxelSize > 1e-5) ? voxelSize : diag / 28.0;
        double maxAxis = System.Math.Max(sz.X, System.Math.Max(sz.Y, sz.Z));
        if (maxAxis / h > MaxGridResolution)
        {
            h = maxAxis / MaxGridResolution;
        }

        double maxH = diag * 2.0;
        if (!double.IsFinite(h) || h > maxH)
        {
            h = maxH;
        }

        // Symmetric grid centered on bb.Center with at least two empty border nodes per side.
        // An even node count places nodes at half-integer offsets from the center, so the
        // two opposite sides of a centered solid always fall between nodes symmetrically.
        int nx = EvenNodeCount(sz.X, h);
        int ny = EvenNodeCount(sz.Y, h);
        int nz = EvenNodeCount(sz.Z, h);

        // Keep the parity symmetric around the center so the grid origin stays exact.
        Vec3 gridOrigin = new(
            bb.Center.X - (0.5 * (nx - 1) * h),
            bb.Center.Y - (0.5 * (ny - 1) * h),
            bb.Center.Z - (0.5 * (nz - 1) * h));

        // 1. Collect triangulated surface and compute X-scanline crossings for every (iy, iz).
        var scanCrossings = new List<double>[ny * nz];

        // Deterministic irrational ray offsets prevent rays from grazing axis-aligned edges/vertices.
        double epsY = 1.3729e-7 * h;
        double epsZ = 2.1943e-7 * h;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            var fv = mesh.Faces[fi].VertexIndices;
            if (fv.Length < 3)
            {
                continue;
            }

            Vec3 v0 = mesh.Vertices[fv[0]];

            for (int k = 1; k < fv.Length - 1; k++)
            {
                Vec3 v1 = mesh.Vertices[fv[k]];
                Vec3 v2 = mesh.Vertices[fv[k + 1]];

                double minY = System.Math.Min(v0.Y, System.Math.Min(v1.Y, v2.Y));
                double maxY = System.Math.Max(v0.Y, System.Math.Max(v1.Y, v2.Y));
                double minZ = System.Math.Min(v0.Z, System.Math.Min(v1.Z, v2.Z));
                double maxZ = System.Math.Max(v0.Z, System.Math.Max(v1.Z, v2.Z));

                int iy0 = System.Math.Clamp((int)System.Math.Floor((minY - gridOrigin.Y) / h), 1, ny - 2);
                int iy1 = System.Math.Clamp((int)System.Math.Ceiling((maxY - gridOrigin.Y) / h), 1, ny - 2);
                int iz0 = System.Math.Clamp((int)System.Math.Floor((minZ - gridOrigin.Z) / h), 1, nz - 2);
                int iz1 = System.Math.Clamp((int)System.Math.Ceiling((maxZ - gridOrigin.Z) / h), 1, nz - 2);

                // Project the triangle onto the YZ plane; the denominator is its 2D signed area.
                double e1y = v1.Y - v0.Y, e1z = v1.Z - v0.Z;
                double e2y = v2.Y - v0.Y, e2z = v2.Z - v0.Z;
                double det = (e1y * e2z) - (e1z * e2y);
                if (System.Math.Abs(det) <= 1e-18)
                {
                    continue;
                }

                double invDet = 1.0 / det;

                for (int iz = iz0; iz <= iz1; iz++)
                {
                    double pz = gridOrigin.Z + (iz * h) + epsZ;
                    double dz = pz - v0.Z;
                    int zRow = iz * ny;

                    for (int iy = iy0; iy <= iy1; iy++)
                    {
                        double py = gridOrigin.Y + (iy * h) + epsY;
                        double dy = py - v0.Y;

                        double u = ((dy * e2z) - (dz * e2y)) * invDet;
                        if (u < 0.0 || u > 1.0)
                        {
                            continue;
                        }

                        double v = ((e1y * dz) - (e1z * dy)) * invDet;
                        if (v < 0.0 || u + v > 1.0)
                        {
                            continue;
                        }

                        double hitX = v0.X + (u * (v1.X - v0.X)) + (v * (v2.X - v0.X));
                        int slot = zRow + iy;
                        scanCrossings[slot] ??= new List<double>(4);
                        scanCrossings[slot].Add(hitX);
                    }
                }
            }
        }

        // 2. Fill inside/outside voxel occupancy via a Jordan-curve parity sweep along +X.
        int strideY = nx;
        int strideZ = nx * ny;
        byte[] inside = new byte[nx * ny * nz];
        int insideCount = 0;

        for (int iz = 1; iz < nz - 1; iz++)
        {
            int zRow = iz * ny;
            for (int iy = 1; iy < ny - 1; iy++)
            {
                var hits = scanCrossings[zRow + iy];
                if (hits is null || hits.Count < 2)
                {
                    continue;
                }

                hits.Sort();

                int hitIdx = 0;
                int hitCount = hits.Count;
                bool isInside = false;
                int baseOff = (iz * strideZ) + (iy * strideY);

                for (int ix = 1; ix < nx - 1; ix++)
                {
                    double x = gridOrigin.X + (ix * h);
                    while (hitIdx < hitCount && hits[hitIdx] <= x)
                    {
                        isInside = !isInside;
                        hitIdx++;
                    }

                    if (isInside)
                    {
                        inside[baseOff + ix] = 1;
                        insideCount++;
                    }
                }
            }
        }

        if (insideCount == 0)
        {
            throw new InvalidOperationException("remesh: voxelization produced an empty grid (try a smaller voxel_size).");
        }

        // 3. Surface Nets dual vertices: one per cell containing both inside and outside corners.
        int cxCount = nx - 1;
        int cyCount = ny - 1;
        int czCount = nz - 1;
        int cellStrideY = cxCount;
        int cellStrideZ = cxCount * cyCount;

        int[] cellVert = new int[cxCount * cyCount * czCount];
        Array.Fill(cellVert, -1);

        var dualVerts = new List<Vec3>(insideCount);

        // 12 local cube edge pairs over 8 corners indexed by (dx | (dy << 1) | (dz << 2)).
        ReadOnlySpan<(int A, int B)> cubeEdges =
        [
            (0, 1), (2, 3), (4, 5), (6, 7), // X edges
            (0, 2), (1, 3), (4, 6), (5, 7), // Y edges
            (0, 4), (1, 5), (2, 6), (3, 7)  // Z edges
        ];

        Span<byte> corners = stackalloc byte[8];

        for (int iz = 0; iz < czCount; iz++)
        {
            for (int iy = 0; iy < cyCount; iy++)
            {
                for (int ix = 0; ix < cxCount; ix++)
                {
                    int b000 = (iz * strideZ) + (iy * strideY) + ix;
                    byte c0 = inside[b000];
                    byte c1 = inside[b000 + 1];
                    byte c2 = inside[b000 + strideY];
                    byte c3 = inside[b000 + strideY + 1];
                    byte c4 = inside[b000 + strideZ];
                    byte c5 = inside[b000 + strideZ + 1];
                    byte c6 = inside[b000 + strideZ + strideY];
                    byte c7 = inside[b000 + strideZ + strideY + 1];

                    int sum = c0 + c1 + c2 + c3 + c4 + c5 + c6 + c7;
                    if (sum == 0 || sum == 8)
                    {
                        continue;
                    }

                    corners[0] = c0;
                    corners[1] = c1;
                    corners[2] = c2;
                    corners[3] = c3;
                    corners[4] = c4;
                    corners[5] = c5;
                    corners[6] = c6;
                    corners[7] = c7;
                    double accX = 0.0, accY = 0.0, accZ = 0.0;
                    int crossings = 0;

                    for (int e = 0; e < 12; e++)
                    {
                        int a = cubeEdges[e].A;
                        int b = cubeEdges[e].B;
                        if (corners[a] == corners[b])
                        {
                            continue;
                        }

                        double ax = a & 1, ay = (a >> 1) & 1, az = (a >> 2) & 1;
                        double bx = b & 1, by = (b >> 1) & 1, bz = (b >> 2) & 1;
                        accX += 0.5 * (ax + bx);
                        accY += 0.5 * (ay + by);
                        accZ += 0.5 * (az + bz);
                        crossings++;
                    }

                    double invC = 1.0 / crossings;
                    Vec3 pos = new(
                        gridOrigin.X + ((ix + (accX * invC)) * h),
                        gridOrigin.Y + ((iy + (accY * invC)) * h),
                        gridOrigin.Z + ((iz + (accZ * invC)) * h));

                    int vid = dualVerts.Count;
                    dualVerts.Add(pos);
                    cellVert[(iz * cellStrideZ) + (iy * cellStrideY) + ix] = vid;
                }
            }
        }

        // 4. Emit oriented dual quads for every interior sign-changing grid edge.
        var quads = new List<(int V0, int V1, int V2, int V3)>(dualVerts.Count * 2);

        int CellId(int x, int y, int z) => cellVert[(z * cellStrideZ) + (y * cellStrideY) + x];

        // X-aligned interior edges: (ix, iy, iz) -> (ix+1, iy, iz).
        for (int iz = 1; iz < nz - 1; iz++)
        {
            for (int iy = 1; iy < ny - 1; iy++)
            {
                int row = (iz * strideZ) + (iy * strideY);
                for (int ix = 0; ix < nx - 1; ix++)
                {
                    byte a = inside[row + ix];
                    byte b = inside[row + ix + 1];
                    if (a == b)
                    {
                        continue;
                    }

                    int q0 = CellId(ix, iy - 1, iz - 1);
                    int q1 = CellId(ix, iy, iz - 1);
                    int q2 = CellId(ix, iy, iz);
                    int q3 = CellId(ix, iy - 1, iz);
                    if (q0 < 0 || q1 < 0 || q2 < 0 || q3 < 0)
                    {
                        continue;
                    }

                    // Outward normal points from inside(1) to outside(0).
                    quads.Add(a == 1 ? (q0, q1, q2, q3) : (q0, q3, q2, q1));
                }
            }
        }

        // Y-aligned interior edges: (ix, iy, iz) -> (ix, iy+1, iz).
        for (int iz = 1; iz < nz - 1; iz++)
        {
            for (int iy = 0; iy < ny - 1; iy++)
            {
                int row = (iz * strideZ) + (iy * strideY);
                for (int ix = 1; ix < nx - 1; ix++)
                {
                    byte a = inside[row + ix];
                    byte b = inside[row + strideY + ix];
                    if (a == b)
                    {
                        continue;
                    }

                    int q0 = CellId(ix - 1, iy, iz - 1);
                    int q1 = CellId(ix - 1, iy, iz);
                    int q2 = CellId(ix, iy, iz);
                    int q3 = CellId(ix, iy, iz - 1);
                    if (q0 < 0 || q1 < 0 || q2 < 0 || q3 < 0)
                    {
                        continue;
                    }

                    quads.Add(a == 1 ? (q0, q1, q2, q3) : (q0, q3, q2, q1));
                }
            }
        }

        // Z-aligned interior edges: (ix, iy, iz) -> (ix, iy, iz+1).
        for (int iz = 0; iz < nz - 1; iz++)
        {
            for (int iy = 1; iy < ny - 1; iy++)
            {
                int row = (iz * strideZ) + (iy * strideY);
                for (int ix = 1; ix < nx - 1; ix++)
                {
                    byte a = inside[row + ix];
                    byte b = inside[row + strideZ + ix];
                    if (a == b)
                    {
                        continue;
                    }

                    int q0 = CellId(ix - 1, iy - 1, iz);
                    int q1 = CellId(ix, iy - 1, iz);
                    int q2 = CellId(ix, iy, iz);
                    int q3 = CellId(ix - 1, iy, iz);
                    if (q0 < 0 || q1 < 0 || q2 < 0 || q3 < 0)
                    {
                        continue;
                    }

                    quads.Add(a == 1 ? (q0, q1, q2, q3) : (q0, q3, q2, q1));
                }
            }
        }

        if (quads.Count == 0)
        {
            throw new InvalidOperationException("remesh: Surface Nets extracted 0 faces.");
        }

        // 5. Flat-CSR Taubin smoothing (zero per-vertex heap lists, volume preserving).
        Vec3[] verts = [.. dualVerts];
        ApplyFlatCsrTaubinSmoothing(verts, quads);

        // 6. Emit the final watertight PolyMesh, preserving source materials and settings.
        var builder = PolyMeshBuilder.FromTemplate(mesh);
        for (int i = 0; i < verts.Length; i++)
        {
            builder.AddVertex(verts[i]);
        }

        ulong nextLineage = mesh.NextLineage;
        for (int i = 0; i < quads.Count; i++)
        {
            var q = quads[i];
            builder.AddRawFace(new Face(
                [q.V0, q.V1, q.V2, q.V3],
                new LineageId(nextLineage++),
                opId,
                0,
                ["remesh"]));
        }

        return MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
    }

    private static int EvenNodeCount(double span, double h)
    {
        int count = System.Math.Clamp((int)System.Math.Ceiling(span / h) + 6, 6, MaxGridResolution + 6);
        return (count & 1) == 0 ? count : count + 1;
    }

    private static void ApplyFlatCsrTaubinSmoothing(
        Vec3[] verts,
        List<(int V0, int V1, int V2, int V3)> quads)
    {
        int nv = verts.Length;
        int[] degree = new int[nv];

        // Collect unique undirected edges via sort (zero HashSet/Dictionary).
        ulong[] edgeBuf = new ulong[quads.Count * 4];
        int write = 0;
        for (int i = 0; i < quads.Count; i++)
        {
            var q = quads[i];
            edgeBuf[write++] = EdgeKey.Undirected(q.V0, q.V1);
            edgeBuf[write++] = EdgeKey.Undirected(q.V1, q.V2);
            edgeBuf[write++] = EdgeKey.Undirected(q.V2, q.V3);
            edgeBuf[write++] = EdgeKey.Undirected(q.V3, q.V0);
        }

        Array.Sort(edgeBuf, 0, write);

        int uniqueEdges = 0;
        for (int i = 0; i < write; i++)
        {
            if (i > 0 && edgeBuf[i] == edgeBuf[i - 1])
            {
                continue;
            }

            ulong key = edgeBuf[i];
            int u = (int)(key >> 32);
            int v = (int)(key & 0xFFFF_FFFFUL);
            degree[u]++;
            degree[v]++;
            edgeBuf[uniqueEdges++] = key;
        }

        int[] offsets = new int[nv + 1];
        for (int i = 0; i < nv; i++)
        {
            offsets[i + 1] = offsets[i] + degree[i];
        }

        int[] neighbors = new int[offsets[nv]];
        int[] cursor = new int[nv];
        Array.Copy(offsets, cursor, nv);

        for (int i = 0; i < uniqueEdges; i++)
        {
            ulong key = edgeBuf[i];
            int u = (int)(key >> 32);
            int v = (int)(key & 0xFFFF_FFFFUL);
            neighbors[cursor[u]++] = v;
            neighbors[cursor[v]++] = u;
        }

        var scratch = new Vec3[nv];

        void LaplacianStep(double weight)
        {
            for (int i = 0; i < nv; i++)
            {
                int start = offsets[i];
                int end = offsets[i + 1];
                int deg = end - start;
                if (deg == 0)
                {
                    scratch[i] = verts[i];
                    continue;
                }

                Vec3 sum = Vec3.Zero;
                for (int k = start; k < end; k++)
                {
                    sum += verts[neighbors[k]];
                }

                Vec3 lap = (sum / deg) - verts[i];
                scratch[i] = verts[i] + (lap * weight);
            }

            Array.Copy(scratch, verts, nv);
        }

        for (int pass = 0; pass < TaubinPasses; pass++)
        {
            LaplacianStep(TaubinLambda);
            LaplacianStep(TaubinMu);
        }
    }
}
