using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

/// <summary>
/// Watertight thickened 3D parametric surface built from a rectangular grid of
/// points: an open-edged cloth/panel patch sealed along all four rims, or a
/// seamlessly wrapped mantle when the U direction is closed.
/// </summary>
internal static class SheetBuilder
{
    private const int MaxGridPoints = 65_536;

    public static PolyMesh Build(
        ReadOnlySpan<ReadOnlyMemory<Vec3>> grid,
        double thickness,
        bool wrapU,
        uint opId)
    {
        int rows = grid.Length;
        if (rows < 2)
        {
            throw new ArgumentException("sheet requires at least 2 rows of 3D points.", nameof(grid));
        }

        int cols = grid[0].Length;
        int minCols = wrapU ? 3 : 2;
        if (cols < minCols)
        {
            throw new ArgumentException(
                $"sheet requires at least {minCols} columns per row (got {cols}).", nameof(grid));
        }

        if ((long)rows * cols > MaxGridPoints)
        {
            throw new ArgumentException(
                $"sheet grid too large ({rows}x{cols} > {MaxGridPoints} vertices).", nameof(grid));
        }

        for (int r = 0; r < rows; r++)
        {
            ReadOnlySpan<Vec3> row = grid[r].Span;
            if (row.Length != cols)
            {
                throw new ArgumentException(
                    $"sheet row {r} has {row.Length} points, expected uniform {cols}.", nameof(grid));
            }

            for (int c = 0; c < row.Length; c++)
            {
                Vec3 p = row[c];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))
                {
                    throw new ArgumentException("sheet grid contains non-finite coordinates.", nameof(grid));
                }
            }
        }

        if (!double.IsFinite(thickness) || thickness <= 1e-6)
        {
            throw new ArgumentOutOfRangeException(
                nameof(thickness), thickness, "sheet thickness must be finite and > 0.");
        }

        int nU = wrapU ? cols : cols - 1;
        var normals = new Vec3[rows, cols];

        for (int r = 0; r < rows - 1; r++)
        {
            for (int c = 0; c < nU; c++)
            {
                int cn = (c + 1) % cols;
                Vec3 p00 = grid[r].Span[c];
                Vec3 p01 = grid[r].Span[cn];
                Vec3 p11 = grid[r + 1].Span[cn];
                Vec3 p10 = grid[r + 1].Span[c];
                Vec3 qn = (p01 - p00).Cross(p11 - p00) + (p11 - p00).Cross(p10 - p00);
                if (qn.LengthSquared > 1e-24)
                {
                    normals[r, c] += qn;
                    normals[r, cn] += qn;
                    normals[r + 1, cn] += qn;
                    normals[r + 1, c] += qn;
                }
            }
        }

        Vec3 anyValidNormal = Vec3.UnitZ;
        bool found = false;
        for (int r = 0; r < rows && !found; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                if (normals[r, c].LengthSquared > 1e-24)
                {
                    anyValidNormal = normals[r, c].Normalized();
                    found = true;
                    break;
                }
            }
        }

        double halfT = 0.5 * thickness;
        var builder = new PolyMeshBuilder(rows * cols * 2, (rows - 1) * nU * 2 + (nU * 2) + ((wrapU ? 0 : rows - 1) * 2));
        var front = new int[rows, cols];
        var back = new int[rows, cols];

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                Vec3 normal;
                if (normals[r, c].LengthSquared > 1e-24)
                {
                    normal = normals[r, c].Normalized();
                }
                else
                {
                    Vec3 fallback = Vec3.Zero;
                    ReadOnlySpan<(int Dr, int Dc)> neighbours =
                    [
                        (-1, 0), (1, 0), (0, -1), (0, 1),
                    ];

                    for (int k = 0; k < neighbours.Length; k++)
                    {
                        int nr = r + neighbours[k].Dr;
                        int nc = c + neighbours[k].Dc;
                        if (nr >= 0 && nr < rows && nc >= 0 && nc < cols &&
                            normals[nr, nc].LengthSquared > 1e-24)
                        {
                            fallback += normals[nr, nc].Normalized();
                        }
                    }

                    normal = fallback.LengthSquared > 1e-24 ? fallback.Normalized() : anyValidNormal;
                }

                Vec3 p = grid[r].Span[c];
                front[r, c] = builder.AddVertex(p + (normal * halfT));
                back[r, c] = builder.AddVertex(p - (normal * halfT));
            }
        }

        for (int r = 0; r < rows - 1; r++)
        {
            for (int c = 0; c < nU; c++)
            {
                int cn = (c + 1) % cols;
                builder.AddFace([front[r, c], front[r, cn], front[r + 1, cn], front[r + 1, c]], opId, tag: "front");
                builder.AddFace([back[r, c], back[r + 1, c], back[r + 1, cn], back[r, cn]], opId, tag: "back");
            }
        }

        int lastRow = rows - 1;
        for (int c = 0; c < nU; c++)
        {
            int cn = (c + 1) % cols;
            builder.AddFace([front[0, c], back[0, c], back[0, cn], front[0, cn]], opId, tag: "rim");
            builder.AddFace(
                [front[lastRow, c], front[lastRow, cn], back[lastRow, cn], back[lastRow, c]],
                opId,
                tag: "rim");
        }

        if (!wrapU)
        {
            int lastCol = cols - 1;
            for (int r = 0; r < rows - 1; r++)
            {
                builder.AddFace([front[r, 0], front[r + 1, 0], back[r + 1, 0], back[r, 0]], opId, tag: "rim");
                builder.AddFace(
                    [front[r, lastCol], back[r, lastCol], back[r + 1, lastCol], front[r + 1, lastCol]],
                    opId,
                    tag: "rim");
            }
        }

        return MeshWinding.EnsureOutward(builder.Build());
    }
}
