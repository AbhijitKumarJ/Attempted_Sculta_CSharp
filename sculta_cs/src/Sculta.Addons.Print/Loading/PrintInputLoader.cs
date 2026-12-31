using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using Sculta.Addons.Print.Units;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.IO.Importers;
using Sculta.Language;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Addons.Print.Loading;

public sealed record LoadedGeometry(
    string SourceLabel,
    bool IsFormaSource,
    UnitScale UnitScale,
    SortedDictionary<string, PolyMesh> PartsMm,
    PolyMesh MergedMm,
    LengthUnit? MeshUnit = null)
{
    public bool IsMultiPart => PartsMm.Count > 1;
}

public static class PrintInputLoader
{
    public static LoadedGeometry LoadFromPath(string path, UnitMode unitMode, bool strict = true)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw PrintException.InvalidMesh("Input path is empty.");
        }

        if (!File.Exists(path))
        {
            throw new PrintException(PrintErrorKind.Io, $"Input file not found: '{path}'.");
        }

        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".sculta" or ".pipe" or ".txt")
        {
            string script = File.ReadAllText(path);
            return LoadFormaScript(script, Path.GetFileName(path), unitMode, strict);
        }

        byte[] bytes = File.ReadAllBytes(path);
        return LoadExternalMeshBytes(bytes, ext, Path.GetFileName(path), unitMode);
    }

    public static LoadedGeometry LoadFormaScript(
        string script,
        string sourceLabel,
        UnitMode unitMode,
        bool strict = true)
    {
        if (string.IsNullOrWhiteSpace(script))
        {
            throw new PrintException(PrintErrorKind.Language, "Sculta script is empty.");
        }

        ModelingScene scene;
        try
        {
            scene = new ModelingScene(new ExecutionPolicy { StrictManifold = strict });
            var obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: strict);
            if (!obs.Ok)
            {
                throw new PrintException(PrintErrorKind.Language, obs.Text);
            }
        }
        catch (PrintException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PrintException(PrintErrorKind.Language, ex.Message, ex);
        }

        if (scene.PartNames.Count == 0)
        {
            throw PrintException.InvalidMesh("Evaluated Sculta script produced 0 parts.");
        }

        var rawParts = new SortedDictionary<string, PolyMesh>(StringComparer.Ordinal);
        Aabb combined = Aabb.Empty;

        foreach (string partName in scene.PartNames)
        {
            if (scene.TryGetPart(partName, out PolyMesh? mesh) && mesh is not null && mesh.Faces.Length > 0)
            {
                rawParts[partName] = mesh;
                combined = combined.Union(mesh.Bounds);
            }
        }

        if (rawParts.Count == 0)
        {
            throw PrintException.InvalidMesh("No non-empty parts found in evaluated Sculta scene.");
        }

        UnitScale scale = PrintUnitBridge.ResolveScale(
            combined,
            unitMode,
            isFormaSource: true,
            declaredSceneUnit: scene.Unit);

        SortedDictionary<string, PolyMesh> partsMm = PrintUnitBridge.ScalePartsToMm(rawParts, scale.ScaleToMm);
        PolyMesh mergedMm = MergeParts(partsMm);

        return new LoadedGeometry(sourceLabel, IsFormaSource: true, scale, partsMm, mergedMm, scene.Unit);
    }

    public static LoadedGeometry LoadExternalMeshBytes(
        ReadOnlySpan<byte> bytes,
        string extension,
        string sourceLabel,
        UnitMode unitMode)
    {
        if (bytes.IsEmpty)
        {
            throw PrintException.InvalidMesh($"Input '{sourceLabel}' is empty (0 bytes).");
        }

        PolyMesh mesh;
        try
        {
            mesh = MeshImporter.ImportBytes(bytes, extension);
        }
        catch (Exception ex)
        {
            throw PrintException.InvalidMesh($"Failed to parse '{sourceLabel}' ({extension}): {ex.Message}");
        }

        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw PrintException.InvalidMesh($"Imported mesh '{sourceLabel}' has no geometry.");
        }

        UnitScale scale = PrintUnitBridge.ResolveScale(mesh.Bounds, unitMode, isFormaSource: false);
        PolyMesh meshMm = PrintUnitBridge.ScaleMeshToMm(mesh, scale.ScaleToMm);
        string partName = Path.GetFileNameWithoutExtension(sourceLabel);
        if (string.IsNullOrWhiteSpace(partName))
        {
            partName = "part";
        }

        var partsMm = new SortedDictionary<string, PolyMesh>(StringComparer.Ordinal)
        {
            [partName] = meshMm,
        };

        return new LoadedGeometry(sourceLabel, IsFormaSource: false, scale, partsMm, meshMm, MeshUnit: null);
    }

    public static PolyMesh MergeParts(IReadOnlyDictionary<string, PolyMesh> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);

        if (parts.Count == 0)
        {
            throw PrintException.InvalidMesh("No parts supplied to merge.");
        }

        if (parts.Count == 1)
        {
            foreach (PolyMesh only in parts.Values)
            {
                return only;
            }
        }

        int totalVertices = 0;
        int totalFaces = 0;
        foreach (PolyMesh mesh in parts.Values)
        {
            totalVertices += mesh.Vertices.Length;
            totalFaces += mesh.Faces.Length;
        }

        var builder = new PolyMeshBuilder(totalVertices, totalFaces);
        var palette = new List<MaterialDescriptor>();
        foreach (PolyMesh mesh in parts.Values)
        {
            var materialMap = new ushort[Math.Max(1, mesh.Materials.Length)];
            if (mesh.Materials.Length == 0)
            {
                // A palette-less mesh references the implicit default material.
                materialMap[0] = MapMaterial(builder, palette, MaterialDescriptor.Default);
            }
            else
            {
                for (int m = 0; m < mesh.Materials.Length; m++)
                {
                    materialMap[m] = MapMaterial(builder, palette, mesh.Materials[m]);
                }
            }

            int vertexOffset = builder.VertexCount;
            for (int v = 0; v < mesh.Vertices.Length; v++)
            {
                builder.AddVertex(mesh.Vertices[v]);
            }

            for (int f = 0; f < mesh.Faces.Length; f++)
            {
                Face face = mesh.Faces[f];
                var shifted = ImmutableArray.CreateBuilder<int>(face.VertexCount);
                for (int k = 0; k < face.VertexCount; k++)
                {
                    shifted.Add(face.VertexIndices[k] + vertexOffset);
                }

                ushort materialId = face.MaterialId < materialMap.Length
                    ? materialMap[face.MaterialId]
                    : materialMap[0];

                ImmutableArray<int> indices = shifted.MoveToImmutable();

                // The print pipeline only needs topology, material slots, and
                // tags; per-corner UVs are carried when the single-tag overload
                // can represent the face exactly.
                if (face.HasUvs && face.Tags.Length <= 1)
                {
                    string? tag = face.Tags.IsDefaultOrEmpty ? null : face.Tags[0];
                    builder.AddFace(
                        indices.AsSpan(),
                        face.OpId,
                        tag,
                        materialId,
                        face.Lineage,
                        face.Uvs);
                }
                else
                {
                    builder.AddFaceWithTags(
                        indices,
                        face.OpId,
                        face.Tags,
                        materialId,
                        face.Lineage);
                }
            }
        }

        return builder.Build();
    }

    private static ushort MapMaterial(
        PolyMeshBuilder builder,
        List<MaterialDescriptor> palette,
        MaterialDescriptor material)
    {
        for (int i = 0; i < palette.Count; i++)
        {
            if (palette[i] == material)
            {
                return (ushort)i;
            }
        }

        ushort id = builder.AddMaterial(material);
        palette.Add(material);
        return id;
    }
}
