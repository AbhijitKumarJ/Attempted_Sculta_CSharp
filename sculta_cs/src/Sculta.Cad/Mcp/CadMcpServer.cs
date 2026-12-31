using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Cad.CncDfm;
using Sculta.Cad.Fits;
using Sculta.Cad.Params;
using Sculta.Cad.Serialization;
using Sculta.Cad.SpatialProbe;
using Sculta.Cad.StepImport;

namespace Sculta.Cad.Mcp;

/// <summary>
/// Opt-in JSON-RPC 2.0 stdio MCP server for <c>sculta-cad</c> exposing 6 focused
/// mechanical CAD tools: <c>cad_inspect_step</c>, <c>cad_import_step</c>,
/// <c>cad_cnc_check</c>, <c>cad_iso_fit</c>, <c>cad_params</c>, and <c>cad_probe</c>.
/// Port of <c>sculta-cad/src/mcp.rs</c>.
/// </summary>
public static class CadMcpServer
{
    public const string ProtocolVersion = "2024-11-05";
    public const string ServerName = "sculta-cad";
    public const string ServerVersion = "0.1.0";

    public const string ToolsListJson = """[{"name":"cad_inspect_step","description":"Inspect a STEP (.step/.stp) file or inline STEP text: schema, units, assembly hierarchy, AP214 colors, and analytic/NURBS surface counts.","inputSchema":{"type":"object","properties":{"input":{"type":"string","description":"Path to .step/.stp file or inline ISO-10303-21 text"}},"required":["input"]}},{"name":"cad_import_step","description":"Import a STEP (.step/.stp) file into Sculta geometry (preserving analytic surfaces & colors) and optionally export to .glb/.png/.svg/.3mf/.stl/.obj/.step. Check watertight, skipped_faces and open_parts.","inputSchema":{"type":"object","properties":{"input":{"type":"string"},"out":{"type":"string","description":"Optional output file path (.glb, .png, .svg, .3mf, .stl, .obj, .step)"},"view":{"type":"string","enum":["quad","iso","front","back","right","left","top"]},"size":{"type":"integer"}},"required":["input"]}},{"name":"cad_cnc_check","description":"Audit CNC machinability (6 analytic checks: watertight, bore L/D, internal corners, thin walls, standard drills, setups) on .sculta/.step/.glb/.obj/.stl or inline Sculta-Pipe.","inputSchema":{"type":"object","properties":{"input":{"type":"string"},"machine":{"type":"string","enum":["3axis","5axis","lathe"]},"material":{"type":"string","enum":["alu6061","steel304","brass360","delrin"]},"min_endmill_radius_mm":{"type":"number"},"scale_to_mm":{"type":"number"}},"required":["input"]}},{"name":"cad_iso_fit","description":"Compute an ISO 286-1/2 hole/shaft fit (e.g. nominal_mm=20, hole='H7', shaft='g6') or look up ISO metric fastener clearance/tap/counterbore dims (fastener='M3' or 'all').","inputSchema":{"type":"object","properties":{"nominal_mm":{"type":"number"},"hole":{"type":"string"},"shaft":{"type":"string"},"fastener":{"type":"string","description":"Optional metric fastener size (M2..M12 or 'all')"}}}},{"name":"cad_params","description":"Extract slider parameter schema from a .sculta script, apply bounded overrides, compute variant drift, and optionally evaluate/export updated geometry.","inputSchema":{"type":"object","properties":{"input":{"type":"string","description":"Path to .sculta file or inline Sculta-Pipe script"},"overrides":{"type":"object","additionalProperties":{"type":"number"}},"enforce_bounds":{"type":"boolean"},"out":{"type":"string","description":"Optional output path (.glb, .step, .3mf, .stl, .svg, .png)"},"view":{"type":"string"},"size":{"type":"integer"}},"required":["input"]}},{"name":"cad_probe","description":"Probe the closest analytic surface (Plane, Cylinder diameter/axis, Cone, Sphere, Torus) to a 3D point, or verify persistent Named Spot anchors after a rebuild.","inputSchema":{"type":"object","properties":{"input":{"type":"string"},"point":{"type":"array","items":{"type":"number"},"minItems":3,"maxItems":3},"part":{"type":"string"},"anchors":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"part":{"type":"string"},"point":{"type":"array","items":{"type":"number"}},"expected_normal":{"type":"array","items":{"type":"number"}}},"required":["name","point"]}},"pos_tol":{"type":"number"},"detach_tol":{"type":"number"},"normal_tol_deg":{"type":"number"}},"required":["input"]}}]""";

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
            if (!hasId || method.StartsWith("notifications/", StringComparison.Ordinal))
            {
                return null;
            }

            return method switch
            {
                "initialize" => BuildInitializeResponse(idRaw),
                "ping" => BuildRawResultResponse(idRaw, "{}"),
                "tools/list" => BuildRawResultResponse(idRaw, $"{{\"tools\":{ToolsListJson}}}"),
                "tools/call" => HandleToolCall(idRaw, root, effectiveRoots),
                _ => BuildErrorResponse(idRaw, -32601, $"Method not found: {method}"),
            };
        }
    }

    private static string HandleToolCall(string? idRaw, JsonElement root, IReadOnlyList<string> roots)
    {
        JsonElement prms = root.TryGetProperty("params", out JsonElement p) && p.ValueKind == JsonValueKind.Object ? p : default;
        string toolName = prms.ValueKind == JsonValueKind.Object &&
                          prms.TryGetProperty("name", out JsonElement n) &&
                          n.ValueKind == JsonValueKind.String
            ? n.GetString()!
            : string.Empty;
        JsonElement args = prms.ValueKind == JsonValueKind.Object &&
                           prms.TryGetProperty("arguments", out JsonElement a) &&
                           a.ValueKind == JsonValueKind.Object
            ? a
            : default;

        try
        {
            string payloadJson = toolName switch
            {
                "cad_inspect_step" => ToolInspectStep(args, roots),
                "cad_import_step" => ToolImportStep(args, roots),
                "cad_cnc_check" => ToolCncCheck(args, roots),
                "cad_iso_fit" => ToolIsoFit(args),
                "cad_params" => ToolParams(args, roots),
                "cad_probe" => ToolProbe(args, roots),
                _ => throw CadException.InvalidOption($"unknown tool '{toolName}'"),
            };

            return BuildToolCallResponse(idRaw, payloadJson, isError: false);
        }
        catch (Exception ex) when (ex is CadException or UnauthorizedAccessException or IOException or InvalidOperationException or FormatException)
        {
            string errJson = JsonSerializer.Serialize(new CadErrorJson(ex.Message), CadJsonContext.Default.CadErrorJson);
            return BuildToolCallResponse(idRaw, errJson, isError: true);
        }
    }

    private static string ToolInspectStep(JsonElement args, IReadOnlyList<string> roots)
    {
        byte[] bytes = LoadStepBytesArg(args, roots);
        StepDocumentSummary summary = StepImporter.InspectBytes(bytes);
        return JsonSerializer.Serialize(summary, CadJsonContext.Default.StepDocumentSummary);
    }

    private static string ToolImportStep(JsonElement args, IReadOnlyList<string> roots)
    {
        string? outPath = GetOptString(args, "out");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            CheckRoot(roots, outPath, "output path");
        }

        byte[] bytes = LoadStepBytesArg(args, roots);
        StepImportedScene imported = StepImporter.ImportBytes(bytes);
        ImmutableArray<string> parts = ImmutableArray.CreateRange(imported.Scene.PartNames);

        CadExportInfo? exported = null;
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string view = GetOptString(args, "view") ?? "iso";
            int size = GetOptInt(args, "size", 512);
            int written = CadInputLoader.ExportSceneToPath(imported.Scene, outPath, view, size);
            exported = new CadExportInfo(outPath, written);
        }

        var result = new CadStepImportJson(
            imported.Summary,
            parts,
            imported.IsWatertight,
            imported.SkippedFaces,
            imported.OpenParts,
            exported);
        return JsonSerializer.Serialize(result, CadJsonContext.Default.CadStepImportJson);
    }

    private static string ToolCncCheck(JsonElement args, IReadOnlyList<string> roots)
    {
        string input = RequireString(args, "input");
        CncMachine machine = CncMachine.ThreeAxis;
        CncMaterial material = CncMaterial.Alu6061;
        double minEndmillR = 1.0;
        double scaleToMm = 1.0;

        if (GetOptString(args, "machine") is string m) machine = CncDfmAuditor.ParseMachine(m);
        if (GetOptString(args, "material") is string mat) material = CncDfmAuditor.ParseMaterial(mat);
        if (GetOptDouble(args, "min_endmill_radius_mm") is double r) minEndmillR = r;
        if (GetOptDouble(args, "scale_to_mm") is double s) scaleToMm = s;

        var opts = new CncOptions(machine, material, minEndmillR, scaleToMm);
        LoadedCadInput loaded = CadInputLoader.LoadPathOrInline(input, roots);
        ImmutableArray<CncReport> reports = loaded.IsScene
            ? CncDfmAuditor.AuditScene(loaded.Scene!, opts)
            : [CncDfmAuditor.AuditMesh("part", loaded.Mesh!, opts)];

        bool machinable = true;
        foreach (CncReport rep in reports)
        {
            if (rep.Overall == CncCheckStatus.Fail)
            {
                machinable = false;
                break;
            }
        }

        return JsonSerializer.Serialize(new CadCncOutputJson(machinable, reports), CadJsonContext.Default.CadCncOutputJson);
    }

    private static string ToolIsoFit(JsonElement args)
    {
        string? fastener = GetOptString(args, "fastener");
        if (!string.IsNullOrWhiteSpace(fastener))
        {
            if (fastener.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                return JsonSerializer.Serialize(
                    new CadFastenersJson(IsoFits.MetricFasteners),
                    CadJsonContext.Default.CadFastenersJson);
            }

            MetricFastenerSpec spec = IsoFits.LookupMetricFastener(fastener);
            return JsonSerializer.Serialize(spec, CadJsonContext.Default.MetricFastenerSpec);
        }

        double? nominal = GetOptDouble(args, "nominal_mm");
        if (!nominal.HasValue)
        {
            throw CadException.InvalidOption("provide either 'fastener' or ('nominal_mm', 'hole', 'shaft')");
        }

        string hole = RequireString(args, "hole");
        string shaft = RequireString(args, "shaft");
        IsoFitResult fit = IsoFits.ComputeIsoFit(nominal.Value, hole, shaft);
        return JsonSerializer.Serialize(fit, CadJsonContext.Default.IsoFitResult);
    }

    private static string ToolParams(JsonElement args, IReadOnlyList<string> roots)
    {
        string? outPath = GetOptString(args, "out");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            CheckRoot(roots, outPath, "output path");
        }

        string script = LoadScriptTextArg(args, roots);
        ParamSchema baseline = ParamSchemaService.ExtractParams(script);
        var overrides = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty("overrides", out JsonElement ovElem) &&
            ovElem.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in ovElem.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetDouble(out double num))
                {
                    throw CadException.InvalidOption($"override '{prop.Name}' must be a number");
                }

                overrides[prop.Name] = num;
            }
        }

        bool enforceBounds = GetOptBool(args, "enforce_bounds", true);
        if (overrides.Count == 0 && string.IsNullOrWhiteSpace(outPath))
        {
            return JsonSerializer.Serialize(
                new CadParamsOutputJson(baseline, ImmutableArray<ParamDelta>.Empty),
                CadJsonContext.Default.CadParamsOutputJson);
        }

        ImmutableArray<ParamDelta> deltas = ParamSchemaService.DiffParams(baseline, overrides);
        ParamEvalResult evalRes = ParamSchemaService.EvalWithParams(
            script,
            overrides,
            enforceBounds,
            strictManifold: false,
            roots: roots);
        ImmutableArray<string> parts = ImmutableArray.CreateRange(evalRes.Scene.PartNames);

        CadExportInfo? exported = null;
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string view = GetOptString(args, "view") ?? "iso";
            int size = GetOptInt(args, "size", 512);
            int written = CadInputLoader.ExportSceneToPath(evalRes.Scene, outPath, view, size);
            exported = new CadExportInfo(outPath, written);
        }

        return JsonSerializer.Serialize(
            new CadParamsOutputJson(evalRes.Schema, deltas, parts, exported),
            CadJsonContext.Default.CadParamsOutputJson);
    }

    private static string ToolProbe(JsonElement args, IReadOnlyList<string> roots)
    {
        string input = RequireString(args, "input");
        LoadedCadInput loaded = CadInputLoader.LoadPathOrInline(input, roots);

        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty("anchors", out JsonElement anchorsElem) &&
            anchorsElem.ValueKind == JsonValueKind.Array)
        {
            List<NamedAnchor> anchors = JsonSerializer.Deserialize(
                anchorsElem.GetRawText(),
                CadJsonContext.Default.ListNamedAnchor)
                ?? throw CadException.InvalidOption("invalid anchors array");
            double posTol = GetOptDouble(args, "pos_tol") ?? 0.25;
            double detachTol = GetOptDouble(args, "detach_tol") ?? 5.0;
            double normalTolDeg = GetOptDouble(args, "normal_tol_deg") ?? 10.0;

            ModelingScene scene;
            if (loaded.IsScene)
            {
                scene = loaded.Scene!;
            }
            else
            {
                scene = new ModelingScene(new ExecutionPolicy { StrictManifold = false });
                scene.PutPart("part", loaded.Mesh!);
            }

            ImmutableArray<AnchorCheckResult> results = SpatialProbeService.VerifyAnchors(
                scene,
                anchors,
                posTol,
                detachTol,
                normalTolDeg);
            return JsonSerializer.Serialize(
                new CadAnchorsOutputJson(results),
                CadJsonContext.Default.CadAnchorsOutputJson);
        }

        if (args.ValueKind != JsonValueKind.Object ||
            !args.TryGetProperty("point", out JsonElement ptElem) ||
            ptElem.ValueKind != JsonValueKind.Array ||
            ptElem.GetArrayLength() != 3)
        {
            throw CadException.InvalidOption("provide either 'point': [x,y,z] or 'anchors': [...]");
        }

        double[] point =
        [
            ptElem[0].GetDouble(),
            ptElem[1].GetDouble(),
            ptElem[2].GetDouble(),
        ];
        string? partFilter = GetOptString(args, "part");
        SurfaceProbeResult hit = loaded.IsScene
            ? SpatialProbeService.ProbeSceneSurface(loaded.Scene!, point, partFilter)
            : SpatialProbeService.ProbeMeshSurface(partFilter ?? "part", loaded.Mesh!, point);
        return JsonSerializer.Serialize(hit, CadJsonContext.Default.SurfaceProbeResult);
    }

    private static void CheckRoot(IReadOnlyList<string> roots, string path, string what)
    {
        if (roots.Count > 0)
        {
            FsRootsPolicy.CheckInsideRoots(roots, path, what);
        }
    }

    private static byte[] LoadStepBytesArg(JsonElement args, IReadOnlyList<string> roots)
    {
        string input = RequireString(args, "input").Trim();
        if (input.StartsWith("ISO-10303-21;", StringComparison.Ordinal))
        {
            return Encoding.UTF8.GetBytes(input);
        }

        CheckRoot(roots, input, "input path");
        if (!File.Exists(input))
        {
            throw CadException.Io($"failed to read '{input}': file not found");
        }

        return File.ReadAllBytes(input);
    }

    private static string LoadScriptTextArg(JsonElement args, IReadOnlyList<string> roots)
    {
        string input = RequireString(args, "input");
        string trimmed = input.Trim();
        if (!trimmed.Contains('\n', StringComparison.Ordinal) && File.Exists(trimmed))
        {
            CheckRoot(roots, trimmed, "input path");
            return File.ReadAllText(trimmed);
        }

        return input;
    }

    private static string RequireString(JsonElement obj, string key) =>
        GetOptString(obj, key) ?? throw CadException.InvalidOption($"missing required string argument '{key}'");

    private static string? GetOptString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(key, out JsonElement val) &&
        val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static double? GetOptDouble(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(key, out JsonElement val) &&
        val.ValueKind == JsonValueKind.Number &&
        val.TryGetDouble(out double d)
            ? d
            : null;

    private static int GetOptInt(JsonElement obj, string key, int fallback) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(key, out JsonElement val) &&
        val.ValueKind == JsonValueKind.Number &&
        val.TryGetInt32(out int v)
            ? v
            : fallback;

    private static bool GetOptBool(JsonElement obj, string key, bool fallback) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(key, out JsonElement val) &&
        (val.ValueKind == JsonValueKind.True || val.ValueKind == JsonValueKind.False)
            ? val.GetBoolean()
            : fallback;

    private static string BuildInitializeResponse(string? idRaw) =>
        BuildRawResultResponse(
            idRaw,
            "{\"protocolVersion\":\"" + ProtocolVersion +
            "\",\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"" +
            ServerName + "\",\"version\":\"" + ServerVersion + "\"}}");

    private static string BuildRawResultResponse(string? idRaw, string resultJson) =>
        $"{{\"jsonrpc\":\"2.0\",\"id\":{idRaw ?? "null"},\"result\":{resultJson}}}";

    private static string BuildToolCallResponse(string? idRaw, string text, bool isError)
    {
        using var ms = new MemoryStream(1024);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            if (idRaw is not null) w.WriteRawValue(idRaw); else w.WriteNullValue();
            w.WritePropertyName("result");
            w.WriteStartObject();
            w.WritePropertyName("content");
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", text);
            w.WriteEndObject();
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
            if (idRaw is not null) w.WriteRawValue(idRaw); else w.WriteNullValue();
            w.WritePropertyName("error");
            w.WriteStartObject();
            w.WriteNumber("code", code);
            w.WriteString("message", message);
            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
