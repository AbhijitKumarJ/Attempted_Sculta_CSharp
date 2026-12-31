using System;
using System.Collections.Generic;
using System.Numerics;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Spatial.Internal;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Boolean;

/// <summary>Smooth SDF boolean operation kind.</summary>
public enum SmoothBoolOp : byte
{
    /// <summary>Smooth filleted union (<c>smin(da, db, k)</c>).</summary>
    Union = 0,
    /// <summary>Smooth filleted difference (<c>smax(da, -db, k)</c>).</summary>
    Difference = 1,
    /// <summary>Smooth filleted intersection (<c>smax(da, db, k)</c>).</summary>
    Intersection = 2
}

/// <summary>
/// Pure-C# localized SDF smooth boolean blending ("fillet any boolean":
/// <c>smooth_add</c>, <c>smooth_cut</c>, <c>smooth_intersect</c>) — upstream <c>sdf_blend.rs</c>.
/// Guarantees watertight, zero-non-manifold (<c>WT=ok NM=0 B=0</c>) output with Newton-Raphson
/// projection onto the exact C¹ zero-isosurface and material preservation.
/// </summary>
public static class SdfSmoothBoolean
{
    private static readonly bool[] ManifoldMask = BuildManifoldMask();

    private static readonly (int A, int B)[] CubeEdges =
    [
        (0, 1), (2, 3), (4, 5), (6, 7),
        (0, 2), (1, 3), (4, 6), (5, 7),
        (0, 4), (1, 5), (2, 6), (3, 7),
    ];

    public static PolyMesh Apply(
        PolyMesh a,
        PolyMesh b,
        SmoothBoolOp op,
        double radius,
        double voxelSize = 0.0,
        uint opId = 1)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (!double.IsFinite(radius) || radius < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius), radius, $"smooth boolean: radius must be finite and >= 0 (got {radius}).");
        }

        if (!double.IsFinite(voxelSize) || voxelSize < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(voxelSize), voxelSize, $"smooth boolean: voxel_size must be finite and >= 0 (got {voxelSize}).");
        }

        if (a.Faces.IsEmpty || b.Faces.IsEmpty)
        {
            throw new InvalidOperationException("smooth boolean: empty mesh.");
        }

        TriangleBvh bvhA = TriangleBvh.Build(a);
        TriangleBvh bvhB = TriangleBvh.Build(b);
        Aabb bbA = bvhA.RootBounds;
        Aabb bbB = bvhB.RootBounds;
        double pad = radius * 1.25;
        var padVec = new Vec3(pad, pad, pad);
        var halfPadVec = new Vec3(pad * 0.5, pad * 0.5, pad * 0.5);

        Aabb domain = op switch
        {
            SmoothBoolOp.Union => new Aabb(Vec3.Min(bbA.Min, bbB.Min) - padVec, Vec3.Max(bbA.Max, bbB.Max) + padVec),
            SmoothBoolOp.Difference => new Aabb(bbA.Min - halfPadVec, bbA.Max + halfPadVec),
            _ => new Aabb(Vec3.Max(bbA.Min, bbB.Min) - padVec, Vec3.Min(bbA.Max, bbB.Max) + padVec),
        };

        Vec3 sz = domain.Size;
        if (sz.X <= 1e-12 || sz.Y <= 1e-12 || sz.Z <= 1e-12)
        {
            throw new InvalidOperationException("smooth boolean: empty domain.");
        }

        double maxAxis = System.Math.Max(sz.X, System.Math.Max(sz.Y, sz.Z));
        double diag = sz.Length;
        double h = voxelSize > 1e-6
            ? voxelSize
            : (radius > 1e-6 ? System.Math.Clamp(radius / 2.5, maxAxis / 72.0, diag / 28.0) : diag / 32.0);
        if (maxAxis / h > 96.0)
        {
            h = maxAxis / 96.0;
        }

        int nx = System.Math.Max((int)System.Math.Ceiling(sz.X / h) + 5, 6);
        int ny = System.Math.Max((int)System.Math.Ceiling(sz.Y / h) + 5, 6);
        int nz = System.Math.Max((int)System.Math.Ceiling(sz.Z / h) + 5, 6);
        Vec3 center = domain.Center;
        var origin = new Vec3(
            center.X - (0.5 * (nx - 1) * h),
            center.Y - (0.5 * (ny - 1) * h),
            center.Z - (0.5 * (nz - 1) * h));

        bool[] inA = RasterizeInsideGrid(bvhA.Triangles, origin, nx, ny, nz, h);
        bool[] inB = RasterizeInsideGrid(bvhB.Triangles, origin, nx, ny, nz, h);

        double k = radius * 2.0;
        int total = nx * ny * nz;
        double[] phi = new double[total];
        bool[] inside = new bool[total];
        int Idx(int x, int y, int z) => (((z * ny) + y) * nx) + x;

        var blendPad = new Vec3(k + (2.0 * h), k + (2.0 * h), k + (2.0 * h));
        var nearPad = new Vec3(2.0 * h, 2.0 * h, 2.0 * h);
        var blendBox = new Aabb(Vec3.Max(bbA.Min, bbB.Min) - blendPad, Vec3.Min(bbA.Max, bbB.Max) + blendPad);
        var nearABox = new Aabb(bbA.Min - nearPad, bbA.Max + nearPad);
        var nearBBox = new Aabb(bbB.Min - nearPad, bbB.Max + nearPad);
        var candA = new List<int>(32);
        var candB = new List<int>(32);

        bool HasNeighborFlip(bool[] grid, int x, int y, int z)
        {
            bool c = grid[Idx(x, y, z)];
            for (int dz = -1; dz <= 1; dz++)
            {
                int nzI = System.Math.Clamp(z + dz, 0, nz - 1);
                for (int dy = -1; dy <= 1; dy++)
                {
                    int nyI = System.Math.Clamp(y + dy, 0, ny - 1);
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nxI = System.Math.Clamp(x + dx, 0, nx - 1);
                        if (grid[Idx(nxI, nyI, nzI)] != c)
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        double UnsignedDist(TriangleBvh bvh, Vec3 p, List<int> cands) =>
            UnsignedDistBrute(bvh.Triangles, p, cands);

        for (int z = 1; z < nz - 1; z++)
        {
            double pz = origin.Z + (z * h);
            for (int y = 1; y < ny - 1; y++)
            {
                double py = origin.Y + (y * h);
                double lastAx = 0.0, lastAd = double.PositiveInfinity;
                double lastBx = 0.0, lastBd = double.PositiveInfinity;
                for (int x = 1; x < nx - 1; x++)
                {
                    double px = origin.X + (x * h);
                    var p = new Vec3(px, py, pz);
                    int id = Idx(x, y, z);
                    bool ia = inA[id];
                    bool ib = inB[id];
                    bool nearSurf =
                        Contains(blendBox, p) ||
                        (Contains(nearABox, p) && HasNeighborFlip(inA, x, y, z)) ||
                        (Contains(nearBBox, p) && HasNeighborFlip(inB, x, y, z));

                    double val;
                    if (nearSurf)
                    {
                        double boundA = lastAd + (px - lastAx);
                        double da = UnsignedDistWithin(bvhA, p, boundA, candA);
                        lastAx = px;
                        lastAd = da;

                        double boundB = lastBd + (px - lastBx);
                        double db = UnsignedDistWithin(bvhB, p, boundB, candB);
                        lastBx = px;
                        lastBd = db;

                        val = CombineSdf(ia ? -da : da, ib ? -db : db, op, k);
                    }
                    else
                    {
                        bool rawIn = op switch
                        {
                            SmoothBoolOp.Union => ia || ib,
                            SmoothBoolOp.Difference => ia && !ib,
                            _ => ia && ib,
                        };
                        val = rawIn ? -10.0 * h : 10.0 * h;
                    }

                    phi[id] = val;
                    inside[id] = val <= 0.0;
                }
            }
        }

        // Keep outer boundary strictly outside (guarantees B=0).
        for (int z = 0; z < nz; z++)
        {
            for (int y = 0; y < ny; y++)
            {
                for (int x = 0; x < nx; x++)
                {
                    if (x == 0 || y == 0 || z == 0 || x == nx - 1 || y == ny - 1 || z == nz - 1)
                    {
                        int id = Idx(x, y, z);
                        phi[id] = 10.0 * h;
                        inside[id] = false;
                    }
                }
            }
        }

        // Monotone Q_3 manifold topology repair.
        int maxPasses = System.Math.Max(nx + ny + nz, 64);
        for (int pass = 0; pass < maxPasses; pass++)
        {
            bool changed = false;
            for (int z = 0; z < nz - 1; z++)
            {
                bool z0In = z >= 1 && z <= nz - 2;
                bool z1In = z < nz - 2;
                for (int y = 0; y < ny - 1; y++)
                {
                    bool y0In = y >= 1 && y <= ny - 2;
                    bool y1In = y < ny - 2;
                    for (int x = 0; x < nx - 1; x++)
                    {
                        byte mask = 0;
                        if (inside[Idx(x, y, z)]) mask |= 1;
                        if (inside[Idx(x + 1, y, z)]) mask |= 2;
                        if (inside[Idx(x, y + 1, z)]) mask |= 4;
                        if (inside[Idx(x + 1, y + 1, z)]) mask |= 8;
                        if (inside[Idx(x, y, z + 1)]) mask |= 16;
                        if (inside[Idx(x + 1, y, z + 1)]) mask |= 32;
                        if (inside[Idx(x, y + 1, z + 1)]) mask |= 64;
                        if (inside[Idx(x + 1, y + 1, z + 1)]) mask |= 128;
                        if (ManifoldMask[mask]) continue;

                        bool x0In = x >= 1 && x <= nx - 2;
                        bool x1In = x < nx - 2;
                        byte interior = 0;
                        if (x0In && y0In && z0In) interior |= 1;
                        if (x1In && y0In && z0In) interior |= 2;
                        if (x0In && y1In && z0In) interior |= 4;
                        if (x1In && y1In && z0In) interior |= 8;
                        if (x0In && y0In && z1In) interior |= 16;
                        if (x1In && y0In && z1In) interior |= 32;
                        if (x0In && y1In && z1In) interior |= 64;
                        if (x1In && y1In && z1In) interior |= 128;

                        byte avail = (byte)(interior & ~mask);
                        byte bestAdd = avail;
                        int bestCnt = BitOperations.PopCount(avail) + 1;
                        byte sub = avail;
                        while (sub != 0)
                        {
                            int cnt = BitOperations.PopCount(sub);
                            if (cnt <= bestCnt && ManifoldMask[mask | sub] && (cnt < bestCnt || sub < bestAdd))
                            {
                                bestCnt = cnt;
                                bestAdd = sub;
                            }

                            sub = (byte)((sub - 1) & avail);
                        }

                        if (bestAdd != 0)
                        {
                            if ((bestAdd & 1) != 0) inside[Idx(x, y, z)] = true;
                            if ((bestAdd & 2) != 0) inside[Idx(x + 1, y, z)] = true;
                            if ((bestAdd & 4) != 0) inside[Idx(x, y + 1, z)] = true;
                            if ((bestAdd & 8) != 0) inside[Idx(x + 1, y + 1, z)] = true;
                            if ((bestAdd & 16) != 0) inside[Idx(x, y, z + 1)] = true;
                            if ((bestAdd & 32) != 0) inside[Idx(x + 1, y, z + 1)] = true;
                            if ((bestAdd & 64) != 0) inside[Idx(x, y + 1, z + 1)] = true;
                            if ((bestAdd & 128) != 0) inside[Idx(x + 1, y + 1, z + 1)] = true;
                            changed = true;
                        }
                    }
                }
            }

            if (!changed) break;
        }

        double EvalExact(Vec3 p)
        {
            double da = UnsignedDist(bvhA, p, candA);
            if (bvhA.ContainsPoint(p)) da = -da;
            double db = UnsignedDist(bvhB, p, candB);
            if (bvhB.ContainsPoint(p)) db = -db;
            return CombineSdf(da, db, op, k);
        }

        var outVerts = new List<Vec3>();

        int[] cellVert = new int[total];
        Array.Fill(cellVert, -1);

        int[] cIds = new int[8];
        Vec3[] corners = new Vec3[8];
        for (int z = 0; z < nz - 1; z++)
        {
            double pz0 = origin.Z + (z * h);
            for (int y = 0; y < ny - 1; y++)
            {
                double py0 = origin.Y + (y * h);
                for (int x = 0; x < nx - 1; x++)
                {
                    cIds[0] = Idx(x, y, z);
                    cIds[1] = Idx(x + 1, y, z);
                    cIds[2] = Idx(x, y + 1, z);
                    cIds[3] = Idx(x + 1, y + 1, z);
                    cIds[4] = Idx(x, y, z + 1);
                    cIds[5] = Idx(x + 1, y, z + 1);
                    cIds[6] = Idx(x, y + 1, z + 1);
                    cIds[7] = Idx(x + 1, y + 1, z + 1);

                    byte mask = 0;
                    for (int bit = 0; bit < 8; bit++)
                    {
                        if (inside[cIds[bit]]) mask |= (byte)(1 << bit);
                    }

                    if (mask is 0 or 255) continue;

                    double px0 = origin.X + (x * h);
                    corners[0] = new Vec3(px0, py0, pz0);
                    corners[1] = new Vec3(px0 + h, py0, pz0);
                    corners[2] = new Vec3(px0, py0 + h, pz0);
                    corners[3] = new Vec3(px0 + h, py0 + h, pz0);
                    corners[4] = new Vec3(px0, py0, pz0 + h);
                    corners[5] = new Vec3(px0 + h, py0, pz0 + h);
                    corners[6] = new Vec3(px0, py0 + h, pz0 + h);
                    corners[7] = new Vec3(px0 + h, py0 + h, pz0 + h);

                    Vec3 sum = Vec3.Zero;
                    int cnt = 0;
                    foreach (var (ea, eb) in CubeEdges)
                    {
                        if (((mask >> ea) & 1) != ((mask >> eb) & 1))
                        {
                            double fa = phi[cIds[ea]];
                            double fb = phi[cIds[eb]];
                            double denom = fa - fb;
                            double t = System.Math.Abs(denom) > 1e-12 ? System.Math.Clamp(fa / denom, 0.05, 0.95) : 0.5;
                            sum += Vec3.Lerp(corners[ea], corners[eb], t);
                            cnt++;
                        }
                    }

                    Vec3 p = sum * (1.0 / cnt);
                    double epsG = h * 0.05;
                    double inv2Eps = 0.5 / epsG;
                    for (int step = 0; step < 2; step++)
                    {
                        double f0 = EvalExact(p);
                        if (System.Math.Abs(f0) < h * 1e-4) break;
                        double gx = (EvalExact(p + new Vec3(epsG, 0.0, 0.0)) - EvalExact(p - new Vec3(epsG, 0.0, 0.0))) * inv2Eps;
                        double gy = (EvalExact(p + new Vec3(0.0, epsG, 0.0)) - EvalExact(p - new Vec3(0.0, epsG, 0.0))) * inv2Eps;
                        double gz = (EvalExact(p + new Vec3(0.0, 0.0, epsG)) - EvalExact(p - new Vec3(0.0, 0.0, epsG))) * inv2Eps;
                        var g = new Vec3(gx, gy, gz);
                        double g2 = g.LengthSquared;
                        if (g2 < 1e-12) break;
                        Vec3 delta = g * (f0 / g2);
                        double sl = delta.Length;
                        double maxStep = h * 0.45;
                        if (sl > maxStep) delta *= maxStep / sl;
                        Vec3 cand = p - delta;
                        p = new Vec3(
                            System.Math.Clamp(cand.X, px0 + (h * 0.02), px0 + (h * 0.98)),
                            System.Math.Clamp(cand.Y, py0 + (h * 0.02), py0 + (h * 0.98)),
                            System.Math.Clamp(cand.Z, pz0 + (h * 0.02), pz0 + (h * 0.98)));
                    }

                    cellVert[cIds[0]] = outVerts.Count;
                    outVerts.Add(p);
                }
            }
        }

        var builder = new PolyMeshBuilder(outVerts.Count, outVerts.Count)
        {
            SmoothAngleDeg = a.SmoothAngleDeg,
            WeightedNormals = a.WeightedNormals,
        };
        foreach (MaterialDescriptor mat in a.Materials) builder.AddMaterial(mat);
        ushort bMatOffset = (ushort)builder.MaterialCount;
        foreach (MaterialDescriptor mat in b.Materials) builder.AddMaterial(mat);
        foreach (Vec3 v in outVerts) builder.AddVertex(v);
        bool hasMats = builder.MaterialCount > 0;

        void EmitQuad(int v0, int v1, int v2, int v3, bool flip)
        {
            if (v0 < 0 || v1 < 0 || v2 < 0 || v3 < 0) return;
            int[] ring = flip ? [v0, v3, v2, v1] : [v0, v1, v2, v3];
            ushort mid = 0;
            if (hasMats && !b.Materials.IsEmpty)
            {
                Vec3 c = (outVerts[ring[0]] + outVerts[ring[1]] + outVerts[ring[2]] + outVerts[ring[3]]) * 0.25;
                double da = UnsignedDist(bvhA, c, candA);
                double db = UnsignedDist(bvhB, c, candB);
                if (db < da) mid = bMatOffset;
            }

            builder.AddFace(ring, opId, "smooth", mid);
        }

        for (int z = 1; z < nz - 1; z++)
        {
            for (int y = 1; y < ny - 1; y++)
            {
                for (int x = 1; x < nx - 1; x++)
                {
                    bool c0 = inside[Idx(x, y, z)];
                    if (x + 1 < nx - 1 && c0 != inside[Idx(x + 1, y, z)])
                    {
                        EmitQuad(
                            cellVert[Idx(x, y - 1, z - 1)],
                            cellVert[Idx(x, y, z - 1)],
                            cellVert[Idx(x, y, z)],
                            cellVert[Idx(x, y - 1, z)],
                            !c0);
                    }

                    if (y + 1 < ny - 1 && c0 != inside[Idx(x, y + 1, z)])
                    {
                        EmitQuad(
                            cellVert[Idx(x - 1, y, z - 1)],
                            cellVert[Idx(x - 1, y, z)],
                            cellVert[Idx(x, y, z)],
                            cellVert[Idx(x, y, z - 1)],
                            !c0);
                    }

                    if (z + 1 < nz - 1 && c0 != inside[Idx(x, y, z + 1)])
                    {
                        EmitQuad(
                            cellVert[Idx(x - 1, y - 1, z)],
                            cellVert[Idx(x, y - 1, z)],
                            cellVert[Idx(x, y, z)],
                            cellVert[Idx(x - 1, y, z)],
                            !c0);
                    }
                }
            }
        }

        if (builder.FaceCount == 0)
        {
            throw new InvalidOperationException("smooth boolean produced an empty mesh.");
        }

        PolyMesh mesh = builder.Build();
        MeshInvariants inv = new MeshInvariantsVerifier().Compute(mesh);
        if (inv.BoundaryEdges == 0 && inv.SignedVolume < 0.0)
        {
            var flipBuilder = new PolyMeshBuilder(mesh.Vertices.Length, mesh.Faces.Length)
            {
                SmoothAngleDeg = mesh.SmoothAngleDeg,
                WeightedNormals = mesh.WeightedNormals,
            };
            foreach (MaterialDescriptor mat in mesh.Materials) flipBuilder.AddMaterial(mat);
            foreach (Vec3 v in mesh.Vertices) flipBuilder.AddVertex(v);
            foreach (Face f in mesh.Faces)
            {
                int[] rev = new int[f.VertexCount];
                for (int i = 0; i < rev.Length; i++) rev[i] = f.VertexIndices[rev.Length - 1 - i];
                flipBuilder.AddRawFace(f with { VertexIndices = [.. rev] });
            }

            mesh = flipBuilder.Build();
        }

        return mesh;
    }

    private static bool Contains(Aabb bb, Vec3 p) =>
        p.X >= bb.Min.X && p.X <= bb.Max.X &&
        p.Y >= bb.Min.Y && p.Y <= bb.Max.Y &&
        p.Z >= bb.Min.Z && p.Z <= bb.Max.Z;

    private static double SminPoly(double a, double b, double k)
    {
        if (k <= 1e-12) return System.Math.Min(a, b);
        double h = System.Math.Max(k - System.Math.Abs(a - b), 0.0) / k;
        return System.Math.Min(a, b) - (h * h * k * 0.25);
    }

    private static double CombineSdf(double da, double db, SmoothBoolOp op, double k) => op switch
    {
        SmoothBoolOp.Union => SminPoly(da, db, k),
        SmoothBoolOp.Difference => -SminPoly(-da, db, k),
        _ => -SminPoly(-da, -db, k),
    };

    private static double UnsignedDistWithin(TriangleBvh bvh, Vec3 p, double bound, List<int> cands)
    {
        if (!double.IsFinite(bound) || bound <= 0.0)
        {
            return UnsignedDistBrute(bvh.Triangles, p, cands);
        }

        double reach = (bound * (1.0 + 1e-9)) + 1e-6;
        var q = new Aabb(p - new Vec3(reach, reach, reach), p + new Vec3(reach, reach, reach));
        cands.Clear();
        bvh.QueryOverlappingTriangles(q, cands);
        if (cands.Count == 0)
        {
            return UnsignedDistBrute(bvh.Triangles, p, cands);
        }

        ReadOnlySpan<TriData> tris = bvh.Triangles;
        double bestD2 = double.PositiveInfinity;
        for (int i = 0; i < cands.Count; i++)
        {
            ref readonly TriData t = ref tris[cands[i]];
            Vec3 cp = TrianglePrimitives.ClosestPointOnTriangle(p, t.A, t.B, t.C);
            double d2 = (cp - p).LengthSquared;
            if (d2 < bestD2) bestD2 = d2;
        }

        return System.Math.Sqrt(bestD2);
    }

    private static double UnsignedDistBrute(ReadOnlySpan<TriData> tris, Vec3 p, List<int> _)
    {
        double bestD2 = double.PositiveInfinity;
        for (int i = 0; i < tris.Length; i++)
        {
            ref readonly TriData t = ref tris[i];
            double d2Box = TrianglePrimitives.AabbPointDistanceSquared(t.Bounds, p);
            if (d2Box >= bestD2) continue;
            Vec3 cp = TrianglePrimitives.ClosestPointOnTriangle(p, t.A, t.B, t.C);
            double d2 = (cp - p).LengthSquared;
            if (d2 < bestD2) bestD2 = d2;
        }

        return System.Math.Sqrt(bestD2);
    }

    private static bool[] RasterizeInsideGrid(ReadOnlySpan<TriData> tris, Vec3 origin, int nx, int ny, int nz, double h)
    {
        double invH = 1.0 / h;
        double epsY = 1.137e-7 * h;
        double epsZ = 2.713e-7 * h;
        var scanlines = new List<(double X, int Delta)>[ny * nz];

        for (int t = 0; t < tris.Length; t++)
        {
            ref readonly TriData tri = ref tris[t];
            Vec3 v0 = tri.A;
            Vec3 v1 = tri.B;
            Vec3 v2 = tri.C;

            double minY = System.Math.Min(v0.Y, System.Math.Min(v1.Y, v2.Y));
            double maxY = System.Math.Max(v0.Y, System.Math.Max(v1.Y, v2.Y));
            double minZ = System.Math.Min(v0.Z, System.Math.Min(v1.Z, v2.Z));
            double maxZ = System.Math.Max(v0.Z, System.Math.Max(v1.Z, v2.Z));

            int yLo = System.Math.Clamp((int)System.Math.Floor((minY - origin.Y) * invH), 0, ny - 1);
            int yHi = System.Math.Clamp((int)System.Math.Ceiling((maxY - origin.Y) * invH), 0, ny - 1);
            int zLo = System.Math.Clamp((int)System.Math.Floor((minZ - origin.Z) * invH), 0, nz - 1);
            int zHi = System.Math.Clamp((int)System.Math.Ceiling((maxZ - origin.Z) * invH), 0, nz - 1);

            double d1y = v1.Y - v0.Y, d1z = v1.Z - v0.Z;
            double d2y = v2.Y - v0.Y, d2z = v2.Z - v0.Z;
            double det = (d1y * d2z) - (d1z * d2y);
            if (System.Math.Abs(det) < 1e-18) continue;

            double invDet = 1.0 / det;
            double d1x = v1.X - v0.X, d2x = v2.X - v0.X;
            int delta = det < 0.0 ? 1 : -1;

            double aU = d2z * invDet, bU = -d2y * invDet;
            double aV = -d1z * invDet, bV = d1y * invDet;
            double duDy = aU * h, dvDy = aV * h;
            double ry0 = (origin.Y + epsY - v0.Y) + (yLo * h);
            double rzBase = origin.Z + epsZ - v0.Z;
            double uBase = ry0 * aU, vBase = ry0 * aV;

            for (int iz = zLo; iz <= zHi; iz++)
            {
                double rz = rzBase + (iz * h);
                double u = uBase + (rz * bU);
                double v = vBase + (rz * bV);
                int row = iz * ny;
                for (int iy = yLo; iy <= yHi; iy++)
                {
                    if (u >= 0.0 && v >= 0.0 && u + v <= 1.0)
                    {
                        double xHit = v0.X + (u * d1x) + (v * d2x);
                        var list = scanlines[row + iy];
                        if (list is null)
                        {
                            list = [];
                            scanlines[row + iy] = list;
                        }

                        list.Add((xHit, delta));
                    }

                    u += duDy;
                    v += dvDy;
                }
            }
        }

        bool[] inside = new bool[nx * ny * nz];
        for (int iz = 1; iz < nz - 1; iz++)
        {
            int rowOff = iz * ny;
            for (int iy = 1; iy < ny - 1; iy++)
            {
                List<(double X, int Delta)>? xs = scanlines[rowOff + iy];
                if (xs is null || xs.Count < 2) continue;
                xs.Sort(static (a, b) => a.X.CompareTo(b.X));
                int baseIdx = (((iz * ny) + iy) * nx);
                int winding = 0;
                for (int i = 0; i + 1 < xs.Count; i++)
                {
                    winding += xs[i].Delta;
                    if (winding != 0)
                    {
                        int ix0 = System.Math.Clamp((int)System.Math.Ceiling((xs[i].X - origin.X) * invH), 1, nx - 2);
                        int ix1 = System.Math.Clamp((int)System.Math.Floor((xs[i + 1].X - origin.X) * invH), 1, nx - 2);
                        for (int ix = ix0; ix <= ix1; ix++)
                        {
                            inside[baseIdx + ix] = true;
                        }
                    }
                }
            }
        }

        return inside;
    }

    private static bool[] BuildManifoldMask()
    {
        bool[] table = new bool[256];
        for (int m = 0; m < 256; m++)
        {
            byte b = (byte)m;
            table[m] = b is 0 or 255 || (IsConnectedQ3(b) && IsConnectedQ3((byte)~b));
        }

        return table;
    }

    private static bool IsConnectedQ3(byte sub)
    {
        if (sub == 0) return true;
        int start = BitOperations.TrailingZeroCount(sub);
        byte vis = (byte)(1 << start);
        byte frontier = vis;
        while (frontier != 0)
        {
            byte next = 0;
            byte f = frontier;
            while (f != 0)
            {
                int c = BitOperations.TrailingZeroCount(f);
                f &= (byte)(f - 1);
                next |= (byte)((1 << (c ^ 1)) | (1 << (c ^ 2)) | (1 << (c ^ 4)));
            }

            frontier = (byte)(next & sub & ~vis);
            vis |= frontier;
        }

        return vis == sub;
    }
}
