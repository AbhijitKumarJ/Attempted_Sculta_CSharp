using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations.Internal;

/// <summary>
/// Shared internal helpers for material-preserving mesh concatenation,
/// outward-winding verification, and 2D polygon insetting.
/// </summary>
internal static class MeshBuilderHelpers
{
    public static double Hypot(double x, double y) => System.Math.Sqrt((x * x) + (y * y));

    public static double ComputeSignedVolume(PolyMesh mesh)
    {
        double sum = 0.0;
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
                sum += v0.Dot(v1.Cross(v2));
            }
        }

        return sum / 6.0;
    }

    public static PolyMesh EnsureOutwardWinding(PolyMesh mesh)
    {
        if (mesh.IsEmpty || ComputeSignedVolume(mesh) >= 0.0)
        {
            return mesh;
        }

        PolyMeshBuilder b = PolyMeshBuilder.FromTemplate(mesh);
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            b.AddVertex(mesh.Vertices[i]);
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face f = mesh.Faces[fi];
            var rev = ImmutableArray.CreateBuilder<int>(f.VertexCount);
            for (int k = f.VertexCount - 1; k >= 0; k--)
            {
                rev.Add(f.VertexIndices[k]);
            }

            ImmutableArray<UvCoord> uvs = f.Uvs;
            if (f.HasUvs)
            {
                var revUvs = ImmutableArray.CreateBuilder<UvCoord>(uvs.Length);
                for (int k = uvs.Length - 1; k >= 0; k--)
                {
                    revUvs.Add(uvs[k]);
                }

                uvs = revUvs.MoveToImmutable();
            }

            b.AddRawFace(f with { VertexIndices = rev.MoveToImmutable(), Uvs = uvs });
        }

        return b.Build();
    }

    public static void AppendMeshWithExtraTag(PolyMeshBuilder target, PolyMesh source, string? extraTag = null)
    {
        if (source.IsEmpty)
        {
            return;
        }

        int vertOffset = target.AddVertex(source.Vertices[0]);
        for (int i = 1; i < source.Vertices.Length; i++)
        {
            target.AddVertex(source.Vertices[i]);
        }

        for (int fi = 0; fi < source.Faces.Length; fi++)
        {
            Face f = source.Faces[fi];
            var shifted = ImmutableArray.CreateBuilder<int>(f.VertexCount);
            for (int k = 0; k < f.VertexCount; k++)
            {
                shifted.Add(f.VertexIndices[k] + vertOffset);
            }

            ImmutableArray<string> tags = f.Tags;
            if (!string.IsNullOrEmpty(extraTag) && !f.HasTag(extraTag))
            {
                tags = tags.IsDefaultOrEmpty ? [extraTag] : tags.Add(extraTag);
            }

            target.AddRawFace(f with { VertexIndices = shifted.MoveToImmutable(), Tags = tags });
        }
    }

    public static PolyMesh CombineMeshes(PolyMesh first, PolyMesh second)
    {
        if (first.IsEmpty)
        {
            return second;
        }

        if (second.IsEmpty)
        {
            return first;
        }

        PolyMeshBuilder b = PolyMeshBuilder.FromMesh(first);
        AppendMeshWithExtraTag(b, second);
        return b.Build();
    }

    public static double ComputePolygonArea2D(ReadOnlySpan<(double X, double Y)> poly)
    {
        double sum = 0.0;
        for (int i = 0; i < poly.Length; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Length];
            sum += (a.X * b.Y) - (b.X * a.Y);
        }

        return 0.5 * sum;
    }

    public static double MaxSafePolygonInset(ReadOnlySpan<(double X, double Y)> ccwPoly)
    {
        int n = ccwPoly.Length;
        if (n < 3)
        {
            return 0.0;
        }

        double cx = 0.0, cy = 0.0;
        for (int i = 0; i < n; i++)
        {
            cx += ccwPoly[i].X;
            cy += ccwPoly[i].Y;
        }

        cx /= n;
        cy /= n;

        double minDist = double.PositiveInfinity;
        for (int i = 0; i < n; i++)
        {
            var a = ccwPoly[i];
            var b = ccwPoly[(i + 1) % n];
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double len = System.Math.Sqrt((dx * dx) + (dy * dy));
            if (len <= 1e-12)
            {
                continue;
            }

            double distToCenter = (((cx - a.X) * -dy) + ((cy - a.Y) * dx)) / len;
            if (distToCenter > 0.0 && distToCenter < minDist)
            {
                minDist = distToCenter;
            }
        }

        return double.IsFinite(minDist) ? minDist * 0.85 : 0.0;
    }

    public static (double X, double Y)[] InsetCcwPolygon(ReadOnlySpan<(double X, double Y)> ccwPoly, double amount)
    {
        int n = ccwPoly.Length;
        var result = new (double X, double Y)[n];
        if (System.Math.Abs(amount) <= 1e-12)
        {
            for (int i = 0; i < n; i++)
            {
                result[i] = ccwPoly[i];
            }

            return result;
        }

        for (int i = 0; i < n; i++)
        {
            var pPrev = ccwPoly[(i - 1 + n) % n];
            var pCurr = ccwPoly[i];
            var pNext = ccwPoly[(i + 1) % n];

            double d1x = pCurr.X - pPrev.X, d1y = pCurr.Y - pPrev.Y;
            double l1 = System.Math.Sqrt((d1x * d1x) + (d1y * d1y));
            double d2x = pNext.X - pCurr.X, d2y = pNext.Y - pCurr.Y;
            double l2 = System.Math.Sqrt((d2x * d2x) + (d2y * d2y));

            if (l1 <= 1e-12 || l2 <= 1e-12)
            {
                result[i] = pCurr;
                continue;
            }

            double n1x = -d1y / l1, n1y = d1x / l1;
            double n2x = -d2y / l2, n2y = d2x / l2;

            double u1x = d1x / l1, u1y = d1y / l1;
            double u2x = d2x / l2, u2y = d2y / l2;
            double det = (u1x * u2y) - (u1y * u2x);

            if (System.Math.Abs(det) < 1e-9)
            {
                result[i] = (pCurr.X + (amount * n1x), pCurr.Y + (amount * n1y));
            }
            else
            {
                double ax = pCurr.X + (amount * n1x);
                double ay = pCurr.Y + (amount * n1y);
                double bx = pCurr.X + (amount * n2x);
                double by = pCurr.Y + (amount * n2y);
                double rx = bx - ax, ry = by - ay;
                double t = ((rx * u2y) - (ry * u2x)) / det;
                result[i] = (ax + (t * u1x), ay + (t * u1y));
            }
        }

        return result;
    }

    public static ImmutableArray<string> AppendTag(ImmutableArray<string> existing, string tag)
    {
        if (existing.IsDefaultOrEmpty)
        {
            return [tag];
        }

        for (int i = 0; i < existing.Length; i++)
        {
            if (string.Equals(existing[i], tag, StringComparison.Ordinal))
            {
                return existing;
            }
        }

        return existing.Add(tag);
    }
}
