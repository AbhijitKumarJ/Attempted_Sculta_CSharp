using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Application.State;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;

namespace Sculta.Mcp;

internal static class McpToolDispatcher
{
    private static readonly string[] ValidViews =
    [
        "quad", "front", "back", "right", "left", "top", "iso",
    ];

    private static readonly string[] ValidTools =
    [
        "eval", "inspect", "tx", "export",
    ];

    public static McpToolResult Dispatch(ModelingScene scene, string toolName, JsonElement args)
    {
        if (args.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            using JsonDocument emptyDoc = JsonDocument.Parse("{}");
            return DispatchCore(scene, toolName, emptyDoc.RootElement);
        }

        if (args.ValueKind != JsonValueKind.Object)
        {
            return McpToolResult.Error($"Tool '{toolName}' arguments must be a JSON object.");
        }

        return DispatchCore(scene, toolName, args);
    }

    private static McpToolResult DispatchCore(ModelingScene scene, string toolName, JsonElement args) =>
        toolName switch
        {
            "eval" => HandleEval(scene, args),
            "inspect" => HandleInspect(scene, args),
            "tx" => HandleTx(scene, args),
            "export" => HandleExport(scene, args),
            _ => UnknownToolError(toolName),
        };

    private static McpToolResult UnknownToolError(string toolName)
    {
        string? hint = ObservationFormatter.SuggestClosest(toolName, ValidTools);
        string suggest = hint is not null ? $" — did you mean '{hint}'?" : string.Empty;
        return McpToolResult.Error(
            $"Unknown tool '{toolName}'{suggest} (valid: {string.Join(", ", ValidTools)}).");
    }

    private static McpToolResult HandleEval(ModelingScene scene, JsonElement args)
    {
        if (!TryGetString(args, "code", out string? code) || code is null)
        {
            return McpToolResult.Error("eval requires string parameter 'code'.");
        }

        bool strict = GetBoolOrDefault(args, "strict", true);
        bool exportScene = GetBoolOrDefault(args, "scene", false);
        bool inlineImages = GetBoolOrDefault(args, "inline", true);
        string mode = GetStringOrDefault(args, "mode", "shaded").Trim().ToLowerInvariant();
        int size = GetIntOrDefault(args, "size", 512);
        string view = GetStringOrDefault(args, "view", "quad").Trim().ToLowerInvariant();

        if (!TryCollectPaths(args, "out", null, out List<string> outPaths, out string? pathErr))
        {
            return McpToolResult.Error(pathErr!);
        }

        if (outPaths.Count > 0)
        {
            if (size <= 0)
            {
                return McpToolResult.Error($"Invalid size {size}: expected positive integer.");
            }

            if (!IsValidView(view))
            {
                return McpToolResult.Error(
                    $"Invalid view '{view}' (valid: {string.Join("|", ValidViews)}).");
            }
        }

        Observation obs;
        try
        {
            obs = ScriptEvaluator.Evaluate(scene, code, Dialect.Pipe, strictOverride: strict);
        }
        catch (Exception ex)
        {
            return McpToolResult.Error(ex.Message);
        }

        if (outPaths.Count == 0)
        {
            return McpToolResult.Ok(obs.Text);
        }

        var sb = new StringBuilder(obs.Text.Length + outPaths.Count * 80);
        sb.Append(obs.Text);

        var pngBlocks = new List<byte[]>();
        try
        {
            ValidateOutputRoots(scene, outPaths);
            AppendMultiPartHintIfNeeded(sb, scene, exportScene, partName: null);
            for (int i = 0; i < outPaths.Count; i++)
            {
                string line = ExportSinglePath(
                    scene,
                    outPaths[i],
                    exportScene,
                    partName: null,
                    size: size,
                    view: view,
                    pngBlocks: pngBlocks,
                    mode: mode,
                    inlineImages: inlineImages);
                sb.Append('\n');
                sb.Append(line);
            }
        }
        catch (Exception ex)
        {
            return McpToolResult.Error($"{obs.Text}\nexport error: {ex.Message}");
        }

        return McpToolResult.Ok(sb.ToString(), pngBlocks);
    }

    private static McpToolResult HandleInspect(ModelingScene scene, JsonElement args)
    {
        if (TryGetString(args, "topic", out string? topic) && !string.IsNullOrWhiteSpace(topic))
        {
            try
            {
                return McpToolResult.Ok(SpecCatalog.GetTopic(topic));
            }
            catch (ArgumentException ex)
            {
                return McpToolResult.Error(ex.Message);
            }
        }

        if (GetBoolOrDefault(args, "lint", false))
        {
            LintReport report = scene.Lint(includeRawBox: false);
            return McpToolResult.Ok(FormatLintFullText(report));
        }

        if (TryGetString(args, "part", out string? partName) && !string.IsNullOrWhiteSpace(partName))
        {
            try
            {
                string partText = scene.ObservePart(partName);
                SceneSyncStatus sync = scene.GetSyncStatus(includeWhenFresh: true);
                if (!partText.Contains("sync:", StringComparison.Ordinal))
                {
                    partText = $"{partText}\n{sync.Text}";
                }

                return McpToolResult.Ok(partText);
            }
            catch (Exception ex)
            {
                return McpToolResult.Error(ex.Message);
            }
        }

        Observation obs = scene.Observe(elapsedMs: 0.0);
        return McpToolResult.Ok(obs.Text);
    }

    private static McpToolResult HandleTx(ModelingScene scene, JsonElement args)
    {
        if (!TryGetString(args, "action", out string? rawAction) || string.IsNullOrWhiteSpace(rawAction))
        {
            return McpToolResult.Error(
                "tx requires 'action' (valid: checkpoint, rollback, undo, reset).");
        }

        string action = rawAction.Trim().ToLowerInvariant();
        string tag = GetStringOrDefault(args, "tag", "default");

        try
        {
            switch (action)
            {
                case "checkpoint":
                    scene.Checkpoint(tag);
                    return McpToolResult.Ok(
                        string.Create(CultureInfo.InvariantCulture,
                            $"OK checkpoint '{tag}' (rev=r{scene.Revision}, parts={scene.PartNames.Count})"));

                case "rollback":
                {
                    scene.Rollback(tag);
                    Observation obs = scene.Observe(elapsedMs: 0.0);
                    return McpToolResult.Ok($"OK rollback '{tag}'\n{obs.Text}");
                }

                case "undo":
                {
                    scene.Undo();
                    Observation obs = scene.Observe(elapsedMs: 0.0);
                    return McpToolResult.Ok($"OK undo\n{obs.Text}");
                }

                case "reset":
                    scene.Reset();
                    return McpToolResult.Ok(
                        string.Create(CultureInfo.InvariantCulture,
                            $"OK reset (rev=r{scene.Revision}, parts=0)"));

                default:
                {
                    string[] validActions = ["checkpoint", "rollback", "undo", "reset"];
                    string? hint = ObservationFormatter.SuggestClosest(action, validActions);
                    string suggest = hint is not null ? $" — did you mean '{hint}'?" : string.Empty;
                    return McpToolResult.Error(
                        $"Unknown tx action '{rawAction}'{suggest} (valid: checkpoint, rollback, undo, reset).");
                }
            }
        }
        catch (Exception ex)
        {
            return McpToolResult.Error(ex.Message);
        }
    }

    private static McpToolResult HandleExport(ModelingScene scene, JsonElement args)
    {
        if (!TryCollectPaths(args, "path", "paths", out List<string> targetPaths, out string? pathErr))
        {
            return McpToolResult.Error(pathErr!);
        }

        if (targetPaths.Count == 0)
        {
            return McpToolResult.Error("export requires 'path' (string) or 'paths' (non-empty string array).");
        }

        string? partName = TryGetString(args, "part", out string? p) && !string.IsNullOrWhiteSpace(p) ? p : null;
        bool exportScene = GetBoolOrDefault(args, "scene", false);
        bool inlineImages = GetBoolOrDefault(args, "inline", true);
        string mode = GetStringOrDefault(args, "mode", "shaded").Trim().ToLowerInvariant();
        int size = GetIntOrDefault(args, "size", 512);
        string view = GetStringOrDefault(args, "view", "quad").Trim().ToLowerInvariant();

        if (size <= 0)
        {
            return McpToolResult.Error($"Invalid size {size}: expected positive integer.");
        }

        if (!IsValidView(view))
        {
            return McpToolResult.Error(
                $"Invalid view '{view}' (valid: {string.Join("|", ValidViews)}).");
        }

        var lines = new StringBuilder(targetPaths.Count * 80);
        var pngBlocks = new List<byte[]>();

        try
        {
            ValidateOutputRoots(scene, targetPaths);
            for (int i = 0; i < targetPaths.Count; i++)
            {
                if (lines.Length > 0) lines.Append('\n');
                lines.Append(ExportSinglePath(scene, targetPaths[i], exportScene, partName, size, view, pngBlocks, mode, inlineImages));
            }

            AppendMultiPartHintIfNeeded(lines, scene, exportScene, partName);
        }
        catch (Exception ex)
        {
            return McpToolResult.Error(ex.Message);
        }

        return McpToolResult.Ok(lines.ToString(), pngBlocks);
    }

    private static string ExportSinglePath(
        ModelingScene scene,
        string path,
        bool exportScene,
        string? partName,
        int size,
        string view,
        List<byte[]> pngBlocks,
        string mode = "shaded",
        bool inlineImages = true)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Export path must not be empty.");
        }

        string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        string scopeLabel = exportScene
            ? "scene"
            : (partName ?? scene.LastModifiedPartName ?? "part");

        if (ext == "png")
        {
            byte[] png = scene.RenderPngBytes(size: size, view: view, scene: exportScene, partName: partName, mode: mode);
            EnsureParentDirectory(path);
            File.WriteAllBytes(path, png);
            if (inlineImages) pngBlocks.Add(png);
            return string.Create(CultureInfo.InvariantCulture,
                $"exported {scopeLabel} {view} preview ({size}px) -> {path} ({png.Length} bytes)");
        }

        EnsureParentDirectory(path);
        scene.ExportToFile(
            path: path,
            scene: exportScene,
            partName: partName,
            pngSize: size,
            view: view,
            mode: mode);

        long fileLen = File.Exists(path) ? new FileInfo(path).Length : 0;
        return string.Create(CultureInfo.InvariantCulture,
            $"exported {scopeLabel} -> {path} ({fileLen} bytes)");
    }

    private static void ValidateOutputRoots(ModelingScene scene, List<string> paths)
    {
        IReadOnlyList<string> roots = scene.Policy.FsImportRoots;
        if (roots.Count == 0)
        {
            return;
        }

        for (int i = 0; i < paths.Count; i++)
        {
            FsRootsPolicy.CheckInsideRoots(roots, paths[i], "output path");
        }
    }

    private static void AppendMultiPartHintIfNeeded(
        StringBuilder sb,
        ModelingScene scene,
        bool exportScene,
        string? partName)
    {
        if (!exportScene && partName is null && scene.PartNames.Count > 1)
        {
            string exported = scene.LastModifiedPartName ?? scene.PartNames[^1];
            sb.Append($"\nnote: scene has {scene.PartNames.Count} parts; exported only '{exported}'. Pass scene=true to export all parts.");
        }
    }

    private static bool TryCollectPaths(
        JsonElement args,
        string primaryProp,
        string? secondaryProp,
        out List<string> paths,
        out string? error)
    {
        paths = [];
        error = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (!AppendPathsFromProperty(args, primaryProp, paths, seen, out error))
        {
            return false;
        }

        if (secondaryProp is not null && !AppendPathsFromProperty(args, secondaryProp, paths, seen, out error))
        {
            return false;
        }

        return true;
    }

    private static bool AppendPathsFromProperty(
        JsonElement args,
        string propName,
        List<string> paths,
        HashSet<string> seen,
        out string? error)
    {
        error = null;
        if (!args.TryGetProperty(propName, out JsonElement el) || el.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            string? s = el.GetString();
            if (string.IsNullOrWhiteSpace(s))
            {
                error = $"Parameter '{propName}' must not contain empty paths.";
                return false;
            }

            if (seen.Add(s))
            {
                paths.Add(s);
            }

            return true;
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in el.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    error = $"Parameter '{propName}' array elements must be strings.";
                    return false;
                }

                string? s = item.GetString();
                if (string.IsNullOrWhiteSpace(s))
                {
                    error = $"Parameter '{propName}' must not contain empty paths.";
                    return false;
                }

                if (seen.Add(s))
                {
                    paths.Add(s);
                }
            }

            return true;
        }

        error = $"Parameter '{propName}' must be a string or array of strings.";
        return false;
    }

    private static string FormatLintFullText(LintReport report)
    {
        var sb = new StringBuilder(256);
        if (report.Findings.Length == 0)
        {
            sb.Append("OK lint: 0 findings");
        }
        else
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"LINT: {report.Findings.Length} finding(s)"));
            for (int i = 0; i < report.Findings.Length; i++)
            {
                LintFinding f = report.Findings[i];
                string sev = f.Severity == LintSeverity.Warn ? "WARN" : "INFO";
                sb.Append($"\n- [{sev}|{f.Code}] {f.Part}: {f.Message}");
            }
        }

        if (report.Contacts.Length > 0)
        {
            sb.Append("\ncontacts: ");
            for (int i = 0; i < report.Contacts.Length; i++)
            {
                PartContact c = report.Contacts[i];
                if (i > 0) sb.Append(", ");
                string kindLabel = c.Kind switch
                {
                    ContactKind.Intersecting => "INTERSECTING",
                    ContactKind.FlushContact => "CONTACT",
                    ContactKind.NearGap => "NEAR_GAP",
                    _ => "DISJOINT",
                };

                if (c.MinDistance > 0.0)
                {
                    sb.Append(string.Create(CultureInfo.InvariantCulture,
                        $"{c.PartA}<->{c.PartB}={kindLabel}({c.MinDistance:F4})"));
                }
                else
                {
                    sb.Append($"{c.PartA}<->{c.PartB}={kindLabel}");
                }
            }
        }

        return sb.ToString();
    }

    private static bool IsValidView(string view) => Array.IndexOf(ValidViews, view) >= 0;

    private static bool TryGetString(JsonElement obj, string prop, out string? value)
    {
        if (obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString();
            return true;
        }

        value = null;
        return false;
    }

    private static string GetStringOrDefault(JsonElement obj, string prop, string defaultValue) =>
        TryGetString(obj, prop, out string? v) && v is not null ? v : defaultValue;

    private static bool GetBoolOrDefault(JsonElement obj, string prop, bool defaultValue)
    {
        if (obj.TryGetProperty(prop, out JsonElement el) &&
            el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return el.GetBoolean();
        }

        return defaultValue;
    }

    private static int GetIntOrDefault(JsonElement obj, string prop, int defaultValue)
    {
        if (obj.TryGetProperty(prop, out JsonElement el) &&
            el.ValueKind == JsonValueKind.Number &&
            el.TryGetInt32(out int v))
        {
            return v;
        }

        return defaultValue;
    }

    private static void EnsureParentDirectory(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
