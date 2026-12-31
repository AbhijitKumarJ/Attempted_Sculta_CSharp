using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Sculta.Application.Policies;
using Sculta.Cad.CncDfm;
using Sculta.Cad.Fits;
using Sculta.Cad.Mcp;
using Sculta.Cad.Params;
using Sculta.Cad.Serialization;
using Sculta.Cad.SpatialProbe;
using Sculta.Cad.StepImport;

namespace Sculta.Cad.Cli;

/// <summary>
/// Standalone CLI entry point for <c>sculta-cad</c> v0.1.0.
/// Exit codes: <c>0</c> ok, <c>1</c> runtime error, <c>2</c> usage/root error,
/// <c>3</c> strict STEP import or CNC DFM failure.
/// </summary>
public static class CadCliRunner
{
    public const int ExitOk = 0;
    public const int ExitRuntime = 1;
    public const int ExitUsage = 2;
    public const int ExitFail = 3;

    public static int Run(
        string[] args,
        TextReader? stdin = null,
        TextWriter? stdout = null,
        TextWriter? stderr = null)
    {
        stdin ??= Console.In;
        stdout ??= Console.Out;
        stderr ??= Console.Error;

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp(stdout);
            return ExitOk;
        }

        if (args[0] is "-V" or "--version")
        {
            stdout.WriteLine($"sculta-cad {CadMcpServer.ServerVersion}");
            return ExitOk;
        }

        if (string.Equals(args[0], "--mcp", StringComparison.Ordinal))
        {
            IReadOnlyList<string> roots;
            try
            {
                roots = FsRootsPolicy.ParseMcpRootArgs(
                    args.Length > 1 ? args[1..] : Array.Empty<string>(),
                    Environment.GetEnvironmentVariable(FsRootsPolicy.RootEnv));
            }
            catch (ArgumentException ex)
            {
                stderr.WriteLine($"error: {ex.Message}");
                return ExitUsage;
            }

            return CadMcpServer.RunStdio(stdin, stdout, roots);
        }

        try
        {
            string[] rest = args.Length > 1 ? args[1..] : Array.Empty<string>();
            return args[0] switch
            {
                "inspect-step" => CmdInspectStep(rest, stdout),
                "import-step" => CmdImportStep(rest, stdout, stderr),
                "cnc-check" => CmdCncCheck(rest, stdout),
                "fit" => CmdFit(rest, stdout),
                "hardware" => CmdHardware(rest, stdout),
                "params" => CmdParams(rest, stdout),
                "probe" => CmdProbe(rest, stdout),
                _ => throw CadException.InvalidOption($"unknown subcommand '{args[0]}' (run `sculta-cad --help`)"),
            };
        }
        catch (CadException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return ex.Kind is CadErrorKind.InvalidOption or CadErrorKind.InvalidFit
                ? ExitUsage
                : ExitRuntime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return ExitRuntime;
        }
    }

    private static int CmdInspectStep(string[] args, TextWriter stdout)
    {
        string? input = null;
        bool jsonOut = false;
        foreach (string a in args)
        {
            if (a == "--json") jsonOut = true;
            else if (a.StartsWith('-')) throw CadException.InvalidOption($"unknown flag '{a}'");
            else if (input is null) input = a;
            else throw CadException.InvalidOption($"unexpected argument '{a}'");
        }

        if (input is null) throw CadException.InvalidOption("missing <file.step>");
        byte[] bytes = File.ReadAllBytes(input);
        StepDocumentSummary summary = StepImporter.InspectBytes(bytes);

        if (jsonOut)
        {
            stdout.WriteLine(JsonSerializer.Serialize(summary, CadJsonContext.Default.StepDocumentSummary));
        }
        else
        {
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"STEP {summary.Schema}  unit={summary.Unit}  entities={summary.EntityCount}  solids={summary.Solids.Length}  assembly_links={summary.Assembly.Length}  colors={summary.Colors.Length}"));
            foreach (StepSolidSummary s in summary.Solids)
            {
                var surfs = new List<string>(s.Surfaces.Count);
                foreach (KeyValuePair<string, int> kv in s.Surfaces)
                {
                    surfs.Add(string.Create(CultureInfo.InvariantCulture, $"{kv.Key}={kv.Value}"));
                }

                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  - {s.Name} (faces={s.FaceCount}): {string.Join(", ", surfs)}"));
            }
        }

        return ExitOk;
    }

    private static int CmdImportStep(string[] args, TextWriter stdout, TextWriter stderr)
    {
        string? input = null;
        string? outPath = null;
        string view = "iso";
        int size = 512;
        bool jsonOut = false;
        bool strict = true;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json": jsonOut = true; break;
                case "--strict": strict = true; break;
                case "--no-strict": strict = false; break;
                case "--out":
                    if (++i >= args.Length) throw CadException.InvalidOption("--out requires a path");
                    outPath = args[i];
                    break;
                case "--view":
                    if (++i >= args.Length) throw CadException.InvalidOption("--view requires a value");
                    view = args[i];
                    break;
                case "--size":
                    if (++i >= args.Length || !int.TryParse(args[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out size))
                    {
                        throw CadException.InvalidOption("invalid --size");
                    }

                    break;
                default:
                    if (args[i].StartsWith('-')) throw CadException.InvalidOption($"unknown flag '{args[i]}'");
                    if (input is null) input = args[i];
                    else throw CadException.InvalidOption($"unexpected argument '{args[i]}'");
                    break;
            }
        }

        if (input is null) throw CadException.InvalidOption("missing <file.step>");
        byte[] bytes = File.ReadAllBytes(input);
        StepImportedScene imported = StepImporter.ImportBytes(bytes);
        ImmutableArray<string> partNames = ImmutableArray.CreateRange(imported.Scene.PartNames);

        string? defects = imported.DefectSummary();
        bool rejected = strict && defects is not null;

        CadExportInfo? exported = null;
        if (!rejected && !string.IsNullOrWhiteSpace(outPath))
        {
            int written = CadInputLoader.ExportSceneToPath(imported.Scene, outPath, view, size);
            exported = new CadExportInfo(outPath, written);
        }

        if (jsonOut)
        {
            var payload = new CadStepImportJson(
                imported.Summary,
                partNames,
                imported.IsWatertight,
                imported.SkippedFaces,
                imported.OpenParts,
                exported);
            stdout.WriteLine(JsonSerializer.Serialize(payload, CadJsonContext.Default.CadStepImportJson));
        }
        else if (!rejected)
        {
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Imported {partNames.Length} part(s) from '{input}' (unit={imported.Summary.Unit}): {string.Join(", ", partNames)}"));
            if (exported is not null)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Wrote {exported.Out} ({exported.Bytes} bytes)"));
            }
        }

        if (defects is null)
        {
            return ExitOk;
        }

        if (!rejected)
        {
            stderr.WriteLine($"warning: incomplete STEP import: {defects}");
            return ExitOk;
        }

        string hint = outPath is not null
            ? ". Nothing written (pass --no-strict to export anyway)"
            : " (pass --no-strict to accept)";
        stderr.WriteLine($"error: incomplete STEP import: {defects}{hint}");
        return ExitFail;
    }

    private static int CmdCncCheck(string[] args, TextWriter stdout)
    {
        string? input = null;
        CncMachine machine = CncMachine.ThreeAxis;
        CncMaterial material = CncMaterial.Alu6061;
        double minEndmillR = 1.0;
        double scale = 1.0;
        bool jsonOut = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json": jsonOut = true; break;
                case "--machine":
                    if (++i >= args.Length) throw CadException.InvalidOption("--machine requires a value");
                    machine = CncDfmAuditor.ParseMachine(args[i]);
                    break;
                case "--material":
                    if (++i >= args.Length) throw CadException.InvalidOption("--material requires a value");
                    material = CncDfmAuditor.ParseMaterial(args[i]);
                    break;
                case "--min-endmill-r":
                    if (++i >= args.Length || !double.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out minEndmillR))
                    {
                        throw CadException.InvalidOption("invalid --min-endmill-r");
                    }

                    break;
                case "--scale":
                    if (++i >= args.Length || !double.TryParse(args[i], NumberStyles.Float, CultureInfo.InvariantCulture, out scale))
                    {
                        throw CadException.InvalidOption("invalid --scale");
                    }

                    break;
                default:
                    if (args[i].StartsWith('-')) throw CadException.InvalidOption($"unknown flag '{args[i]}'");
                    if (input is null) input = args[i];
                    else throw CadException.InvalidOption($"unexpected argument '{args[i]}'");
                    break;
            }
        }

        if (input is null) throw CadException.InvalidOption("missing <file>");
        var opts = new CncOptions(machine, material, minEndmillR, scale);
        LoadedCadInput loaded = CadInputLoader.LoadFromPath(input);
        ImmutableArray<CncReport> reports = loaded.IsScene
            ? CncDfmAuditor.AuditScene(loaded.Scene!, opts)
            : [CncDfmAuditor.AuditMesh("part", loaded.Mesh!, opts)];

        bool allMachinable = true;
        foreach (CncReport rep in reports)
        {
            if (rep.Overall == CncCheckStatus.Fail)
            {
                allMachinable = false;
                break;
            }
        }

        if (jsonOut)
        {
            stdout.WriteLine(JsonSerializer.Serialize(
                new CadCncOutputJson(allMachinable, reports),
                CadJsonContext.Default.CadCncOutputJson));
        }
        else
        {
            foreach (CncReport r in reports)
            {
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"CNC DFM [{r.PartName} | {CncDfmAuditor.MachineLabel(r.Machine)} / {r.Material}]  overall={r.Overall}  setups={r.EstimatedSetups}"));
                foreach (CncCheck c in r.Checks)
                {
                    stdout.WriteLine($"  [{c.Status.ToString().ToUpperInvariant()}] {c.Id}: {c.Summary}");
                    if (c.Hint is not null) stdout.WriteLine($"         hint: {c.Hint}");
                }
            }
        }

        return allMachinable ? ExitOk : ExitFail;
    }

    private static int CmdFit(string[] args, TextWriter stdout)
    {
        var pos = new List<string>(3);
        bool jsonOut = false;
        foreach (string a in args)
        {
            if (a == "--json") jsonOut = true;
            else if (a.StartsWith('-')) throw CadException.InvalidOption($"unknown flag '{a}'");
            else pos.Add(a);
        }

        if (pos.Count != 3)
        {
            throw CadException.InvalidOption("usage: sculta-cad fit <nominal_mm> <hole_band> <shaft_band> [--json]");
        }

        if (!double.TryParse(pos[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double nominal))
        {
            throw CadException.InvalidOption($"invalid nominal diameter '{pos[0]}'");
        }

        IsoFitResult fit = IsoFits.ComputeIsoFit(nominal, pos[1], pos[2]);
        if (jsonOut)
        {
            stdout.WriteLine(JsonSerializer.Serialize(fit, CadJsonContext.Default.IsoFitResult));
        }
        else
        {
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"ISO 286 {fit.FitDesignation} ({fit.NominalMm:F3} mm): {fit.FitClass}"));
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  Hole  {fit.Hole.Symbol}: {fit.Hole.LowerUm:+0.0;-0.0;0.0} .. {fit.Hole.UpperUm:+0.0;-0.0;0.0} um"));
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  Shaft {fit.Shaft.Symbol}: {fit.Shaft.LowerUm:+0.0;-0.0;0.0} .. {fit.Shaft.UpperUm:+0.0;-0.0;0.0} um"));
        }

        return ExitOk;
    }

    private static int CmdHardware(string[] args, TextWriter stdout)
    {
        string? size = null;
        bool jsonOut = false;
        foreach (string a in args)
        {
            if (a == "--json") jsonOut = true;
            else if (a.StartsWith('-')) throw CadException.InvalidOption($"unknown flag '{a}'");
            else if (size is null) size = a;
            else throw CadException.InvalidOption($"unexpected argument '{a}'");
        }

        if (size is not null)
        {
            MetricFastenerSpec spec = IsoFits.LookupMetricFastener(size);
            if (jsonOut)
            {
                stdout.WriteLine(JsonSerializer.Serialize(spec, CadJsonContext.Default.MetricFastenerSpec));
            }
            else
            {
                stdout.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{spec.Size} (pitch {spec.PitchMm:F2} mm): tap={spec.TapDrillMm:F2} mm, clearance={spec.ClearanceCloseMm:F1}/{spec.ClearanceNormalMm:F1}/{spec.ClearanceLooseMm:F1} mm"));
            }
        }
        else
        {
            if (jsonOut)
            {
                stdout.WriteLine(JsonSerializer.Serialize(
                    IsoFits.MetricFasteners,
                    CadJsonContext.Default.ImmutableArrayMetricFastenerSpec));
            }
            else
            {
                foreach (MetricFastenerSpec spec in IsoFits.MetricFasteners)
                {
                    stdout.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{spec.Size,-4} tap={spec.TapDrillMm,4:F2}  clear={spec.ClearanceCloseMm:F1}/{spec.ClearanceNormalMm:F1}/{spec.ClearanceLooseMm:F1}  cbore=O{spec.ShcsCounterboreDiaMm:F1}x{spec.ShcsCounterboreDepthMm:F1}"));
                }
            }
        }

        return ExitOk;
    }

    private static int CmdParams(string[] args, TextWriter stdout)
    {
        string? input = null;
        var overrides = new SortedDictionary<string, double>(StringComparer.Ordinal);
        bool enforceBounds = true;
        string? outPath = null;
        string view = "iso";
        int size = 512;
        bool jsonOut = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json": jsonOut = true; break;
                case "--no-bounds": enforceBounds = false; break;
                case "--set":
                    if (++i >= args.Length) throw CadException.InvalidOption("--set requires <name>=<value>");
                    int eq = args[i].IndexOf('=');
                    if (eq <= 0) throw CadException.InvalidOption($"invalid --set '{args[i]}' (use name=val)");
                    string k = args[i][..eq].Trim();
                    string v = args[i][(eq + 1)..].Trim();
                    if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                    {
                        throw CadException.InvalidOption($"invalid number '{v}' for '{k}'");
                    }

                    overrides[k] = val;
                    break;
                case "--out":
                    if (++i >= args.Length) throw CadException.InvalidOption("--out requires a path");
                    outPath = args[i];
                    break;
                case "--view":
                    if (++i >= args.Length) throw CadException.InvalidOption("--view requires a value");
                    view = args[i];
                    break;
                case "--size":
                    if (++i >= args.Length || !int.TryParse(args[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out size))
                    {
                        throw CadException.InvalidOption("invalid --size");
                    }

                    break;
                default:
                    if (args[i].StartsWith('-')) throw CadException.InvalidOption($"unknown flag '{args[i]}'");
                    if (input is null) input = args[i];
                    else throw CadException.InvalidOption($"unexpected argument '{args[i]}'");
                    break;
            }
        }

        if (input is null) throw CadException.InvalidOption("missing <script.sculta>");
        string script = File.ReadAllText(input);
        ParamSchema baseline = ParamSchemaService.ExtractParams(script);
        ImmutableArray<ParamDelta> deltas = ParamSchemaService.DiffParams(baseline, overrides);

        if (overrides.Count == 0 && outPath is null)
        {
            if (jsonOut)
            {
                stdout.WriteLine(JsonSerializer.Serialize(baseline, CadJsonContext.Default.ParamSchema));
            }
            else
            {
                foreach (ParamSpec p in baseline.Params)
                {
                    stdout.WriteLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"  {p.Name,-16} = {p.Value,-8} [{p.Min ?? 0}..{p.Max ?? 0}] {p.Unit ?? string.Empty}"));
                }
            }

            return ExitOk;
        }

        ParamEvalResult evalRes = ParamSchemaService.EvalWithParams(script, overrides, enforceBounds, strictManifold: false);
        CadExportInfo? exported = null;
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            int written = CadInputLoader.ExportSceneToPath(evalRes.Scene, outPath, view, size);
            exported = new CadExportInfo(outPath, written);
        }

        if (jsonOut)
        {
            stdout.WriteLine(JsonSerializer.Serialize(
                new CadParamsOutputJson(evalRes.Schema, deltas, ImmutableArray.CreateRange(evalRes.Scene.PartNames), exported),
                CadJsonContext.Default.CadParamsOutputJson));
        }
        else
        {
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Evaluated {evalRes.Scene.PartNames.Count} part(s) with {deltas.Length} override(s)"));
            if (exported is not null)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Wrote {exported.Out} ({exported.Bytes} bytes)"));
            }
        }

        return ExitOk;
    }

    private static int CmdProbe(string[] args, TextWriter stdout)
    {
        string? input = null;
        double[]? point = null;
        string? part = null;
        bool jsonOut = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--json": jsonOut = true; break;
                case "--part":
                    if (++i >= args.Length) throw CadException.InvalidOption("--part requires a name");
                    part = args[i];
                    break;
                case "--point":
                    if (++i >= args.Length) throw CadException.InvalidOption("--point requires x,y,z");
                    string[] coords = args[i].Split(',');
                    if (coords.Length != 3 ||
                        !double.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                        !double.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                        !double.TryParse(coords[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
                    {
                        throw CadException.InvalidOption($"invalid --point '{args[i]}' (expected x,y,z)");
                    }

                    point = [x, y, z];
                    break;
                default:
                    if (args[i].StartsWith('-')) throw CadException.InvalidOption($"unknown flag '{args[i]}'");
                    if (input is null) input = args[i];
                    else throw CadException.InvalidOption($"unexpected argument '{args[i]}'");
                    break;
            }
        }

        if (input is null) throw CadException.InvalidOption("missing <file>");
        if (point is null) throw CadException.InvalidOption("missing required --point x,y,z");

        LoadedCadInput loaded = CadInputLoader.LoadFromPath(input);
        SurfaceProbeResult hit = loaded.IsScene
            ? SpatialProbeService.ProbeSceneSurface(loaded.Scene!, point, part)
            : SpatialProbeService.ProbeMeshSurface(part ?? "part", loaded.Mesh!, point);

        if (jsonOut)
        {
            stdout.WriteLine(JsonSerializer.Serialize(hit, CadJsonContext.Default.SurfaceProbeResult));
        }
        else
        {
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"hit part={hit.Part} face={hit.FaceIndex} dist={hit.Distance:F4} kind={hit.Surface.Kind}"));
        }

        return ExitOk;
    }

    private static void PrintHelp(TextWriter stdout)
    {
        stdout.WriteLine(
            "sculta-cad " + CadMcpServer.ServerVersion + " — pure-C# STEP/NURBS import, CNC DFM, ISO 286 fits, parametric schemas & spatial probing\n\n" +
            "USAGE:\n" +
            "  sculta-cad inspect-step <file.step> [--json]\n" +
            "  sculta-cad import-step <file.step> [--out <path.(glb|step|3mf|stl|obj|svg|png)>] [--view quad|iso|front|top] [--size <px>] [--no-strict] [--json]\n" +
            "  sculta-cad cnc-check <file.(sculta|step|glb|obj|stl)> [--machine 3axis|5axis|lathe] [--material alu6061|steel304|brass360|delrin] [--min-endmill-r <mm>] [--scale <f64>] [--json]\n" +
            "  sculta-cad fit <nominal_mm> <hole_band> <shaft_band> [--json]\n" +
            "  sculta-cad hardware [<M2..M12>] [--json]\n" +
            "  sculta-cad params <script.sculta> [--set <name>=<val>]... [--no-bounds] [--out <path>] [--view <v>] [--size <px>] [--json]\n" +
            "  sculta-cad probe <file.(sculta|step|glb|obj|stl)> --point <x,y,z> [--part <name>] [--json]\n" +
            "  sculta-cad --mcp [--root DIR]...   (or SCULTA_MCP_ROOT=DIR[:DIR]) limit MCP file access to DIR\n" +
            "  sculta-cad --version\n" +
            "  sculta-cad --help");
    }
}
