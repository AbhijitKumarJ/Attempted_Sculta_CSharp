using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Kernel.Repair;
using Sculta.Kernel.Rendering;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Convert;

/// <summary>
/// Universal pure-C# 3D &amp; 2D↔3D format converter (upstream <c>convert.rs</c>).
/// Supports unit scaling, Y-up ↔ Z-up axis conversion, ASCII/binary encoding,
/// multi-part preserve/merge, optional topology-preserving mesh repair,
/// 2D extrusion (DXF/SVG), and studio PNG/SVG blueprint output.
/// </summary>
public static class UniversalConverter
{
    public static (byte[] Bytes, ConvertReport Report) ConvertBytes(
        byte[] input,
        MeshFormat inputFormat,
        MeshFormat outputFormat,
        ConvertOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ConvertOptions opts = options ?? new ConvertOptions();
        ImportLimits.ValidateByteLength(input.Length, inputFormat.Extension().ToUpperInvariant());

        LengthUnit effectiveUnit = opts.ToUnit ?? opts.FromUnit ?? LengthUnit.Meter;
        List<(string Name, PolyMesh Mesh)> parts = ReadParts(input, inputFormat, opts, out LengthUnit detectedUnit);
        LengthUnit srcUnit = opts.FromUnit ?? detectedUnit;
        LengthUnit dstUnit = opts.ToUnit ?? srcUnit;
        effectiveUnit = dstUnit;

        double scale = srcUnit.MetersPerUnit / dstUnit.MetersPerUnit;
        UpAxis fromUp = opts.FromUp ?? DefaultUpAxis(inputFormat);
        UpAxis toUp = opts.ToUp ?? DefaultUpAxis(outputFormat);
        bool targetUsesGlbYup = outputFormat is MeshFormat.Glb or MeshFormat.Gltf;
        bool rotateYtoZ = fromUp == UpAxis.YUp && (toUp == UpAxis.ZUp || targetUsesGlbYup);
        bool rotateZtoY = !targetUsesGlbYup && fromUp == UpAxis.ZUp && toUp == UpAxis.YUp;

        if (System.Math.Abs(scale - 1.0) > 1e-12 || rotateYtoZ || rotateZtoY)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                PolyMesh transformed = TransformMesh(parts[i].Mesh, scale, rotateYtoZ, rotateZtoY);
                parts[i] = (parts[i].Name, transformed);
            }
        }

        if (opts.Repair)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                var (healed, _) = MeshRepairService.Repair(parts[i].Mesh);
                parts[i] = (parts[i].Name, healed);
            }
        }

        if (opts.PartMode == ConvertPartMode.Merge && parts.Count > 1)
        {
            parts = [("merged", MergeParts(parts))];
        }

        int totalVerts = 0;
        int totalFaces = 0;
        foreach (var (_, mesh) in parts)
        {
            totalVerts += mesh.Vertices.Length;
            totalFaces += mesh.Faces.Length;
        }

        byte[] outputBytes = WriteParts(parts, outputFormat, dstUnit, opts);
        var report = new ConvertReport(
            inputFormat,
            outputFormat,
            parts.Count,
            totalVerts,
            totalFaces,
            outputBytes.Length,
            opts.Repair,
            effectiveUnit);
        return (outputBytes, report);
    }

    public static ConvertReport ConvertFile(
        string inputPath,
        string outputPath,
        ConvertOptions? options = null)
    {
        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException($"Input file not found: '{inputPath}'.", inputPath);
        }

        MeshFormat inFmt = MeshFormatExtensions.FromPath(inputPath);
        MeshFormat outFmt = MeshFormatExtensions.FromPath(outputPath);
        byte[] inputBytes = File.ReadAllBytes(inputPath);
        var (outBytes, report) = ConvertBytes(inputBytes, inFmt, outFmt, options);

        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(outputPath, outBytes);
        return report;
    }

    private static UpAxis DefaultUpAxis(MeshFormat fmt) => UpAxis.ZUp;

    private static List<(string Name, PolyMesh Mesh)> ReadParts(
        byte[] input,
        MeshFormat fmt,
        ConvertOptions opts,
        out LengthUnit detectedUnit)
    {
        detectedUnit = LengthUnit.Meter;
        switch (fmt)
        {
            case MeshFormat.Glb:
            {
                var imported = GlbImporter.ImportSceneParts(input);
                if (imported.Count == 0) return [("part", GlbImporter.ImportBytes(input))];
                var list = new List<(string, PolyMesh)>(imported.Count);
                foreach (var p in imported) list.Add((p.Name, p.Mesh));
                return list;
            }

            case MeshFormat.Gltf:
                return [("part", GltfJsonFormat.Import(input))];

            case MeshFormat.Obj:
                return [("part", ObjImporter.ImportBytes(input))];

            case MeshFormat.Stl:
                return [("part", StlImporter.ImportBytes(input))];

            case MeshFormat.ThreeMf:
            {
                var (parts, unit) = ThreeMfImporter.Import(input);
                detectedUnit = unit;
                return parts;
            }

            case MeshFormat.Ply:
                return [("part", PlyFormat.Import(input))];

            case MeshFormat.Off:
                return [("part", OffFormat.Import(input))];

            case MeshFormat.Usda:
                return UsdaUsdzFormat.ImportUsda(input);

            case MeshFormat.Usdz:
                return UsdaUsdzFormat.ImportUsdz(input);

            case MeshFormat.Dae:
                return XmlFormats.ImportDae(input);

            case MeshFormat.Amf:
                return XmlFormats.ImportAmf(input);

            case MeshFormat.X3d:
                return XmlFormats.ImportX3d(input);

            case MeshFormat.Wrl:
                return [("part", WrlFormat.Import(input))];

            case MeshFormat.Vox:
                return VoxFormat.ImportParts(input);

            case MeshFormat.Dxf:
                return [("dxf_extrude", Dxf2DFormat.ImportExtruded(input, opts.ExtrudeHeight))];

            case MeshFormat.Svg:
                return [("svg_extrude", Svg2DFormat.ImportExtruded(input, opts.ExtrudeHeight))];

            case MeshFormat.Step:
                throw new NotSupportedException("STEP import lives in the opt-in Sculta.Cad addon (use `sculta-cad convert`).");

            default:
                throw new NotSupportedException($"Import format '.{fmt.Extension()}' is not supported in pure-managed Sculta.IO.");
        }
    }

    private static byte[] WriteParts(
        List<(string Name, PolyMesh Mesh)> parts,
        MeshFormat fmt,
        LengthUnit unit,
        ConvertOptions opts)
    {
        var exportNodes = new List<SceneExportNode>(parts.Count);
        var meshesOnly = new List<PolyMesh>(parts.Count);
        foreach (var (name, mesh) in parts)
        {
            exportNodes.Add(new SceneExportNode(name, mesh));
            meshesOnly.Add(mesh);
        }

        bool ascii = opts.Encoding == ConvertEncoding.Ascii;
        PolyMesh merged = parts.Count == 1 ? parts[0].Mesh : MergeParts(parts);
        var glbOpts = new GlbSceneOptions(Yup: (opts.ToUp ?? UpAxis.YUp) == UpAxis.YUp);

        return fmt switch
        {
            MeshFormat.Glb => GlbExporter.ExportSceneBytes(exportNodes, LengthUnit.Meter, glbOpts),
            MeshFormat.Gltf => GltfJsonFormat.Export(exportNodes, LengthUnit.Meter, glbOpts),
            MeshFormat.Obj => ObjExporter.ExportSceneBytes(parts),
            MeshFormat.Stl => StlExporter.ExportBytes(merged),
            MeshFormat.ThreeMf => ThreeMfExporter.ExportSceneBytes(parts, unit),
            MeshFormat.Step => StepExporter.ExportSceneBytes(parts, unit),
            MeshFormat.Ply => PlyFormat.Export(merged, ascii),
            MeshFormat.Off => OffFormat.Export(merged),
            MeshFormat.Usda => UsdaUsdzFormat.ExportUsda(parts, unit),
            MeshFormat.Usdz => UsdaUsdzFormat.ExportUsdz(parts, unit),
            MeshFormat.Dae => XmlFormats.ExportDae(parts, unit),
            MeshFormat.Amf => XmlFormats.ExportAmf(parts, unit),
            MeshFormat.X3d => XmlFormats.ExportX3d(parts),
            MeshFormat.Wrl => WrlFormat.Export(parts),
            MeshFormat.Vox => VoxFormat.Export(merged, opts.VoxelRes),
            MeshFormat.Dxf => Dxf2DFormat.Export3DFace(merged),
            MeshFormat.Png => new SoftwareRenderer().RenderScenePng(
                meshesOnly, RenderViewExtensions.Parse(opts.RenderView), opts.RenderSize),
            MeshFormat.Svg => Encoding.UTF8.GetBytes(
                new SoftwareRenderer().RenderSceneBlueprintSvg(meshesOnly, "Converted", unit)),
            _ => throw new NotSupportedException($"Export format '.{fmt.Extension()}' is not supported in pure-managed Sculta.IO."),
        };
    }

    private static PolyMesh TransformMesh(PolyMesh source, double scale, bool yToZ, bool zToY)
    {
        var builder = new PolyMeshBuilder(source.Vertices.Length, source.Faces.Length)
        {
            SmoothAngleDeg = source.SmoothAngleDeg,
            WeightedNormals = source.WeightedNormals,
        };
        foreach (var mat in source.Materials) builder.AddMaterial(mat);
        foreach (Vec3 v in source.Vertices)
        {
            Vec3 p = v * scale;
            if (yToZ) p = new Vec3(p.X, -p.Z, p.Y);
            else if (zToY) p = new Vec3(p.X, p.Z, -p.Y);
            builder.AddVertex(p);
        }

        foreach (Face f in source.Faces)
        {
            builder.AddFace(f.VertexIndices.AsSpan(), f.OpId, materialId: f.MaterialId, uvs: f.Uvs, colors: f.Colors);
        }

        return builder.Build();
    }

    private static PolyMesh MergeParts(List<(string Name, PolyMesh Mesh)> parts)
    {
        var builder = new PolyMeshBuilder();
        foreach (var (_, mesh) in parts)
        {
            int vOff = builder.VertexCount;
            ushort mOff = (ushort)builder.MaterialCount;
            foreach (var mat in mesh.Materials) builder.AddMaterial(mat);
            foreach (Vec3 v in mesh.Vertices) builder.AddVertex(v);
            foreach (Face f in mesh.Faces)
            {
                int[] idx = new int[f.VertexCount];
                for (int i = 0; i < idx.Length; i++) idx[i] = f.VertexIndices[i] + vOff;
                builder.AddFace(idx, f.OpId, materialId: (ushort)(f.MaterialId + mOff), uvs: f.Uvs, colors: f.Colors);
            }
        }

        return builder.Build();
    }
}
