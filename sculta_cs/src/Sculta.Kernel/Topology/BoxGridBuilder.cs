using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Topology;

/// <summary>Closed solid frame along the 12 edges of an axis-aligned box with per-quad source panel index.</summary>
public sealed record BoxFrame(PolyMesh Mesh, ImmutableArray<int> SourceFaces);

/// <summary>Surface quad grid for an axis-aligned rectangular box with per-quad source panel index.</summary>
public sealed record SharpBoxGrid(PolyMesh Mesh, ImmutableArray<int> SourceFaces);

/// <summary>
/// Axis-aligned box topology helpers: solid edge frames and sharp box quad grids
/// (upstream <c>box_grid.rs</c>).
/// </summary>
public static class BoxGridBuilder
{
    private readonly record struct ValidBox(
        Aabb Bounds,
        int[] VertCorner,
        Vec3[] PanelNormals,
        int[] PanelSource);

    public static BoxFrame BuildBoxFrame(PolyMesh mesh, double width, uint opId = 1)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!double.IsFinite(width) || width <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width), width, "box_frame: width must be finite and positive.");
        }

        ValidBox vbox = ValidateAxisAlignedBox(mesh, "box_frame");
        Vec3 sz = vbox.Bounds.Size;
        double minSide = System.Math.Min(sz.X, System.Math.Min(sz.Y, sz.Z));
        if (width >= minSide - 1e-12)
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                width,
                $"box_frame: width ({width}) must be strictly smaller than shortest side ({minSide}).");
        }

        double half = width * 0.5;
        var builder = new PolyMeshBuilder(40, 48)
        {
            SmoothAngleDeg = mesh.SmoothAngleDeg,
            WeightedNormals = mesh.WeightedNormals,
        };
        foreach (MaterialDescriptor mat in mesh.Materials)
        {
            builder.AddMaterial(mat);
        }

        int[] outerCornerVid = new int[8];
        int[] innerCornerVid = new int[8];
        for (int mask = 0; mask < 8; mask++)
        {
            double sx = (mask & 1) != 0 ? 1.0 : -1.0;
            double sy = (mask & 2) != 0 ? 1.0 : -1.0;
            double szS = (mask & 4) != 0 ? 1.0 : -1.0;
            var corner = new Vec3(
                (mask & 1) != 0 ? vbox.Bounds.Max.X : vbox.Bounds.Min.X,
                (mask & 2) != 0 ? vbox.Bounds.Max.Y : vbox.Bounds.Min.Y,
                (mask & 4) != 0 ? vbox.Bounds.Max.Z : vbox.Bounds.Min.Z);
            var diag = new Vec3(sx, sy, szS);
            outerCornerVid[mask] = builder.AddVertex(corner + (diag * half));
            innerCornerVid[mask] = builder.AddVertex(corner - (diag * half));
        }

        var sourceFaces = ImmutableArray.CreateBuilder<int>(48);
        Span<int> openVids = stackalloc int[4];
        Span<int> masks = stackalloc int[4];
        int[] q = new int[4];

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            Vec3 n = vbox.PanelNormals[fi];
            for (int k = 0; k < 4; k++)
            {
                int vi = f.VertexIndices[k];
                int mask = vbox.VertCorner[vi];
                masks[k] = mask;
                var diag = new Vec3(
                    (mask & 1) != 0 ? 1.0 : -1.0,
                    (mask & 2) != 0 ? 1.0 : -1.0,
                    (mask & 4) != 0 ? 1.0 : -1.0);
                Vec3 tangentOut = diag - (n * diag.Dot(n));
                openVids[k] = builder.AddVertex(mesh.Vertices[vi] - (tangentOut * half));
            }

            for (int k = 0; k < 4; k++)
            {
                int kn = (k + 1) & 3;
                int m0 = masks[k];
                int m1 = masks[kn];

                q[0] = outerCornerVid[m0];
                q[1] = outerCornerVid[m1];
                q[2] = openVids[kn];
                q[3] = openVids[k];
                builder.AddFace(q, opId, materialId: f.MaterialId);
                sourceFaces.Add(fi);

                q[0] = openVids[k];
                q[1] = openVids[kn];
                q[2] = innerCornerVid[m1];
                q[3] = innerCornerVid[m0];
                builder.AddFace(q, opId, materialId: f.MaterialId);
                sourceFaces.Add(fi);
            }
        }

        return new BoxFrame(builder.Build(), sourceFaces.MoveToImmutable());
    }

    public static SharpBoxGrid BuildSharpBoxGrid(PolyMesh mesh, int depth, double fill, uint opId = 1)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (depth is < 1 or > 7)
        {
            throw new ArgumentOutOfRangeException(
                nameof(depth), depth, $"sharp_box_grid: depth must be in 1..=7 (got {depth}).");
        }

        if (!double.IsFinite(fill) || fill <= 0.0 || fill >= 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(fill), fill, $"sharp_box_grid: fill must be finite and strictly between 0 and 1 (got {fill}).");
        }

        ValidBox vbox = ValidateAxisAlignedBox(mesh, "sharp_box_grid");
        Vec3 sz = vbox.Bounds.Size;
        Vec3 center = vbox.Bounds.Center;
        double maxDim = System.Math.Max(sz.X, System.Math.Max(sz.Y, sz.Z));
        double h = maxDim / (fill * (1 << depth));

        double[] xs = AxisStops(center.X, sz.X, h, fill, "X");
        double[] ys = AxisStops(center.Y, sz.Y, h, fill, "Y");
        double[] zs = AxisStops(center.Z, sz.Z, h, fill, "Z");
        int nx = xs.Length - 1;
        int ny = ys.Length - 1;
        int nz = zs.Length - 1;

        var builder = new PolyMeshBuilder
        {
            SmoothAngleDeg = mesh.SmoothAngleDeg,
            WeightedNormals = mesh.WeightedNormals,
        };
        foreach (MaterialDescriptor mat in mesh.Materials)
        {
            builder.AddMaterial(mat);
        }

        var vidMap = new Dictionary<(long, long, long), int>(LongTripleComparer.Instance);
        int GetVid(int ix, int iy, int iz)
        {
            var key = ((long)ix, (long)iy, (long)iz);
            if (vidMap.TryGetValue(key, out int vid))
            {
                return vid;
            }

            vid = builder.AddVertex(new Vec3(xs[ix], ys[iy], zs[iz]));
            vidMap[key] = vid;
            return vid;
        }

        var sourceFaces = ImmutableArray.CreateBuilder<int>(2 * ((nx * ny) + (nx * nz) + (ny * nz)));
        int[] q = new int[4];

        void EmitQuad(int ax, int ay, int az, int bx, int by, int bz, int cx, int cy, int cz, int dx, int dy, int dz, int panelId)
        {
            q[0] = GetVid(ax, ay, az);
            q[1] = GetVid(bx, by, bz);
            q[2] = GetVid(cx, cy, cz);
            q[3] = GetVid(dx, dy, dz);
            int srcFi = vbox.PanelSource[panelId];
            builder.AddFace(q, opId, materialId: mesh.Faces[srcFi].MaterialId);
            sourceFaces.Add(srcFi);
        }

        for (int iy = 0; iy < ny; iy++)
        {
            for (int iz = 0; iz < nz; iz++)
            {
                EmitQuad(0, iy, iz, 0, iy, iz + 1, 0, iy + 1, iz + 1, 0, iy + 1, iz, 0);
            }
        }

        for (int iy = 0; iy < ny; iy++)
        {
            for (int iz = 0; iz < nz; iz++)
            {
                EmitQuad(nx, iy, iz, nx, iy + 1, iz, nx, iy + 1, iz + 1, nx, iy, iz + 1, 1);
            }
        }

        for (int ix = 0; ix < nx; ix++)
        {
            for (int iz = 0; iz < nz; iz++)
            {
                EmitQuad(ix, 0, iz, ix + 1, 0, iz, ix + 1, 0, iz + 1, ix, 0, iz + 1, 2);
            }
        }

        for (int ix = 0; ix < nx; ix++)
        {
            for (int iz = 0; iz < nz; iz++)
            {
                EmitQuad(ix, ny, iz, ix, ny, iz + 1, ix + 1, ny, iz + 1, ix + 1, ny, iz, 3);
            }
        }

        for (int ix = 0; ix < nx; ix++)
        {
            for (int iy = 0; iy < ny; iy++)
            {
                EmitQuad(ix, iy, 0, ix, iy + 1, 0, ix + 1, iy + 1, 0, ix + 1, iy, 0, 4);
            }
        }

        for (int ix = 0; ix < nx; ix++)
        {
            for (int iy = 0; iy < ny; iy++)
            {
                EmitQuad(ix, iy, nz, ix + 1, iy, nz, ix + 1, iy + 1, nz, ix, iy + 1, nz, 5);
            }
        }

        return new SharpBoxGrid(builder.Build(), sourceFaces.MoveToImmutable());
    }

    private static double[] AxisStops(double c, double extent, double h, double fill, string label)
    {
        double half = extent * 0.5;
        double ratio = half / h;
        double nearest = System.Math.Round(ratio);
        if (System.Math.Abs(ratio - nearest) <= 1e-9)
        {
            throw new InvalidOperationException(
                $"sharp_box_grid: {label} box boundary lies on a lattice sample (fill={fill}).");
        }

        int m = (int)System.Math.Floor(ratio);
        double[] stops = new double[(2 * m) + 2];
        stops[0] = c - half;
        for (int i = 1; i <= 2 * m; i++)
        {
            stops[i] = c + (((i - m) - 0.5) * h);
        }

        stops[^1] = c + half;
        return stops;
    }

    private static ValidBox ValidateAxisAlignedBox(PolyMesh mesh, string caller)
    {
        if (mesh.Vertices.Length != 8 || mesh.Faces.Length != 6)
        {
            throw new InvalidOperationException(
                $"{caller}: expected an 8-vertex, 6-face axis-aligned box (got V={mesh.Vertices.Length}, F={mesh.Faces.Length}).");
        }

        Aabb bb = mesh.Bounds;
        Vec3 sz = bb.Size;
        double minSide = System.Math.Min(sz.X, System.Math.Min(sz.Y, sz.Z));
        if (!sz.IsFinite || minSide <= 1e-12)
        {
            throw new InvalidOperationException($"{caller}: degenerate box extents.");
        }

        double tol = System.Math.Max(sz.Length * 1e-7, 1e-10);
        int[] vertCorner = new int[8];
        bool[] cornerSeen = new bool[8];

        for (int vi = 0; vi < 8; vi++)
        {
            Vec3 p = mesh.Vertices[vi];
            int bx = System.Math.Abs(p.X - bb.Min.X) <= tol ? 0
                : System.Math.Abs(p.X - bb.Max.X) <= tol ? 1
                : throw new InvalidOperationException($"{caller}: vertex does not lie on axis-aligned box corners.");
            int by = System.Math.Abs(p.Y - bb.Min.Y) <= tol ? 0
                : System.Math.Abs(p.Y - bb.Max.Y) <= tol ? 2
                : throw new InvalidOperationException($"{caller}: vertex does not lie on axis-aligned box corners.");
            int bz = System.Math.Abs(p.Z - bb.Min.Z) <= tol ? 0
                : System.Math.Abs(p.Z - bb.Max.Z) <= tol ? 4
                : throw new InvalidOperationException($"{caller}: vertex does not lie on axis-aligned box corners.");

            int mask = bx | by | bz;
            if (cornerSeen[mask])
            {
                throw new InvalidOperationException($"{caller}: duplicate box corner vertex.");
            }

            cornerSeen[mask] = true;
            vertCorner[vi] = mask;
        }

        bool[] panelSeen = new bool[6];
        Vec3[] panelNormals = new Vec3[6];
        int[] panelSource = new int[6];
        Vec3 center = bb.Center;

        for (int fi = 0; fi < 6; fi++)
        {
            Face f = mesh.Faces[fi];
            if (f.VertexCount != 4)
            {
                throw new InvalidOperationException($"{caller}: face {fi} is not a quad.");
            }

            int m0 = vertCorner[f.VertexIndices[0]];
            int m1 = vertCorner[f.VertexIndices[1]];
            int m2 = vertCorner[f.VertexIndices[2]];
            int m3 = vertCorner[f.VertexIndices[3]];
            int allAnd = m0 & m1 & m2 & m3;
            int allOr = m0 | m1 | m2 | m3;

            int panelId = -1;
            int axisIdx = -1;
            double sign = 0.0;
            for (int bitIdx = 0; bitIdx < 3; bitIdx++)
            {
                int bit = 1 << bitIdx;
                if ((allAnd & bit) != 0)
                {
                    panelId = (bitIdx * 2) + 1;
                    axisIdx = bitIdx;
                    sign = 1.0;
                    break;
                }

                if ((allOr & bit) == 0)
                {
                    panelId = bitIdx * 2;
                    axisIdx = bitIdx;
                    sign = -1.0;
                    break;
                }
            }

            if (panelId < 0)
            {
                throw new InvalidOperationException($"{caller}: face {fi} is not aligned with a box face.");
            }

            if (panelSeen[panelId])
            {
                throw new InvalidOperationException($"{caller}: duplicate box panel.");
            }

            panelSeen[panelId] = true;
            panelSource[panelId] = fi;

            Vec3 expectedN = axisIdx switch
            {
                0 => new Vec3(sign, 0.0, 0.0),
                1 => new Vec3(0.0, sign, 0.0),
                _ => new Vec3(0.0, 0.0, sign),
            };

            Vec3 fnrm = ComputeFaceNormal(mesh, f);
            if (fnrm.LengthSquared <= 1e-12 || fnrm.Normalized().Dot(expectedN) < 1.0 - 1e-6)
            {
                throw new InvalidOperationException($"{caller}: face {fi} is not an outward-oriented box panel.");
            }

            int[] masks = [m0, m1, m2, m3];
            for (int k = 0; k < 4; k++)
            {
                if (System.Numerics.BitOperations.PopCount((uint)(masks[k] ^ masks[(k + 1) & 3])) != 1)
                {
                    throw new InvalidOperationException($"{caller}: face {fi} has non-perimeter corner order.");
                }
            }

            Vec3 fcenter = (mesh.Vertices[f.VertexIndices[0]]
                + mesh.Vertices[f.VertexIndices[1]]
                + mesh.Vertices[f.VertexIndices[2]]
                + mesh.Vertices[f.VertexIndices[3]]) * 0.25;
            if ((fcenter - center).Dot(expectedN) <= 0.0)
            {
                throw new InvalidOperationException($"{caller}: face {fi} faces inward.");
            }

            panelNormals[fi] = expectedN;
        }

        return new ValidBox(bb, vertCorner, panelNormals, panelSource);
    }

    private static Vec3 ComputeFaceNormal(PolyMesh mesh, Face f)
    {
        Vec3 p0 = mesh.Vertices[f.VertexIndices[0]];
        Vec3 acc = Vec3.Zero;
        for (int i = 1; i < f.VertexCount - 1; i++)
        {
            Vec3 e1 = mesh.Vertices[f.VertexIndices[i]] - p0;
            Vec3 e2 = mesh.Vertices[f.VertexIndices[i + 1]] - p0;
            acc += e1.Cross(e2);
        }

        return acc;
    }
}
