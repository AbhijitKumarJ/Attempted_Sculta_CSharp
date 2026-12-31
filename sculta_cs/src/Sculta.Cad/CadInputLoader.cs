using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Text;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Cad.StepImport;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Language;
using Sculta.Primitives.Topology;

namespace Sculta.Cad;

public sealed record LoadedCadInput(ModelingScene? Scene, PolyMesh? Mesh)
{
    public bool IsScene => Scene is not null;

    public static LoadedCadInput FromScene(ModelingScene scene) => new(scene, null);
    public static LoadedCadInput FromMesh(PolyMesh mesh) => new(null, mesh);
}

/// <summary>
/// Unified loader and exporter for <c>sculta-cad</c> supporting <c>.sculta</c>,
/// <c>.step</c>/<c>.stp</c>, <c>.glb</c>, <c>.obj</c>, <c>.stl</c>, and inline
/// Sculta-Pipe / STEP payloads with optional <see cref="FsRootsPolicy"/> confinement.
/// </summary>
public static class CadInputLoader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static LoadedCadInput LoadFromPath(string path, IReadOnlyList<string>? roots = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw CadException.InvalidGeometry("empty input path");
        }

        string resolved = roots is { Count: > 0 }
            ? FsRootsPolicy.CheckInsideRoots(roots, path, "input path")
            : path;

        if (!File.Exists(resolved))
        {
            throw CadException.Io($"input file not found: '{path}'");
        }

        string ext = Path.GetExtension(resolved).ToLowerInvariant();
        byte[] bytes = File.ReadAllBytes(resolved);
        return LoadFromBytes(bytes, ext, roots);
    }

    public static LoadedCadInput LoadFromBytes(
        ReadOnlySpan<byte> bytes,
        string extension,
        IReadOnlyList<string>? roots = null)
    {
        string ext = (extension ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        switch (ext)
        {
            case "step" or "stp":
            {
                StepImportedScene imported = StepImporter.ImportBytes(bytes);
                return LoadedCadInput.FromScene(imported.Scene);
            }
            case "glb" or "obj" or "stl":
            {
                try
                {
                    PolyMesh mesh = MeshImporter.ImportBytes(bytes, ext);
                    return LoadedCadInput.FromMesh(mesh);
                }
                catch (Exception ex) when (ex is not CadException)
                {
                    throw CadException.InvalidGeometry(ex.Message);
                }
            }
            case "sculta" or "":
            {
                string src;
                try
                {
                    src = StrictUtf8.GetString(bytes);
                }
                catch (DecoderFallbackException ex)
                {
                    throw CadException.Language($"non-UTF8 Sculta script: {ex.Message}", ex);
                }

                return EvalScultaScene(src, roots);
            }
            default:
                throw CadException.InvalidOption(
                    $"unsupported input extension '.{ext}' (supported: .sculta, .step, .stp, .glb, .obj, .stl)");
        }
    }

    public static LoadedCadInput LoadPathOrInline(string input, IReadOnlyList<string>? roots = null)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw CadException.InvalidGeometry("empty input");
        }

        string trimmed = input.Trim();
        if (!trimmed.Contains('\n', StringComparison.Ordinal) && File.Exists(trimmed))
        {
            return LoadFromPath(trimmed, roots);
        }

        if (trimmed.StartsWith("ISO-10303-21;", StringComparison.Ordinal))
        {
            StepImportedScene imported = StepImporter.ImportBytes(Encoding.UTF8.GetBytes(trimmed));
            return LoadedCadInput.FromScene(imported.Scene);
        }

        return EvalScultaScene(trimmed, roots);
    }

    public static int ExportSceneToPath(
        ModelingScene scene,
        string outPath,
        string view = "iso",
        int size = 512)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (string.IsNullOrWhiteSpace(outPath))
        {
            throw CadException.Export("output path must not be empty");
        }

        string ext = Path.GetExtension(outPath).TrimStart('.').ToLowerInvariant();
        byte[] bytes;
        switch (ext)
        {
            case "png":
                bytes = scene.RenderPngBytes(size, view, scene: true);
                break;
            case "svg":
                bytes = Encoding.UTF8.GetBytes(scene.RenderBlueprintSvg(scene: true));
                break;
            case "step" or "stp":
            {
                var parts = new List<(string Name, PolyMesh Mesh)>(scene.PartNames.Count);
                foreach (string name in scene.PartNames)
                {
                    if (scene.TryGetPart(name, out PolyMesh? mesh) && mesh is not null && mesh.Faces.Length > 0)
                    {
                        parts.Add((name, mesh));
                    }
                }

                bytes = AnalyticStepExporter.ExportSceneBytes(parts, scene.Unit);
                break;
            }
            case "glb" or "3mf" or "stl" or "obj":
                bytes = scene.ExportSceneBytes(ext);
                break;
            default:
                throw CadException.Export(
                    $"unsupported export extension '.{ext}' (supported: .glb, .step, .stp, .3mf, .stl, .obj, .svg, .png)");
        }

        string? dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllBytes(outPath, bytes);
        return bytes.Length;
    }

    private static LoadedCadInput EvalScultaScene(string script, IReadOnlyList<string>? roots)
    {
        var policy = new ExecutionPolicy
        {
            StrictManifold = false,
            FsImportRoots = roots is { Count: > 0 } ? ImmutableArray.CreateRange(roots) : ImmutableArray<string>.Empty,
        };
        var scene = new ModelingScene(policy);
        var obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: false);
        if (!obs.Ok)
        {
            throw CadException.Language(obs.Text);
        }

        if (scene.PartNames.Count == 0)
        {
            throw CadException.InvalidGeometry("Sculta-Pipe script produced no parts");
        }

        return LoadedCadInput.FromScene(scene);
    }
}
