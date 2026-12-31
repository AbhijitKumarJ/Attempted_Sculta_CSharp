using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Addons.Print.Dfm;
using Sculta.Addons.Print.Export;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Orient;
using Sculta.Addons.Print.Profiles;
using Sculta.Addons.Print.Rendering;
using Sculta.Addons.Print.Units;
using Sculta.Application.Policies;
using Sculta.Primitives.Units;

namespace Sculta.Addons.Print.Mcp;

public static class PrintMcpServer
{
    public static int RunStdio(
        TextReader? input = null,
        TextWriter? output = null,
        IReadOnlyList<string>? roots = null)
    {
        input ??= Console.In;
        output ??= Console.Out;
        IReadOnlyList<string> effectiveRoots = roots ?? Array.Empty<string>();

        string? line;
        while ((line = input.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string? response = HandleJsonRpcRequest(line, effectiveRoots);
            if (response is not null)
            {
                output.WriteLine(response);
                output.Flush();
            }
        }

        return 0;
    }

    public static string? HandleJsonRpcRequest(string rawJson) =>
        HandleJsonRpcRequest(rawJson, roots: null);

    public static string? HandleJsonRpcRequest(string rawJson, IReadOnlyList<string>? roots)
    {
        IReadOnlyList<string> effectiveRoots = roots ?? Array.Empty<string>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            return BuildErrorResponse(null, -32700, $"Parse error: {ex.Message}");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return BuildErrorResponse(null, -32600, "Invalid Request: expected JSON object.");
            }

            bool hasId = root.TryGetProperty("id", out JsonElement idElem) && idElem.ValueKind != JsonValueKind.Undefined;
            string? idRaw = hasId ? idElem.GetRawText() : null;

            if (!root.TryGetProperty("method", out JsonElement methodElem) || methodElem.ValueKind != JsonValueKind.String)
            {
                return hasId ? BuildErrorResponse(idRaw, -32600, "Invalid Request: missing method.") : null;
            }

            string method = methodElem.GetString()!;

            // Notifications (no id) require no response.
            if (!hasId && method.StartsWith("notifications/", StringComparison.Ordinal))
            {
                return null;
            }

            return method switch
            {
                "initialize" => BuildInitializeResponse(idRaw),
                "ping" => BuildRawResultResponse(idRaw, "{}"),
                "tools/list" => BuildRawResultResponse(idRaw, $"{{\"tools\":{PrintMcpToolSchema.ToolsListJson}}}"),
                "tools/call" => HandleToolCall(idRaw, root, effectiveRoots),
                _ => hasId ? BuildErrorResponse(idRaw, -32601, $"Method not found: '{method}'.") : null,
            };
        }
    }

    private static string HandleToolCall(string? idRaw, JsonElement root, IReadOnlyList<string> roots)
    {
        if (!root.TryGetProperty("params", out JsonElement prms) || prms.ValueKind != JsonValueKind.Object ||
            !prms.TryGetProperty("name", out JsonElement nameElem) || nameElem.ValueKind != JsonValueKind.String)
        {
            return BuildErrorResponse(idRaw, -32602, "Invalid params: missing tool name.");
        }

        string toolName = nameElem.GetString()!;
        JsonElement args = prms.TryGetProperty("arguments", out JsonElement a) && a.ValueKind == JsonValueKind.Object
            ? a
            : default;

        try
        {
            (string text, byte[]? pngBytes, bool isError) = toolName switch
            {
                "print_check" => ExecutePrintCheck(args, roots),
                "print_prep" => ExecutePrintPrep(args, roots),
                "print_export" => ExecutePrintExport(args, roots),
                "print_profiles" => ExecutePrintProfiles(args),
                _ => ($"Unknown tool '{toolName}'.", null, true),
            };

            return BuildToolCallResponse(idRaw, text, pngBytes, isError);
        }
        catch (PrintException ex)
        {
            return BuildToolCallResponse(idRaw, $"{ex.Kind}: {ex.Message}", null, isError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            return BuildToolCallResponse(idRaw, $"AccessDenied: {ex.Message}", null, isError: true);
        }
        catch (Exception ex)
        {
            return BuildToolCallResponse(idRaw, $"Internal error: {ex.Message}", null, isError: true);
        }
    }

    private static (string Text, byte[]? Png, bool IsError) ExecutePrintCheck(
        JsonElement args,
        IReadOnlyList<string> roots)
    {
        string? heatmapPath = GetOptionalString(args, "heatmap");
        CheckOutPaths(roots, heatmapPath);
        LoadedGeometry geom = LoadFromArgs(args, roots);
        (PrinterProfile printer, MaterialProfile material) = ResolveHardware(args);
        DfmReport report = DfmAuditor.Audit(geom, printer, material, DfmOptions.Default);

        byte[]? heatmapPng = null;
        if (!string.IsNullOrWhiteSpace(heatmapPath))
        {
            int size = GetOptionalInt(args, "size", 512);
            heatmapPng = HeatmapRenderer.RenderGeometryHeatmapPng(geom, report, size);
            EnsureParentDir(heatmapPath);
            File.WriteAllBytes(heatmapPath, heatmapPng);
        }

        string json = SerializeDfmSummaryJson(geom, report, orient: null, exportPath: null, heatmapPath: heatmapPath);
        return (json, heatmapPng, false);
    }

    private static (string Text, byte[]? Png, bool IsError) ExecutePrintPrep(
        JsonElement args,
        IReadOnlyList<string> roots)
    {
        string? outPath = GetOptionalString(args, "out");
        string? heatmapPath = GetOptionalString(args, "heatmap");
        CheckOutPaths(roots, outPath, heatmapPath);
        LoadedGeometry geom = LoadFromArgs(args, roots);
        (PrinterProfile printer, MaterialProfile material) = ResolveHardware(args);
        MultiPartOrientResult oriented = AutoOrientationSolver.AutoOrientAssembly(geom, printer, material, DfmOptions.Default);

        if (!string.IsNullOrWhiteSpace(outPath))
        {
            ImmutableHashSet<string>? mods = GetOptionalStringSet(args, "modifiers");
            var opts = new Export3mfOptions(printer, material, ModifierPartNames: mods);
            byte[] bytes = PrintExporter.ExportByExtension(oriented.OrientedGeometry, Path.GetExtension(outPath), opts);
            EnsureParentDir(outPath);
            File.WriteAllBytes(outPath, bytes);
        }

        byte[]? heatmapPng = null;
        if (!string.IsNullOrWhiteSpace(heatmapPath))
        {
            int size = GetOptionalInt(args, "size", 512);
            heatmapPng = HeatmapRenderer.RenderGeometryHeatmapPng(oriented.OrientedGeometry, oriented.Report, size);
            EnsureParentDir(heatmapPath);
            File.WriteAllBytes(heatmapPath, heatmapPng);
        }

        string json = SerializeDfmSummaryJson(oriented.OrientedGeometry, oriented.Report, oriented, outPath, heatmapPath);
        return (json, heatmapPng, false);
    }

    private static (string Text, byte[]? Png, bool IsError) ExecutePrintExport(
        JsonElement args,
        IReadOnlyList<string> roots)
    {
        string? outPath = GetOptionalString(args, "out");
        if (string.IsNullOrWhiteSpace(outPath))
        {
            throw new PrintException(PrintErrorKind.Export, "Missing required argument 'out'.");
        }

        CheckOutPaths(roots, outPath);
        LoadedGeometry geom = LoadFromArgs(args, roots);
        (PrinterProfile printer, MaterialProfile material) = ResolveHardware(args);

        bool doOrient = GetOptionalBool(args, "orient", defaultValue: false);
        MultiPartOrientResult? oriented = null;
        if (doOrient)
        {
            oriented = AutoOrientationSolver.AutoOrientAssembly(geom, printer, material, DfmOptions.Default);
            geom = oriented.OrientedGeometry;
        }

        string ext = Path.GetExtension(outPath).TrimStart('.').ToLowerInvariant();
        ImmutableHashSet<string>? mods = GetOptionalStringSet(args, "modifiers");
        var opts = new Export3mfOptions(printer, material, ModifierPartNames: mods);
        byte[] bytes = PrintExporter.ExportByExtension(geom, ext, opts);
        EnsureParentDir(outPath);
        File.WriteAllBytes(outPath, bytes);

        using var ms = new MemoryStream(512);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", true);
            w.WriteString("out", outPath);
            w.WriteString("format", ext);
            w.WriteString("output_unit", PrintUnitBridge.ExportFormatOutputUnit(ext));
            w.WriteNumber("bytes", bytes.Length);
            w.WriteString("printer", printer.Id);
            w.WriteString("material", material.Id);
            w.WriteString("unit_inferred", geom.UnitScale.SourceUnitLabel);
            w.WriteBoolean("oriented", doOrient);
            if (oriented is not null)
            {
                w.WriteBoolean("rotated_from_input", oriented.RotatedFromInput);
                w.WriteBoolean("printable", oriented.Report.Printable);
            }

            w.WriteEndObject();
        }

        return (Encoding.UTF8.GetString(ms.ToArray()), null, false);
    }

    private static (string Text, byte[]? Png, bool IsError) ExecutePrintProfiles(JsonElement args)
    {
        string? printerId = GetOptionalString(args, "printer");
        string? materialId = GetOptionalString(args, "material");
        string? insertId = GetOptionalString(args, "insert");
        PrintTech? tech = PrintCatalog.ParseTech(GetOptionalString(args, "tech"));

        using var ms = new MemoryStream(2048);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", true);

            if (!string.IsNullOrWhiteSpace(printerId))
            {
                WritePrinterDetail(w, "printer", PrintCatalog.GetPrinter(printerId));
            }
            else if (!string.IsNullOrWhiteSpace(materialId))
            {
                WriteMaterialDetail(w, "material", PrintCatalog.GetMaterial(materialId));
            }
            else if (!string.IsNullOrWhiteSpace(insertId))
            {
                WriteInsertDetail(w, "heat_insert", PrintCatalog.GetHeatInsert(insertId));
            }
            else
            {
                w.WritePropertyName("printers");
                w.WriteStartArray();
                foreach (PrinterProfile p in PrintCatalog.ListPrinters(tech))
                {
                    w.WriteStartObject();
                    w.WriteString("id", p.Id);
                    w.WriteString("name", p.Name);
                    w.WriteString("tech", p.Tech.ToString().ToLowerInvariant());
                    w.WriteString("build_mm", string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:0.##}x{1:0.##}x{2:0.##}",
                        p.BuildXMm,
                        p.BuildYMm,
                        p.BuildZMm));
                    w.WriteNumber("slots", p.MultiMaterialSlots);
                    w.WriteEndObject();
                }

                w.WriteEndArray();

                w.WritePropertyName("materials");
                w.WriteStartArray();
                foreach (MaterialProfile m in PrintCatalog.ListMaterials(tech))
                {
                    w.WriteStartObject();
                    w.WriteString("id", m.Id);
                    w.WriteString("tech", m.Tech.ToString().ToLowerInvariant());
                    w.WriteNumber("min_wall_mm", m.MinWallMm);
                    w.WriteNumber("max_overhang_deg", m.MaxOverhangDeg);
                    w.WriteNumber("min_clearance_mm", m.MinClearanceMm);
                    w.WriteEndObject();
                }

                w.WriteEndArray();

                w.WritePropertyName("heat_inserts");
                w.WriteStartArray();
                foreach (HeatInsertSpec h in PrintCatalog.HeatInserts)
                {
                    w.WriteStartObject();
                    w.WriteString("id", h.Id);
                    w.WriteNumber("pilot_mm", h.PilotHoleDiameterMm);
                    w.WriteNumber("depth_mm", h.BlindDepthMm);
                    w.WriteNumber("min_boss_od_mm", h.MinBossOdMm);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            w.WriteEndObject();
        }

        return (Encoding.UTF8.GetString(ms.ToArray()), null, false);
    }

    internal static string SerializeDfmSummaryJson(
        LoadedGeometry geom,
        DfmReport report,
        MultiPartOrientResult? orient,
        string? exportPath,
        string? heatmapPath) =>
        SerializeDfmJson(geom, report, JsonDetail.Compact, orient, exportPath, heatmapPath);

    internal static string SerializeDfmJson(
        LoadedGeometry geom,
        DfmReport report,
        JsonDetail detail,
        MultiPartOrientResult? orient,
        string? exportPath,
        string? heatmapPath)
    {
        using var ms = new MemoryStream(2048);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", true);
            w.WriteBoolean("printable", report.Printable);
            w.WriteString("printer", report.PrinterId);
            w.WriteString("material", report.MaterialId);
            w.WriteString("unit_inferred", geom.UnitScale.SourceUnitLabel);
            w.WriteNumber("scale_to_mm", geom.UnitScale.ScaleToMm);
            if (geom.MeshUnit is not null)
            {
                w.WriteString("mesh_unit", geom.MeshUnit.Value.ShortCode);
            }

            if (!string.IsNullOrWhiteSpace(geom.UnitScale.Warning))
            {
                w.WriteString("unit_warning", geom.UnitScale.Warning);
            }

            if (!string.IsNullOrWhiteSpace(exportPath))
            {
                w.WriteString("out", exportPath);
            }

            if (!string.IsNullOrWhiteSpace(heatmapPath))
            {
                w.WriteString("heatmap", heatmapPath);
            }

            w.WritePropertyName("checks");
            w.WriteStartObject();
            foreach (KeyValuePair<string, DfmCheckStatus> kv in report.Checks)
            {
                w.WriteString(kv.Key, kv.Value.ToString().ToLowerInvariant());
            }

            w.WriteEndObject();

            if (detail == JsonDetail.Summary)
            {
                SummaryDfmReport summary = SummaryDfmReport.From(report);
                w.WriteNumber("issue_count", summary.IssueCount);
                w.WriteNumber("fail_count", summary.FailCount);
                w.WriteNumber("warn_count", summary.WarnCount);
                WriteDoubleArray(w, "size_mm", summary.SizeMm);
                w.WriteNumber("volume_mm3", Math.Round(summary.VolumeMm3, 3));
                w.WriteNumber("est_mass_g", Math.Round(summary.EstMassG, 2));
                w.WriteNumber("est_print_time_min", Math.Round(summary.EstPrintTimeMin, 1));
            }
            else
            {
                w.WritePropertyName("stats");
                w.WriteStartObject();
                WriteDoubleArray(w, "size_mm", report.Stats.SizeMm);
                w.WriteNumber("volume_mm3", Math.Round(report.Stats.VolumeMm3, 3));
                w.WriteNumber("est_mass_g", Math.Round(report.Stats.EstMassG, 2));
                w.WriteNumber("est_print_time_min", Math.Round(report.Stats.EstPrintTimeMin, 1));
                w.WriteNumber("bed_contact_mm2", Math.Round(report.Stats.BedContactAreaMm2, 2));
                w.WriteNumber("overhang_mm2", Math.Round(report.Stats.OverhangAreaMm2, 2));
                w.WriteNumber("floating_islands", report.Stats.FloatingIslandCount);
                w.WriteNumber("unsupported_ceilings", report.Stats.UnsupportedCeilingCount);
                if (report.Stats.MinWallMm.HasValue)
                {
                    w.WriteNumber("min_wall_mm", Math.Round(report.Stats.MinWallMm.Value, 3));
                }

                if (report.Stats.MinPartClearanceMm.HasValue)
                {
                    w.WriteNumber("min_clearance_mm", Math.Round(report.Stats.MinPartClearanceMm.Value, 3));
                }

                w.WriteNumber("unique_materials", report.Stats.UniqueMaterials);
                w.WriteNumber("ams_swaps", report.Stats.AmsSwapCount);
                w.WriteNumber("purge_mass_g", Math.Round(report.Stats.PurgeMassG, 2));
                w.WriteBoolean("watertight", report.Stats.Watertight);
                w.WriteEndObject();

                w.WritePropertyName("issues");
                w.WriteStartArray();
                foreach (DfmIssue issue in report.Issues)
                {
                    w.WriteStartObject();
                    w.WriteString("check", issue.Check);
                    w.WriteString("severity", issue.Severity.ToString().ToLowerInvariant());
                    w.WriteString("message", issue.Message);
                    w.WriteNumber("count", issue.Count);
                    if (detail == JsonDetail.Full)
                    {
                        w.WritePropertyName("affected_faces");
                        w.WriteStartArray();
                        foreach (int fi in issue.AffectedFaces)
                        {
                            w.WriteNumberValue(fi);
                        }

                        w.WriteEndArray();
                    }

                    w.WriteEndObject();
                }

                w.WriteEndArray();

                if (detail == JsonDetail.Full)
                {
                    w.WritePropertyName("face_severities");
                    w.WriteStartArray();
                    foreach (FaceSeverity sev in report.FaceSeverities)
                    {
                        w.WriteNumberValue((int)sev);
                    }

                    w.WriteEndArray();
                }
            }

            if (orient is not null)
            {
                w.WritePropertyName("orientation");
                w.WriteStartObject();
                w.WriteBoolean("rotated_from_input", orient.RotatedFromInput);
                w.WriteString("source", orient.Best.Source);
                w.WriteNumber("candidates_evaluated", orient.CandidatesEvaluated);
                w.WriteNumber("score", Math.Round(orient.Best.Score, 2));
                WriteDoubleArray(w, "rotation_deg", orient.Best.RotationDeg);
                w.WriteEndObject();
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void CheckOutPaths(IReadOnlyList<string> roots, params string?[] paths)
    {
        if (roots.Count == 0)
        {
            return;
        }

        foreach (string? p in paths)
        {
            if (!string.IsNullOrWhiteSpace(p))
            {
                FsRootsPolicy.CheckInsideRoots(roots, p, "output path");
            }
        }
    }

    private static LoadedGeometry LoadFromArgs(JsonElement args, IReadOnlyList<string> roots)
    {
        UnitMode unitMode = PrintUnitBridge.ParseUnitMode(GetOptionalString(args, "unit"));
        string? path = GetOptionalString(args, "path");
        string? script = GetOptionalString(args, "script");

        if (!string.IsNullOrWhiteSpace(path))
        {
            string resolved = roots.Count > 0
                ? FsRootsPolicy.CheckInsideRoots(roots, path, "input path")
                : path;
            return PrintInputLoader.LoadFromPath(resolved, unitMode, strict: true);
        }

        if (!string.IsNullOrWhiteSpace(script))
        {
            return PrintInputLoader.LoadFormaScript(script, "inline.sculta", unitMode, strict: true);
        }

        throw PrintException.InvalidMesh("Provide either 'path' or 'script'.");
    }

    private static (PrinterProfile Printer, MaterialProfile Material) ResolveHardware(JsonElement args)
    {
        string printerId = GetOptionalString(args, "printer") ?? PrintCatalog.DefaultPrinterId;
        PrinterProfile printer = PrintCatalog.GetPrinter(printerId);

        string? matId = GetOptionalString(args, "material");
        MaterialProfile material = string.IsNullOrWhiteSpace(matId)
            ? PrintCatalog.DefaultMaterialForPrinter(printer)
            : PrintCatalog.GetMaterial(matId);

        return (printer, material);
    }

    private static void WritePrinterDetail(Utf8JsonWriter w, string propName, PrinterProfile p)
    {
        w.WritePropertyName(propName);
        w.WriteStartObject();
        w.WriteString("id", p.Id);
        w.WriteString("name", p.Name);
        w.WriteString("manufacturer", p.Manufacturer);
        w.WriteString("tech", p.Tech.ToString().ToLowerInvariant());
        w.WriteString("kinematics", p.Kinematics.ToString());
        WriteDoubleArray(w, "build_mm", [p.BuildXMm, p.BuildYMm, p.BuildZMm]);
        w.WriteNumber("default_nozzle_mm", p.DefaultNozzleMm);
        w.WriteNumber("default_layer_height_mm", p.DefaultLayerHeightMm);
        w.WriteNumber("default_overhang_deg", p.DefaultOverhangDeg);
        w.WriteNumber("min_wall_mm", p.MinWallMm);
        w.WriteNumber("min_clearance_mm", p.MinClearanceMm);
        w.WriteNumber("max_bridge_mm", p.MaxBridgeMm);
        w.WriteBoolean("enclosed", p.Enclosed);
        w.WriteBoolean("hardened_nozzle", p.HardenedNozzle);
        w.WriteNumber("multi_material_slots", p.MultiMaterialSlots);
        w.WriteNumber("toolheads", p.Toolheads);
        w.WriteString("notes", p.Notes);
        w.WriteEndObject();
    }

    private static void WriteMaterialDetail(Utf8JsonWriter w, string propName, MaterialProfile m)
    {
        w.WritePropertyName(propName);
        w.WriteStartObject();
        w.WriteString("id", m.Id);
        w.WriteString("name", m.Name);
        w.WriteString("tech", m.Tech.ToString().ToLowerInvariant());
        w.WriteNumber("density_g_cm3", m.DensityGPerCm3);
        w.WriteBoolean("requires_enclosure", m.RequiresEnclosure);
        w.WriteBoolean("requires_hardened_nozzle", m.RequiresHardenedNozzle);
        w.WriteNumber("shrinkage_pct", m.ShrinkagePct);
        w.WriteNumber("max_bridge_mm", m.MaxBridgeMm);
        w.WriteNumber("max_overhang_deg", m.MaxOverhangDeg);
        w.WriteNumber("min_wall_mm", m.MinWallMm);
        w.WriteNumber("min_clearance_mm", m.MinClearanceMm);
        w.WriteEndObject();
    }

    private static void WriteInsertDetail(Utf8JsonWriter w, string propName, HeatInsertSpec h)
    {
        w.WritePropertyName(propName);
        w.WriteStartObject();
        w.WriteString("id", h.Id);
        w.WriteNumber("insert_od_mm", h.InsertOdMm);
        w.WriteNumber("insert_length_mm", h.InsertLengthMm);
        w.WriteNumber("pilot_hole_diameter_mm", h.PilotHoleDiameterMm);
        w.WriteNumber("blind_depth_mm", h.BlindDepthMm);
        w.WriteNumber("min_boss_od_mm", h.MinBossOdMm);
        w.WriteNumber("lead_in_chamfer_mm", h.LeadInChamferMm);
        w.WriteEndObject();
    }

    private static void WriteDoubleArray(Utf8JsonWriter w, string name, double[] values)
    {
        w.WritePropertyName(name);
        w.WriteStartArray();
        foreach (double v in values)
        {
            w.WriteNumberValue(Math.Round(v, 3));
        }

        w.WriteEndArray();
    }

    private static string BuildInitializeResponse(string? idRaw)
    {
        string result =
            "{\"protocolVersion\":\"" + PrintMcpToolSchema.ProtocolVersion +
            "\",\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"" +
            PrintMcpToolSchema.ServerName + "\",\"version\":\"" +
            PrintMcpToolSchema.ServerVersion + "\"}}";
        return BuildRawResultResponse(idRaw, result);
    }

    private static string BuildRawResultResponse(string? idRaw, string resultJson) =>
        $"{{\"jsonrpc\":\"2.0\",\"id\":{idRaw ?? "null"},\"result\":{resultJson}}}";

    private static string BuildToolCallResponse(string? idRaw, string text, byte[]? pngBytes, bool isError)
    {
        using var ms = new MemoryStream(1024 + (pngBytes?.Length ?? 0));
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            if (idRaw is not null)
            {
                w.WriteRawValue(idRaw);
            }
            else
            {
                w.WriteNullValue();
            }

            w.WritePropertyName("result");
            w.WriteStartObject();
            w.WritePropertyName("content");
            w.WriteStartArray();

            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", text);
            w.WriteEndObject();

            if (!isError && pngBytes is { Length: > 0 })
            {
                w.WriteStartObject();
                w.WriteString("type", "image");
                w.WriteString("data", Convert.ToBase64String(pngBytes));
                w.WriteString("mimeType", "image/png");
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteBoolean("isError", isError);
            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string BuildErrorResponse(string? idRaw, int code, string message)
    {
        using var ms = new MemoryStream(256);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            if (idRaw is not null)
            {
                w.WriteRawValue(idRaw);
            }
            else
            {
                w.WriteNullValue();
            }

            w.WritePropertyName("error");
            w.WriteStartObject();
            w.WriteNumber("code", code);
            w.WriteString("message", message);
            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string? GetOptionalString(JsonElement obj, string prop) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(prop, out JsonElement val) &&
        val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static int GetOptionalInt(JsonElement obj, string prop, int defaultValue) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(prop, out JsonElement val) &&
        val.ValueKind == JsonValueKind.Number &&
        val.TryGetInt32(out int parsed)
            ? parsed
            : defaultValue;

    private static bool GetOptionalBool(JsonElement obj, string prop, bool defaultValue) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(prop, out JsonElement val) &&
        (val.ValueKind == JsonValueKind.True || val.ValueKind == JsonValueKind.False)
            ? val.GetBoolean()
            : defaultValue;

    private static ImmutableHashSet<string>? GetOptionalStringSet(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object ||
            !obj.TryGetProperty(prop, out JsonElement arr) ||
            arr.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                string? s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    builder.Add(s);
                }
            }
        }

        return builder.Count > 0 ? builder.ToImmutable() : null;
    }

    private static void EnsureParentDir(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
