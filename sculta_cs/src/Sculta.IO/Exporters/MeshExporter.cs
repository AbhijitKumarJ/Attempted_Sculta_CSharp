using System;
using System.Collections.Generic;
using System.IO;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Exporters;

public static class MeshExporter
{
    public static byte[] ExportMeshBytes(
        PolyMesh mesh,
        string format,
        LengthUnit unit = LengthUnit.Meter,
        bool booleanApproximate = false)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        string ext = NormalizeFormat(format);
        return ext switch
        {
            "glb" => GlbExporter.ExportBytes(mesh, yup: true, unit: unit, booleanApproximate),
            "step" or "stp" => StepExporter.ExportBytes(mesh, unit),
            "3mf" => ThreeMfExporter.ExportBytes(mesh, unit),
            "stl" => StlExporter.ExportBytes(mesh),
            "obj" => ObjExporter.ExportBytes(mesh),
            _ => throw new NotSupportedException(
                $"Unsupported mesh export format '.{ext}' (supported: .glb, .step, .stp, .3mf, .stl, .obj)."),
        };
    }

    public static void ExportMeshToFile(
        PolyMesh mesh,
        string path,
        LengthUnit unit = LengthUnit.Meter,
        IBlenderBridge? blenderBridge = null,
        bool booleanApproximate = false)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        string ext = NormalizeFormat(Path.GetExtension(path));

        if (ext == "blend")
        {
            IBlenderBridge bridge = blenderBridge ?? new LocalBlenderBridge();
            byte[] glb = GlbExporter.ExportBytes(mesh, yup: true, unit: unit, booleanApproximate);
            bridge.ExportBlendFromGlb(glb, path);
            return;
        }

        byte[] bytes = ExportMeshBytes(mesh, ext, unit, booleanApproximate);
        EnsureParentDirectory(path);
        File.WriteAllBytes(path, bytes);
    }

    public static byte[] ExportSceneBytes(
        IReadOnlyList<SceneExportNode> nodes,
        string format,
        LengthUnit unit = LengthUnit.Meter,
        GlbSceneOptions? glbOptions = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        string ext = NormalizeFormat(format);

        if (ext == "glb")
        {
            return GlbExporter.ExportSceneBytes(nodes, unit, glbOptions);
        }

        var namedParts = new List<(string Name, PolyMesh Mesh)>(nodes.Count);
        var meshesOnly = new List<PolyMesh>(nodes.Count);
        for (int i = 0; i < nodes.Count; i++)
        {
            namedParts.Add((nodes[i].Name, nodes[i].Mesh));
            meshesOnly.Add(nodes[i].Mesh);
        }

        return ext switch
        {
            "step" or "stp" => StepExporter.ExportSceneBytes(namedParts, unit),
            "3mf" => ThreeMfExporter.ExportSceneBytes(namedParts, unit),
            "stl" => StlExporter.ExportSceneBytes(meshesOnly),
            "obj" => ObjExporter.ExportSceneBytes(namedParts),
            _ => throw new NotSupportedException(
                $"Unsupported scene export format '.{ext}' (supported: .glb, .step, .stp, .3mf, .stl, .obj)."),
        };
    }

    public static void ExportSceneToFile(
        IReadOnlyList<SceneExportNode> nodes,
        string path,
        LengthUnit unit = LengthUnit.Meter,
        GlbSceneOptions? glbOptions = null,
        IBlenderBridge? blenderBridge = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        string ext = NormalizeFormat(Path.GetExtension(path));

        if (ext == "blend")
        {
            IBlenderBridge bridge = blenderBridge ?? new LocalBlenderBridge();
            byte[] glb = GlbExporter.ExportSceneBytes(nodes, unit, glbOptions);
            bridge.ExportBlendFromGlb(glb, path);
            return;
        }

        byte[] bytes = ExportSceneBytes(nodes, ext, unit, glbOptions);
        EnsureParentDirectory(path);
        File.WriteAllBytes(path, bytes);
    }

    private static string NormalizeFormat(string format) =>
        (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();

    private static void EnsureParentDirectory(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}

