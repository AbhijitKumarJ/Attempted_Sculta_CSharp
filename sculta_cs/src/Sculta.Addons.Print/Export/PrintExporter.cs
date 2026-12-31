using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Profiles;
using Sculta.Addons.Print.Units;
using Sculta.IO.Exporters;
using Sculta.Kernel.Rendering;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Addons.Print.Export;

public sealed record Export3mfOptions(
    PrinterProfile Printer,
    MaterialProfile Material,
    ImmutableHashSet<string>? ModifierPartNames = null,
    int PlateIndex = 1,
    bool IncludeThumbnail = true,
    int ThumbnailSize = 256);

public static class PrintExporter
{
    private static readonly SoftwareRenderer CoreRenderer = new();

    private const string ContentTypesXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
          <Default Extension="model" ContentType="application/vnd.ms-package.3dmanufacturing-3dmodel+xml"/>
          <Default Extension="png" ContentType="image/png"/>
          <Default Extension="config" ContentType="text/xml"/>
          <Default Extension="json" ContentType="application/json"/>
        </Types>
        """;

    /// <summary>
    /// Exports millimeter-scaled geometry to a pure-C# RFC-1951 Deflate multi-color .3mf archive
    /// compatible with Bambu Studio, OrcaSlicer, and PrusaSlicer (8 OPC/Metadata entries).
    /// </summary>
    public static byte[] Export3mfBytes(LoadedGeometry geometry, Export3mfOptions options)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(options);

        if (geometry.PartsMm.Count == 0 || geometry.MergedMm.Faces.Length == 0)
        {
            throw PrintException.InvalidMesh("Cannot export empty geometry to .3mf.");
        }

        PrintUnitBridge.ValidateMeshFinite(geometry.MergedMm);

        int plateIdx = Math.Max(1, options.PlateIndex);
        string platePngRel = $"Metadata/plate_{plateIdx}.png";
        string plateJsonRel = $"Metadata/plate_{plateIdx}.json";

        // 1. Collect deduplicated material palette across all parts (preserving deterministic order).
        var slots = new List<MaterialSlot>();
        var slotByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var partVolumes = new List<PartVolumeSpec>();

        // ID 1 is reserved for <basematerials>, ID 2 for <m:colorgroup>; mesh objects start at 3.
        int nextObjectId = 3;

        foreach (KeyValuePair<string, PolyMesh> kv in geometry.PartsMm)
        {
            string partName = kv.Key;
            PolyMesh mesh = kv.Value;
            if (mesh.Faces.Length == 0)
            {
                continue;
            }

            bool isModifier = options.ModifierPartNames is not null &&
                              options.ModifierPartNames.Contains(partName);

            // Group faces by local MaterialId so multi-material parts become clean per-extruder sub-volumes.
            var facesByLocalMat = new SortedDictionary<ushort, List<int>>();
            for (int fi = 0; fi < mesh.Faces.Length; fi++)
            {
                ushort mid = mesh.Faces[fi].MaterialId;
                if (!facesByLocalMat.TryGetValue(mid, out List<int>? list))
                {
                    list = [];
                    facesByLocalMat[mid] = list;
                }

                list.Add(fi);
            }

            foreach (KeyValuePair<ushort, List<int>> matGroup in facesByLocalMat)
            {
                MaterialDescriptor matDesc = ResolveMaterial(mesh, matGroup.Key);
                string hexRgb = ToHexRgb(matDesc.Color.R, matDesc.Color.G, matDesc.Color.B);
                string hexRgba = ToHexRgba(matDesc.Color.R, matDesc.Color.G, matDesc.Color.B, matDesc.Color.A);
                string key = $"{matDesc.Name}|{hexRgba}";

                if (!slotByKey.TryGetValue(key, out int slotIndex))
                {
                    slotIndex = slots.Count;
                    slotByKey[key] = slotIndex;
                    slots.Add(new MaterialSlot(
                        SlotIndex: slotIndex,
                        ExtruderOneBased: slotIndex + 1,
                        Name: string.IsNullOrWhiteSpace(matDesc.Name) ? $"filament_{slotIndex + 1}" : matDesc.Name,
                        HexRgb: hexRgb,
                        HexRgba: hexRgba,
                        MaterialType: options.Material.Name));
                }

                string volName = facesByLocalMat.Count == 1
                    ? partName
                    : $"{partName}_{slots[slotIndex].Name}";

                partVolumes.Add(new PartVolumeSpec(
                    ObjectId: nextObjectId++,
                    PartName: partName,
                    VolumeName: volName,
                    SourceMesh: mesh,
                    FaceIndices: matGroup.Value,
                    SlotIndex: slotIndex,
                    ExtruderOneBased: slotIndex + 1,
                    IsModifier: isModifier));
            }
        }

        if (slots.Count == 0)
        {
            var fallback = MaterialDescriptor.Default;
            slots.Add(new MaterialSlot(
                0,
                1,
                fallback.Name,
                ToHexRgb(fallback.Color.R, fallback.Color.G, fallback.Color.B),
                ToHexRgba(fallback.Color.R, fallback.Color.G, fallback.Color.B, fallback.Color.A),
                options.Material.Name));
        }

        // Assembly parent object ID holds all component volumes in a single draggable slicer plate assembly.
        int assemblyObjectId = nextObjectId;

        string relsXml = BuildRelsXml(platePngRel, options.IncludeThumbnail);
        string modelXml = Build3dModelXml(slots, partVolumes, assemblyObjectId);
        string modelSettingsXml = BuildBambuModelSettingsXml(assemblyObjectId, geometry.SourceLabel, partVolumes);
        string projectSettingsJson = BuildBambuProjectSettingsJson(options, slots);
        string plateJson = BuildPlateJson(geometry.MergedMm.Bounds, plateIdx, options, slots, partVolumes);
        string prusaConfigXml = BuildPrusaSlic3rConfigXml(assemblyObjectId, geometry.SourceLabel, partVolumes);

        var zip = new DeflateZipWriter();
        zip.AddUtf8Entry("[Content_Types].xml", ContentTypesXml, compress: true);
        zip.AddUtf8Entry("_rels/.rels", relsXml, compress: true);
        zip.AddUtf8Entry("3D/3dmodel.model", modelXml, compress: true);
        zip.AddUtf8Entry("Metadata/model_settings.config", modelSettingsXml, compress: true);
        zip.AddUtf8Entry("Metadata/project_settings.config", projectSettingsJson, compress: true);
        zip.AddUtf8Entry(plateJsonRel, plateJson, compress: true);
        zip.AddUtf8Entry("Metadata/Slic3r_PE_model.config", prusaConfigXml, compress: true);

        if (options.IncludeThumbnail)
        {
            int thumbSize = Math.Clamp(options.ThumbnailSize, 128, 512);
            byte[] pngBytes = CoreRenderer.RenderQuadPng(geometry.MergedMm, thumbSize);
            // PNG is already Deflate-compressed; store cleanly inside ZIP without double-compression bloat.
            zip.AddEntry(platePngRel, pngBytes, compress: false);
        }

        using (zip)
        {
            return zip.ToArray();
        }
    }

    /// <summary>
    /// Exports millimeter-scaled geometry to ISO 10303-21 AP214 faceted .step
    /// declaring SI_UNIT(.MILLI.,.METRE.).
    /// </summary>
    public static byte[] ExportStepMmBytes(LoadedGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);

        if (geometry.PartsMm.Count == 0 || geometry.MergedMm.Faces.Length == 0)
        {
            throw PrintException.InvalidMesh("Cannot export empty geometry to .step.");
        }

        PrintUnitBridge.ValidateMeshFinite(geometry.MergedMm);

        if (!geometry.IsMultiPart)
        {
            return StepExporter.ExportBytes(geometry.MergedMm, LengthUnit.Millimeter);
        }

        return StepExporter.ExportSceneBytes(NamedParts(geometry.PartsMm), LengthUnit.Millimeter);
    }

    /// <summary>
    /// Exports millimeter-scaled geometry to the format inferred from <paramref name="extension"/>
    /// (.3mf, .step/.stp, .stl, .obj, or .glb).
    /// </summary>
    public static byte[] ExportByExtension(
        LoadedGeometry geometry,
        string extension,
        Export3mfOptions threeMfOptions)
    {
        ArgumentNullException.ThrowIfNull(geometry);

        string ext = extension.Trim().TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "3mf" => Export3mfBytes(geometry, threeMfOptions),
            "step" or "stp" => ExportStepMmBytes(geometry),
            "stl" => StlExporter.ExportBytes(geometry.MergedMm),
            "obj" => geometry.IsMultiPart
                ? ObjExporter.ExportSceneBytes(NamedParts(geometry.PartsMm))
                : ObjExporter.ExportBytes(geometry.MergedMm),
            "glb" => geometry.IsMultiPart
                ? GlbExporter.ExportSceneBytes(GlbNodes(geometry.PartsMm), LengthUnit.Millimeter)
                : GlbExporter.ExportBytes(geometry.MergedMm, yup: true, unit: LengthUnit.Millimeter),
            _ => throw new PrintException(
                PrintErrorKind.Export,
                $"Unsupported export format '.{ext}' (expected .3mf, .step, .stl, .obj, or .glb)."),
        };
    }

    private static List<(string Name, PolyMesh Mesh)> NamedParts(SortedDictionary<string, PolyMesh> parts)
    {
        var list = new List<(string Name, PolyMesh Mesh)>(parts.Count);
        foreach (KeyValuePair<string, PolyMesh> kv in parts)
        {
            list.Add((kv.Key, kv.Value));
        }

        return list;
    }

    private static List<SceneExportNode> GlbNodes(SortedDictionary<string, PolyMesh> parts)
    {
        var list = new List<SceneExportNode>(parts.Count);
        foreach (KeyValuePair<string, PolyMesh> kv in parts)
        {
            list.Add(new SceneExportNode(kv.Key, kv.Value));
        }

        return list;
    }

    private static string BuildRelsXml(string platePngRel, bool includeThumbnail)
    {
        var sb = new StringBuilder(512);
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        sb.AppendLine("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
        sb.AppendLine("""  <Relationship Target="/3D/3dmodel.model" Id="rel-1" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel"/>""");
        if (includeThumbnail)
        {
            sb.Append("  <Relationship Target=\"/").Append(EscapeXml(platePngRel))
              .AppendLine("\" Id=\"rel-2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/thumbnail\"/>");
        }

        sb.AppendLine("</Relationships>");
        return sb.ToString();
    }

    private static string Build3dModelXml(
        List<MaterialSlot> slots,
        List<PartVolumeSpec> volumes,
        int assemblyObjectId)
    {
        var sb = new StringBuilder(Math.Max(4096, volumes.Count * 2048));
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        sb.AppendLine("""<model unit="millimeter" xml:lang="en-US" xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02" xmlns:m="http://schemas.microsoft.com/3dmanufacturing/material/2015/02">""");
        sb.AppendLine("""  <metadata name="Application">Sculta.Addons.Print</metadata>""");
        sb.AppendLine("  <resources>");

        // <basematerials id="1">
        sb.AppendLine("""    <basematerials id="1">""");
        foreach (MaterialSlot s in slots)
        {
            sb.Append("      <base name=\"").Append(EscapeXml(s.Name))
              .Append("\" displaycolor=\"").Append(s.HexRgba).AppendLine("\"/>");
        }

        sb.AppendLine("    </basematerials>");

        // <m:colorgroup id="2">
        sb.AppendLine("""    <m:colorgroup id="2">""");
        foreach (MaterialSlot s in slots)
        {
            sb.Append("      <m:color color=\"").Append(s.HexRgba).AppendLine("\"/>");
        }

        sb.AppendLine("    </m:colorgroup>");

        // Individual component mesh objects
        foreach (PartVolumeSpec vol in volumes)
        {
            WriteVolumeMeshObject(sb, vol);
        }

        // Parent assembly object referencing all component sub-meshes
        sb.Append("    <object id=\"").Append(assemblyObjectId.ToString(CultureInfo.InvariantCulture)).AppendLine("\" type=\"model\">");
        sb.AppendLine("      <components>");
        foreach (PartVolumeSpec vol in volumes)
        {
            sb.Append("        <component objectid=\"")
              .Append(vol.ObjectId.ToString(CultureInfo.InvariantCulture))
              .AppendLine("\"/>");
        }

        sb.AppendLine("      </components>");
        sb.AppendLine("    </object>");
        sb.AppendLine("  </resources>");
        sb.AppendLine("  <build>");
        sb.Append("    <item objectid=\"").Append(assemblyObjectId.ToString(CultureInfo.InvariantCulture)).AppendLine("\"/>");
        sb.AppendLine("  </build>");
        sb.AppendLine("</model>");

        return sb.ToString();
    }

    private static void WriteVolumeMeshObject(StringBuilder sb, PartVolumeSpec vol)
    {
        PolyMesh mesh = vol.SourceMesh;

        // Compact vertices referenced by this volume's face subset so sub-meshes stay lean.
        var remap = new Dictionary<int, int>(vol.FaceIndices.Count * 3);
        var localVerts = new List<Vec3>(vol.FaceIndices.Count * 3);
        var localTris = new List<(int A, int B, int C)>(vol.FaceIndices.Count * 2);

        foreach (int fi in vol.FaceIndices)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            if (fv.Length < 3)
            {
                continue;
            }

            int v0 = MapVertex(mesh, fv[0], remap, localVerts);
            for (int k = 1; k + 1 < fv.Length; k++)
            {
                int v1 = MapVertex(mesh, fv[k], remap, localVerts);
                int v2 = MapVertex(mesh, fv[k + 1], remap, localVerts);
                localTris.Add((v0, v1, v2));
            }
        }

        sb.Append("    <object id=\"").Append(vol.ObjectId.ToString(CultureInfo.InvariantCulture))
          .Append("\" name=\"").Append(EscapeXml(vol.VolumeName))
          .Append("\" type=\"model\" pid=\"1\" pindex=\"").Append(vol.SlotIndex.ToString(CultureInfo.InvariantCulture))
          .AppendLine("\">");
        sb.AppendLine("      <mesh>");
        sb.AppendLine("        <vertices>");
        foreach (Vec3 v in localVerts)
        {
            sb.Append("          <vertex x=\"")
              .Append(v.X.ToString("0.######", CultureInfo.InvariantCulture))
              .Append("\" y=\"")
              .Append(v.Y.ToString("0.######", CultureInfo.InvariantCulture))
              .Append("\" z=\"")
              .Append(v.Z.ToString("0.######", CultureInfo.InvariantCulture))
              .AppendLine("\"/>");
        }

        sb.AppendLine("        </vertices>");
        sb.AppendLine("        <triangles>");
        foreach ((int a, int b, int c) in localTris)
        {
            sb.Append("          <triangle v1=\"").Append(a.ToString(CultureInfo.InvariantCulture))
              .Append("\" v2=\"").Append(b.ToString(CultureInfo.InvariantCulture))
              .Append("\" v3=\"").Append(c.ToString(CultureInfo.InvariantCulture))
              .Append("\" pid=\"2\" p1=\"").Append(vol.SlotIndex.ToString(CultureInfo.InvariantCulture))
              .AppendLine("\"/>");
        }

        sb.AppendLine("        </triangles>");
        sb.AppendLine("      </mesh>");
        sb.AppendLine("    </object>");
    }

    private static string BuildBambuModelSettingsXml(
        int assemblyObjectId,
        string sourceLabel,
        List<PartVolumeSpec> volumes)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        sb.AppendLine("<config>");
        sb.Append("  <object id=\"").Append(assemblyObjectId.ToString(CultureInfo.InvariantCulture)).AppendLine("\">");
        sb.Append("    <metadata key=\"name\" value=\"").Append(EscapeXml(sourceLabel)).AppendLine("\"/>");
        sb.AppendLine("    <metadata key=\"extruder\" value=\"1\"/>");

        foreach (PartVolumeSpec vol in volumes)
        {
            string subtype = vol.IsModifier ? "modifier_part" : "normal_part";
            sb.Append("    <part id=\"").Append(vol.ObjectId.ToString(CultureInfo.InvariantCulture))
              .Append("\" subtype=\"").Append(subtype).AppendLine("\">");
            sb.Append("      <metadata key=\"name\" value=\"").Append(EscapeXml(vol.VolumeName)).AppendLine("\"/>");
            sb.Append("      <metadata key=\"extruder\" value=\"")
              .Append(vol.ExtruderOneBased.ToString(CultureInfo.InvariantCulture))
              .AppendLine("\"/>");
            if (vol.IsModifier)
            {
                sb.AppendLine("""      <metadata key="sparse_infill_density" value="100%"/>""");
            }

            sb.AppendLine("    </part>");
        }

        sb.AppendLine("  </object>");
        sb.AppendLine("</config>");
        return sb.ToString();
    }

    private static string BuildBambuProjectSettingsJson(Export3mfOptions options, List<MaterialSlot> slots)
    {
        using var ms = new MemoryStream(512);
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("printer_model", options.Printer.Name);
            w.WriteString("printer_id", options.Printer.Id);
            w.WriteNumber("layer_height", options.Printer.DefaultLayerHeightMm);
            w.WriteNumber("nozzle_diameter", options.Printer.DefaultNozzleMm);

            w.WritePropertyName("filament_colour");
            w.WriteStartArray();
            foreach (MaterialSlot s in slots)
            {
                w.WriteStringValue(s.HexRgb);
            }

            w.WriteEndArray();

            w.WritePropertyName("filament_type");
            w.WriteStartArray();
            foreach (MaterialSlot s in slots)
            {
                w.WriteStringValue(s.MaterialType);
            }

            w.WriteEndArray();

            w.WritePropertyName("filament_settings_id");
            w.WriteStartArray();
            foreach (MaterialSlot s in slots)
            {
                w.WriteStringValue($"Sculta {s.MaterialType} ({s.Name})");
            }

            w.WriteEndArray();

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string BuildPlateJson(
        Aabb bounds,
        int plateIndex,
        Export3mfOptions options,
        List<MaterialSlot> slots,
        List<PartVolumeSpec> volumes)
    {
        using var ms = new MemoryStream(512);
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("plate_index", plateIndex);
            w.WriteString("printer_id", options.Printer.Id);
            w.WriteString("material_id", options.Material.Id);

            w.WritePropertyName("bbox_min_mm");
            w.WriteStartArray();
            w.WriteNumberValue(Math.Round(bounds.Min.X, 4));
            w.WriteNumberValue(Math.Round(bounds.Min.Y, 4));
            w.WriteNumberValue(Math.Round(bounds.Min.Z, 4));
            w.WriteEndArray();

            w.WritePropertyName("bbox_max_mm");
            w.WriteStartArray();
            w.WriteNumberValue(Math.Round(bounds.Max.X, 4));
            w.WriteNumberValue(Math.Round(bounds.Max.Y, 4));
            w.WriteNumberValue(Math.Round(bounds.Max.Z, 4));
            w.WriteEndArray();

            w.WritePropertyName("filament_slots");
            w.WriteStartArray();
            foreach (MaterialSlot s in slots)
            {
                w.WriteStartObject();
                w.WriteNumber("extruder", s.ExtruderOneBased);
                w.WriteString("name", s.Name);
                w.WriteString("colour", s.HexRgb);
                w.WriteString("type", s.MaterialType);
                w.WriteEndObject();
            }

            w.WriteEndArray();

            w.WritePropertyName("volumes");
            w.WriteStartArray();
            foreach (PartVolumeSpec v in volumes)
            {
                w.WriteStartObject();
                w.WriteNumber("object_id", v.ObjectId);
                w.WriteString("name", v.VolumeName);
                w.WriteNumber("extruder", v.ExtruderOneBased);
                w.WriteBoolean("modifier_part", v.IsModifier);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string BuildPrusaSlic3rConfigXml(
        int assemblyObjectId,
        string sourceLabel,
        List<PartVolumeSpec> volumes)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
        sb.AppendLine("<config>");
        sb.Append("  <object id=\"").Append(assemblyObjectId.ToString(CultureInfo.InvariantCulture))
          .Append("\" instances_count=\"1\">");
        sb.AppendLine();
        sb.Append("    <metadata type=\"object\" key=\"name\" value=\"").Append(EscapeXml(sourceLabel)).AppendLine("\"/>");

        int triOffset = 0;
        foreach (PartVolumeSpec vol in volumes)
        {
            int triCount = CountTriangles(vol.SourceMesh, vol.FaceIndices);
            int firstTri = triOffset;
            int lastTri = Math.Max(firstTri, triOffset + triCount - 1);
            triOffset += triCount;

            string volType = vol.IsModifier ? "ParameterModifier" : "ModelPart";
            sb.Append("    <volume firstid=\"").Append(firstTri.ToString(CultureInfo.InvariantCulture))
              .Append("\" lastid=\"").Append(lastTri.ToString(CultureInfo.InvariantCulture)).AppendLine("\">");
            sb.Append("      <metadata type=\"volume\" key=\"name\" value=\"").Append(EscapeXml(vol.VolumeName)).AppendLine("\"/>");
            sb.Append("      <metadata type=\"volume\" key=\"volume_type\" value=\"").Append(volType).AppendLine("\"/>");
            sb.Append("      <metadata type=\"volume\" key=\"extruder\" value=\"")
              .Append(vol.ExtruderOneBased.ToString(CultureInfo.InvariantCulture))
              .AppendLine("\"/>");
            sb.AppendLine("    </volume>");
        }

        sb.AppendLine("  </object>");
        sb.AppendLine("</config>");
        return sb.ToString();
    }

    private static int CountTriangles(PolyMesh mesh, List<int> faceIndices)
    {
        int total = 0;
        foreach (int fi in faceIndices)
        {
            int n = mesh.Faces[fi].VertexIndices.Length;
            if (n >= 3)
            {
                total += n - 2;
            }
        }

        return total;
    }

    private static int MapVertex(PolyMesh mesh, int origIdx, Dictionary<int, int> remap, List<Vec3> localVerts)
    {
        if (remap.TryGetValue(origIdx, out int existing))
        {
            return existing;
        }

        int mapped = localVerts.Count;
        remap[origIdx] = mapped;
        localVerts.Add(mesh.Vertices[origIdx]);
        return mapped;
    }

    private static MaterialDescriptor ResolveMaterial(PolyMesh mesh, ushort matId)
    {
        if (!mesh.Materials.IsDefaultOrEmpty && matId < mesh.Materials.Length)
        {
            return mesh.Materials[matId];
        }

        return new MaterialDescriptor
        {
            Name = "default",
            Color = new ColorRgba(0.72f, 0.77f, 0.82f, 1.0f),
        };
    }

    private static string ToHexRgb(float r, float g, float b) =>
        $"#{ToByte(r).ToString("X2", CultureInfo.InvariantCulture)}" +
        $"{ToByte(g).ToString("X2", CultureInfo.InvariantCulture)}" +
        $"{ToByte(b).ToString("X2", CultureInfo.InvariantCulture)}";

    private static string ToHexRgba(float r, float g, float b, float a) =>
        $"{ToHexRgb(r, g, b)}{ToByte(a).ToString("X2", CultureInfo.InvariantCulture)}";

    private static byte ToByte(float c) => (byte)Math.Clamp((int)Math.Round(c * 255.0f), 0, 255);

    private static string EscapeXml(string s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(s.Length + 8);
        foreach (char c in s)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default: sb.Append(c); break;
            }
        }

        return sb.ToString();
    }

    private sealed record MaterialSlot(
        int SlotIndex,
        int ExtruderOneBased,
        string Name,
        string HexRgb,
        string HexRgba,
        string MaterialType);

    private sealed record PartVolumeSpec(
        int ObjectId,
        string PartName,
        string VolumeName,
        PolyMesh SourceMesh,
        List<int> FaceIndices,
        int SlotIndex,
        int ExtruderOneBased,
        bool IsModifier);
}
