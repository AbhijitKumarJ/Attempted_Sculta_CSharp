using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Importers;

internal static class ImportRepairHelper
{
    public static Vec3 ConvertFromYup(Vec3 p) => new(p.X, -p.Z, p.Y);

    public static bool IsFinite(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    /// <summary>
    /// Welds coincident vertices using scale-adaptive integer quantization, filters degenerate faces,
    /// and flips winding if a closed mesh has negative signed volume.
    /// </summary>
    public static PolyMesh FinalizeImportedMesh(
        IReadOnlyList<Vec3> rawVertices,
        IReadOnlyList<ImportedFace> rawFaces,
        IReadOnlyList<MaterialDescriptor>? materials,
        MeshImportOptions options,
        string sourceTag)
    {
        if (rawVertices.Count == 0 || rawFaces.Count == 0)
        {
            throw new InvalidDataException($"Imported {sourceTag} mesh contains no valid geometry.");
        }

        ImportLimits.ValidateFaceCount(rawFaces.Count, sourceTag);

        // 1. Validate finite coordinates and compute AABB diagonal for scale-adaptive welding
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;

        for (int i = 0; i < rawVertices.Count; i++)
        {
            Vec3 v = rawVertices[i];
            if (!IsFinite(v))
            {
                throw new InvalidDataException($"Imported {sourceTag} mesh contains non-finite vertex coordinate at index {i}.");
            }

            if (v.X < minX) minX = v.X;
            if (v.Y < minY) minY = v.Y;
            if (v.Z < minZ) minZ = v.Z;
            if (v.X > maxX) maxX = v.X;
            if (v.Y > maxY) maxY = v.Y;
            if (v.Z > maxZ) maxZ = v.Z;
        }

        double dx = maxX - minX;
        double dy = maxY - minY;
        double dz = maxZ - minZ;
        double diag = Math.Max(Math.Sqrt(dx * dx + dy * dy + dz * dz), 1e-6);

        // 2. Deterministic vertex welding (or 1:1 copy if disabled)
        var weldedVertices = new List<Vec3>(rawVertices.Count);
        var remap = new int[rawVertices.Count];

        if (options.WeldVertices)
        {
            double invEps = 1e6 / diag;
            var weldMap = new Dictionary<(long X, long Y, long Z), int>(rawVertices.Count);

            for (int i = 0; i < rawVertices.Count; i++)
            {
                Vec3 v = rawVertices[i];
                var key = (
                    (long)Math.Round(v.X * invEps),
                    (long)Math.Round(v.Y * invEps),
                    (long)Math.Round(v.Z * invEps));

                if (!weldMap.TryGetValue(key, out int idx))
                {
                    idx = weldedVertices.Count;
                    weldMap[key] = idx;
                    weldedVertices.Add(v);
                }

                remap[i] = idx;
            }
        }
        else
        {
            for (int i = 0; i < rawVertices.Count; i++)
            {
                remap[i] = i;
                weldedVertices.Add(rawVertices[i]);
            }
        }

        // 3. Remap faces, drop degenerate/collapsed polygons, and accumulate signed volume
        var cleanedFaces = new List<ImportedFace>(rawFaces.Count);
        double signedVol6 = 0.0;
        double areaTolSq = Math.Pow(diag * 1e-9, 4.0);

        for (int fi = 0; fi < rawFaces.Count; fi++)
        {
            ImportedFace f = rawFaces[fi];
            if (f.VertexIndices.Length < 3)
            {
                continue;
            }

            var newVerts = new List<int>(f.VertexIndices.Length);
            var newUvs = f.Uvs is not null ? new List<(double U, double V)>(f.VertexIndices.Length) : null;

            for (int k = 0; k < f.VertexIndices.Length; k++)
            {
                int mapped = remap[f.VertexIndices[k]];
                if (newVerts.Count > 0 && newVerts[^1] == mapped)
                {
                    continue;
                }

                newVerts.Add(mapped);
                if (newUvs is not null && f.Uvs is not null && k < f.Uvs.Length)
                {
                    newUvs.Add(f.Uvs[k]);
                }
            }

            if (newVerts.Count > 1 && newVerts[^1] == newVerts[0])
            {
                newVerts.RemoveAt(newVerts.Count - 1);
                if (newUvs is not null && newUvs.Count > 0)
                {
                    newUvs.RemoveAt(newUvs.Count - 1);
                }
            }

            if (newVerts.Count < 3)
            {
                continue;
            }

            // Compute polygon area vector via fan from vertex 0 to filter zero-area faces
            Vec3 p0 = weldedVertices[newVerts[0]];
            Vec3 areaVec = Vec3.Zero;
            for (int k = 1; k + 1 < newVerts.Count; k++)
            {
                Vec3 p1 = weldedVertices[newVerts[k]];
                Vec3 p2 = weldedVertices[newVerts[k + 1]];
                areaVec += (p1 - p0).Cross(p2 - p0);
                signedVol6 += p0.Dot(p1.Cross(p2));
            }

            if (areaVec.LengthSquared <= areaTolSq)
            {
                continue;
            }

            cleanedFaces.Add(new ImportedFace(
                newVerts.ToArray(),
                f.MaterialId,
                f.SmoothGroup,
                newUvs?.ToArray()));
        }

        if (cleanedFaces.Count == 0)
        {
            throw new InvalidDataException($"Imported {sourceTag} mesh had only degenerate faces.");
        }

        ImportLimits.ValidateFaceCount(cleanedFaces.Count, sourceTag);

        // 4. Repair inverted winding on closed meshes (check boundary edge count quickly via half-edge map)
        bool flipAll = false;
        if (options.RepairOutwardWinding && signedVol6 < -1e-12 * diag * diag * diag)
        {
            if (IsClosedMesh(cleanedFaces))
            {
                flipAll = true;
            }
        }

        // 5. Build immutable PolyMesh
        var builder = new PolyMeshBuilder();
        for (int i = 0; i < weldedVertices.Count; i++)
        {
            builder.AddVertex(weldedVertices[i]);
        }

        if (materials is not null)
        {
            for (int i = 0; i < materials.Count; i++)
            {
                builder.AddMaterial(materials[i]);
            }
        }

        for (int fi = 0; fi < cleanedFaces.Count; fi++)
        {
            ImportedFace f = cleanedFaces[fi];
            int[] verts = f.VertexIndices;
            (double U, double V)[]? uvs = f.Uvs;

            if (flipAll)
            {
                verts = (int[])verts.Clone();
                Array.Reverse(verts);
                if (uvs is not null)
                {
                    uvs = ((double U, double V)[])uvs.Clone();
                    Array.Reverse(uvs);
                }
            }

            ImmutableArray<UvCoord> cornerUvs = default;
            if (uvs is not null)
            {
                var uvBuilder = ImmutableArray.CreateBuilder<UvCoord>(uvs.Length);
                for (int k = 0; k < uvs.Length; k++)
                {
                    uvBuilder.Add(new UvCoord((float)uvs[k].U, (float)uvs[k].V));
                }

                cornerUvs = uvBuilder.MoveToImmutable();
            }

            builder.AddFace(
                verts,
                opId: options.OpId,
                tag: "imported",
                materialId: (ushort)f.MaterialId,
                uvs: cornerUvs);
        }

        return builder.Build();
    }

    private static bool IsClosedMesh(List<ImportedFace> faces)
    {
        var edgeCounts = new Dictionary<(int Lo, int Hi), int>(faces.Count * 2);
        for (int fi = 0; fi < faces.Count; fi++)
        {
            int[] verts = faces[fi].VertexIndices;
            int n = verts.Length;
            for (int k = 0; k < n; k++)
            {
                int a = verts[k];
                int b = verts[(k + 1) % n];
                var key = a < b ? (a, b) : (b, a);
                edgeCounts.TryGetValue(key, out int c);
                edgeCounts[key] = c + 1;
            }
        }

        foreach (int count in edgeCounts.Values)
        {
            if (count != 2)
            {
                return false;
            }
        }

        return edgeCounts.Count > 0;
    }
}

internal readonly record struct ImportedFace(
    int[] VertexIndices,
    int MaterialId,
    int SmoothGroup,
    (double U, double V)[]? Uvs);

