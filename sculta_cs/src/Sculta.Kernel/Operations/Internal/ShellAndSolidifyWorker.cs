using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Sculta.Kernel.Boolean;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations.Internal;

/// <summary>
/// Shell subtracts a scaled cavity through CSG. Solidify is a true normal-offset
/// modifier using angle-weighted vertex pseudonormals and even-thickness miter
/// clamping [1.0, 2.2], supporting concave shapes and open-top rim bridging.
/// </summary>
internal static class ShellAndSolidifyWorker
{
    public static PolyMesh Shell(
        PolyMesh mesh,
        double thickness,
        bool openTop,
        uint opId,
        IBooleanEngine booleanEngine)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("shell: empty mesh.");
        }

        if (!double.IsFinite(thickness) || thickness <= 1e-9)
        {
            throw new ArgumentOutOfRangeException(nameof(thickness), "shell thickness must be positive.");
        }

        Aabb bb = mesh.Bounds;
        Vec3 sz = bb.Size;
        double sx = (sz.X - (2.0 * thickness)) / System.Math.Max(sz.X, 1e-9);
        double sy = (sz.Y - (2.0 * thickness)) / System.Math.Max(sz.Y, 1e-9);

        if (sx <= 0.01 || sy <= 0.01)
        {
            throw new InvalidOperationException("shell thickness exceeds part XY dimensions.");
        }

        double szScale;
        double zShift;
        if (openTop)
        {
            if (thickness >= sz.Z * 0.99)
            {
                throw new InvalidOperationException("shell thickness exceeds part height.");
            }

            double extraTop = System.Math.Max(thickness, sz.Z * 0.1);
            double innerH = (sz.Z - thickness) + extraTop;
            szScale = innerH / System.Math.Max(sz.Z, 1e-9);
            double innerCenterZ = (bb.Min.Z + thickness) + (innerH * 0.5);
            zShift = innerCenterZ - bb.Center.Z;
        }
        else
        {
            szScale = (sz.Z - (2.0 * thickness)) / System.Math.Max(sz.Z, 1e-9);
            if (szScale <= 0.01)
            {
                throw new InvalidOperationException("shell thickness exceeds half of part height.");
            }

            zShift = 0.0;
        }

        Vec3 center = bb.Center;
        Transform3D toOrigin = Transform3D.FromTranslation(-center);
        Transform3D scale = Transform3D.FromScale(sx, sy, szScale);
        Transform3D back = Transform3D.FromTranslation(center + new Vec3(0.0, 0.0, zShift));
        Transform3D cavityTransform = Transform3D.Compose(back, Transform3D.Compose(scale, toOrigin));

        PolyMesh cavity = mesh.Transform(cavityTransform);
        return booleanEngine.Apply(mesh, cavity, BoolOp.Difference, opId);
    }

    public static PolyMesh Solidify(
        PolyMesh mesh,
        double thickness,
        double offset,
        bool openTop,
        uint opId)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            throw new InvalidOperationException("solidify: empty mesh.");
        }

        if (!double.IsFinite(thickness) || System.Math.Abs(thickness) < 1e-9)
        {
            throw new ArgumentOutOfRangeException(nameof(thickness), "solidify thickness must be finite and non-zero.");
        }

        if (!double.IsFinite(offset))
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "solidify offset must be finite.");
        }

        Aabb bb = mesh.Bounds;
        double zTol = System.Math.Max(1e-4 * bb.Size.Z, 1e-9);

        var keepFaces = new List<int>(mesh.Faces.Length);
        int skippedTop = 0;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            if (openTop)
            {
                Face f = mesh.Faces[fi];
                Vec3 n = mesh.ComputeFaceNormal(fi);
                double zSum = 0.0;
                bool allAtTop = true;
                for (int k = 0; k < f.VertexCount; k++)
                {
                    double vz = mesh.Vertices[f.VertexIndices[k]].Z;
                    zSum += vz;
                    if (System.Math.Abs(vz - bb.Max.Z) >= zTol)
                    {
                        allAtTop = false;
                    }
                }

                double zAvg = zSum / System.Math.Max(1, f.VertexCount);
                if ((n.Z > 0.85 && System.Math.Abs(zAvg - bb.Max.Z) < zTol) ||
                    (n.LengthSquared < 1e-12 && allAtTop))
                {
                    skippedTop++;
                    continue;
                }
            }

            keepFaces.Add(fi);
        }

        if (openTop && skippedTop == 0)
        {
            throw new InvalidOperationException(
                "solidify: openTop=true found no flat top face to open (cut a flat top first or pass openTop=false).");
        }

        if (keepFaces.Count == 0)
        {
            throw new InvalidOperationException("solidify: no faces left after removing top.");
        }

        int nv = mesh.Vertices.Length;
        var vertNormals = new Vec3[nv];
        var vertFaceNormals = new List<Vec3>[nv];

        for (int i = 0; i < keepFaces.Count; i++)
        {
            int fi = keepFaces[i];
            Face f = mesh.Faces[fi];
            Vec3 fn = mesh.ComputeFaceNormal(fi);
            if (fn.LengthSquared < 1e-12)
            {
                continue;
            }

            int k = f.VertexCount;
            for (int ci = 0; ci < k; ci++)
            {
                int vi = f.VertexIndices[ci];
                Vec3 p = mesh.Vertices[vi];
                Vec3 prev = mesh.Vertices[f.VertexIndices[(ci + k - 1) % k]];
                Vec3 next = mesh.Vertices[f.VertexIndices[(ci + 1) % k]];
                Vec3 e1 = (prev - p).Normalized();
                Vec3 e2 = (next - p).Normalized();
                double angle = System.Math.Max(
                    System.Math.Acos(System.Math.Clamp(e1.Dot(e2), -1.0, 1.0)),
                    1e-4);

                vertNormals[vi] += fn * angle;
                vertFaceNormals[vi] ??= new List<Vec3>(4);
                vertFaceNormals[vi].Add(fn);
            }
        }

        var vertDisp = new Vec3[nv];
        for (int vi = 0; vi < nv; vi++)
        {
            Vec3 n = vertNormals[vi].Normalized();
            if (n.LengthSquared < 1e-12 || vertFaceNormals[vi] is null)
            {
                continue;
            }

            double minDot = 1.0;
            var incident = vertFaceNormals[vi];
            for (int j = 0; j < incident.Count; j++)
            {
                double d = n.Dot(incident[j]);
                if (d > 0.1 && d < minDot)
                {
                    minDot = d;
                }
            }

            double miter = System.Math.Clamp(1.0 / System.Math.Max(minDot, 0.45), 1.0, 2.2);
            vertDisp[vi] = n * (thickness * miter);
        }

        double clampedOffset = System.Math.Clamp(offset, -1.0, 1.0);
        double outerFac = (clampedOffset + 1.0) * 0.5;
        double innerFac = (clampedOffset - 1.0) * 0.5;

        var builder = PolyMeshBuilder.FromTemplate(mesh);
        int[] outerMap = new int[nv];
        int[] innerMap = new int[nv];
        Array.Fill(outerMap, -1);
        Array.Fill(innerMap, -1);

        bool[] usedVert = new bool[nv];
        for (int i = 0; i < keepFaces.Count; i++)
        {
            var fv = mesh.Faces[keepFaces[i]].VertexIndices;
            for (int k = 0; k < fv.Length; k++)
            {
                usedVert[fv[k]] = true;
            }
        }

        var outPositions = new Vec3[nv];
        var inPositions = new Vec3[nv];
        for (int vi = 0; vi < nv; vi++)
        {
            if (!usedVert[vi])
            {
                continue;
            }

            Vec3 pOut = mesh.Vertices[vi] + (vertDisp[vi] * outerFac);
            Vec3 pIn = mesh.Vertices[vi] + (vertDisp[vi] * innerFac);
            outPositions[vi] = pOut;
            inPositions[vi] = pIn;
            outerMap[vi] = builder.AddVertex(pOut);
            innerMap[vi] = builder.AddVertex(pIn);
        }

        ulong nextLineage = mesh.NextLineage;
        var directedEdges = new List<(ulong Packed, int A, int B, ushort MaterialId)>(keepFaces.Count * 4);

        for (int i = 0; i < keepFaces.Count; i++)
        {
            int fi = keepFaces[i];
            Face f = mesh.Faces[fi];
            int k = f.VertexCount;

            var ov = ImmutableArray.CreateBuilder<int>(k);
            var iv = ImmutableArray.CreateBuilder<int>(k);
            for (int ci = 0; ci < k; ci++)
            {
                ov.Add(outerMap[f.VertexIndices[ci]]);
            }

            for (int ci = k - 1; ci >= 0; ci--)
            {
                iv.Add(innerMap[f.VertexIndices[ci]]);
            }

            Vec3 origN = mesh.ComputeFaceNormal(fi);
            if (origN.LengthSquared > 1e-12)
            {
                Vec3 outN = ComputePolygonNormal(outPositions, f.VertexIndices, reversed: false);
                Vec3 inN = ComputePolygonNormal(inPositions, f.VertexIndices, reversed: true);

                if (outN.Dot(origN) <= 1e-4)
                {
                    throw new InvalidOperationException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"solidify thickness ({thickness:G6}) inverts outer offset faces; reduce thickness."));
                }

                if (inN.LengthSquared > 1e-12 && (-inN).Dot(origN) <= 1e-4)
                {
                    throw new InvalidOperationException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"solidify thickness ({thickness:G6}) inverts inner offset faces / self-intersects; reduce thickness."));
                }
            }

            builder.AddRawFace(new Face(
                ov.MoveToImmutable(),
                new LineageId(nextLineage++),
                opId,
                f.MaterialId,
                MeshBuilderHelpers.AppendTag(f.Tags, "outer")));

            builder.AddRawFace(new Face(
                iv.MoveToImmutable(),
                new LineageId(nextLineage++),
                opId,
                f.MaterialId,
                ["cavity"]));

            for (int ci = 0; ci < k; ci++)
            {
                int a = f.VertexIndices[ci];
                int b = f.VertexIndices[(ci + 1) % k];
                directedEdges.Add((EdgeKey.DirectedPacked(a, b), a, b, f.MaterialId));
            }
        }

        directedEdges.Sort(static (x, y) => x.Packed.CompareTo(y.Packed));
        int idx = 0;
        while (idx < directedEdges.Count)
        {
            ulong curBase = EdgeKey.UndirectedBase(directedEdges[idx].Packed);
            int runEnd = idx + 1;
            while (runEnd < directedEdges.Count &&
                   EdgeKey.UndirectedBase(directedEdges[runEnd].Packed) == curBase)
            {
                runEnd++;
            }

            if (runEnd - idx == 1)
            {
                int a = directedEdges[idx].A;
                int b = directedEdges[idx].B;
                ushort matId = directedEdges[idx].MaterialId;

                int oa = outerMap[a];
                int ob = outerMap[b];
                int ib = innerMap[b];
                int ia = innerMap[a];

                builder.AddRawFace(new Face(
                    [ob, oa, ia, ib],
                    new LineageId(nextLineage++),
                    opId,
                    matId,
                    ["rim"]));
            }

            idx = runEnd;
        }

        return MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
    }

    private static Vec3 ComputePolygonNormal(
        Vec3[] positions,
        ImmutableArray<int> vertexIndices,
        bool reversed)
    {
        int n = vertexIndices.Length;
        if (n < 3)
        {
            return Vec3.Zero;
        }

        double nx = 0.0, ny = 0.0, nz = 0.0;
        for (int i = 0; i < n; i++)
        {
            int idxA = reversed ? vertexIndices[n - 1 - i] : vertexIndices[i];
            int idxB = reversed ? vertexIndices[n - 1 - ((i + 1) % n)] : vertexIndices[(i + 1) % n];
            Vec3 curr = positions[idxA];
            Vec3 next = positions[idxB];
            nx += (curr.Y - next.Y) * (curr.Z + next.Z);
            ny += (curr.Z - next.Z) * (curr.X + next.X);
            nz += (curr.X - next.X) * (curr.Y + next.Y);
        }

        return new Vec3(nx, ny, nz).Normalized();
    }
}
