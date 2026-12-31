using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Application.State;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Units;

namespace Sculta.Wasm;

public sealed class WasmSessionRuntime
{
    private readonly SortedDictionary<int, ModelingScene> _sessions = [];
    private int _nextId = 1;

    public int ActiveSessionCount => _sessions.Count;

    [SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Instance member parity with the stateful [JSExport] bridge surface.")]
    public string Spec(int dialectCode = 0, bool gbnf = false)
    {
        Dialect dialect = dialectCode == 1 ? Dialect.Compact : Dialect.Pipe;
        return SpecCatalog.GetSpec(dialect, gbnf);
    }

    [SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "Instance member parity with the stateful [JSExport] bridge surface.")]
    public string SpecTopic(string topic) => SpecCatalog.GetTopic(topic);

    public int CreateSession()
    {
        int id = _nextId++;
        var policy = ExecutionPolicy.CreateWasmDefault();
        policy.AllowFsImport = false;
        _sessions[id] = new ModelingScene(policy);
        return id;
    }

    public void FreeSession(int sessionId) => _sessions.Remove(sessionId);

    public string SetUnit(int sessionId, string unit)
    {
        ModelingScene scene = RequireSession(sessionId);
        LengthUnit parsed = LengthUnitExtensions.Parse(unit);
        scene.Unit = parsed;
        return parsed.ShortCode;
    }

    public void MarkRendered(int sessionId)
    {
        ModelingScene scene = RequireSession(sessionId);
        scene.MarkRendered();
    }

    public void InsertAsset(int sessionId, string name, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(bytes);
        ModelingScene scene = RequireSession(sessionId);
        scene.Assets[name] = bytes;
    }

    public string Eval(int sessionId, string code, int dialectCode = 0, bool strict = true)
    {
        ModelingScene scene = RequireSession(sessionId);
        Dialect dialect = dialectCode == 1 ? Dialect.Compact : Dialect.Pipe;
        Observation obs = ScriptEvaluator.Evaluate(scene, code, dialect, strictOverride: strict);
        return JsonSerializer.Serialize(obs, WasmJsonContext.Default.Observation);
    }

    public string Inspect(int sessionId)
    {
        ModelingScene scene = RequireSession(sessionId);
        Observation obs = scene.Observe(elapsedMs: 0.0);
        return JsonSerializer.Serialize(obs, WasmJsonContext.Default.Observation);
    }

    public string InspectPart(int sessionId, string partName)
    {
        ModelingScene scene = RequireSession(sessionId);
        string text = scene.ObservePart(partName);
        SceneSyncStatus sync = scene.GetSyncStatus(includeWhenFresh: true);
        if (!text.Contains("sync:", StringComparison.Ordinal))
        {
            text = $"{text}\n{sync.Text}";
        }

        return text;
    }

    public string SyncStatus(int sessionId)
    {
        ModelingScene scene = RequireSession(sessionId);
        SceneSyncStatus status = scene.GetSyncStatus(includeWhenFresh: false);
        return JsonSerializer.Serialize(status, WasmJsonContext.Default.SceneSyncStatus);
    }

    public string Lint(int sessionId, bool includeRawBox = false) =>
        LintWithProfile(sessionId, includeRawBox, profileCode: 0);

    public string LintWithProfile(int sessionId, bool includeRawBox, int profileCode)
    {
        ModelingScene scene = RequireSession(sessionId);
        LintProfile profile = profileCode switch
        {
            0 => LintProfile.General,
            1 => LintProfile.Mechanical,
            2 => LintProfile.Print,
            3 => LintProfile.Visual,
            _ => throw new ArgumentOutOfRangeException(
                nameof(profileCode),
                profileCode,
                "Unknown lint profile code (expected 0=general, 1=mechanical, 2=print, 3=visual)."),
        };
        LintReport report = scene.Lint(includeRawBox, profile);
        var payload = new WasmLintResponse(
            Clean: report.Clean,
            Findings: report.Findings,
            Contacts: report.Contacts,
            Text: FormatLintFullText(report));
        return JsonSerializer.Serialize(payload, WasmJsonContext.Default.WasmLintResponse);
    }

    public string Invariants(int sessionId, string partName = "")
    {
        ModelingScene scene = RequireSession(sessionId);
        string? resolved = string.IsNullOrWhiteSpace(partName)
            ? scene.LastModifiedPartName
            : partName.Trim();

        if (string.IsNullOrWhiteSpace(resolved))
        {
            throw SceneException.NotFound("Scene has no active part.");
        }

        MeshInvariants inv = scene.GetCachedPart(resolved).Invariants;
        return JsonSerializer.Serialize(inv, WasmJsonContext.Default.MeshInvariants);
    }

    public string Tx(int sessionId, string action, string tag = "default")
    {
        ModelingScene scene = RequireSession(sessionId);
        string normAction = (action ?? string.Empty).Trim().ToLowerInvariant();
        string normTag = string.IsNullOrWhiteSpace(tag) ? "default" : tag.Trim();

        switch (normAction)
        {
            case "checkpoint":
                scene.Checkpoint(normTag);
                return string.Create(CultureInfo.InvariantCulture,
                    $"OK checkpoint '{normTag}' saved (parts={scene.PartNames.Count})");

            case "rollback":
                scene.Rollback(normTag);
                return $"OK rolled back to '{normTag}'\n{scene.Observe(0.0).Text}";

            case "undo":
                scene.Undo();
                return $"OK undo\n{scene.Observe(0.0).Text}";

            case "reset":
                scene.Reset();
                scene.Policy.AllowFsImport = false;
                return "OK scene reset";

            default:
                throw new ArgumentException(
                    $"Unknown tx action '{action}' (valid: checkpoint, rollback, undo, reset).",
                    nameof(action));
        }
    }

    public byte[] ExportPart(
        int sessionId,
        string format,
        string partName = "",
        int size = 512,
        string view = "quad",
        string mode = "shaded")
    {
        ModelingScene scene = RequireSession(sessionId);
        string fmt = NormalizeFormat(format);
        string? part = string.IsNullOrWhiteSpace(partName) ? null : partName.Trim();

        return fmt switch
        {
            "png" => scene.RenderPngBytes(size: size, view: view, scene: false, partName: part, mode: mode),
            "svg" => Encoding.UTF8.GetBytes(scene.RenderBlueprintSvg(scene: false, partName: part)),
            _ => scene.ExportPartBytes(fmt, part),
        };
    }

    public byte[] ExportScene(
        int sessionId,
        string format = "glb",
        int size = 512,
        string view = "quad",
        string mode = "shaded")
    {
        ModelingScene scene = RequireSession(sessionId);
        string fmt = NormalizeFormat(format);

        return fmt switch
        {
            "png" => scene.RenderPngBytes(size: size, view: view, scene: true, partName: null, mode: mode),
            "svg" => Encoding.UTF8.GetBytes(scene.RenderBlueprintSvg(scene: true)),
            _ => scene.ExportSceneBytes(fmt),
        };
    }

    public string ExportSceneSvg(int sessionId)
    {
        ModelingScene scene = RequireSession(sessionId);
        return scene.RenderBlueprintSvg(scene: true);
    }

    private ModelingScene RequireSession(int sessionId)
    {
        if (_sessions.TryGetValue(sessionId, out ModelingScene? scene))
        {
            return scene;
        }

        throw new KeyNotFoundException($"Invalid session id {sessionId}.");
    }

    private static string NormalizeFormat(string format) =>
        (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();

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
                string kind = c.Kind switch
                {
                    ContactKind.Intersecting => "INTERSECTING",
                    ContactKind.FlushContact => "CONTACT",
                    ContactKind.NearGap => "NEAR_GAP",
                    _ => "DISJOINT",
                };

                if (c.MinDistance > 0.0)
                {
                    sb.Append(string.Create(CultureInfo.InvariantCulture,
                        $"{c.PartA}<->{c.PartB}={kind}({c.MinDistance:F4})"));
                }
                else
                {
                    sb.Append($"{c.PartA}<->{c.PartB}={kind}");
                }
            }
        }

        return sb.ToString();
    }
}

