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
using Sculta.Addons.Print.Mcp;
using Sculta.Addons.Print.Orient;
using Sculta.Addons.Print.Profiles;
using Sculta.Addons.Print.Rendering;
using Sculta.Addons.Print.Units;
using Sculta.Application.Policies;

namespace Sculta.Addons.Print.Cli;

public static class PrintCliRunner
{
    public static int Run(string[] args, TextReader? stdin = null, TextWriter? stdout = null, TextWriter? stderr = null)
    {
        stdin ??= Console.In;
        stdout ??= Console.Out;
        stderr ??= Console.Error;

        if (args.Length == 0 || HasFlag(args, "-h", "--help"))
        {
            PrintUsage(stdout);
            return 0;
        }

        if (HasFlag(args, "-V", "--version"))
        {
            stdout.WriteLine($"sculta-print {PrintMcpToolSchema.ServerVersion}");
            return 0;
        }

        if (args[0].Equals("--mcp", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("mcp", StringComparison.OrdinalIgnoreCase))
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
                stderr.WriteLine($"ERROR [Usage]: {ex.Message}");
                return 2;
            }

            return PrintMcpServer.RunStdio(stdin, stdout, roots);
        }

        try
        {
            string cmd = args[0].ToLowerInvariant();
            string[] rest = args.Length > 1 ? args[1..] : Array.Empty<string>();

            return cmd switch
            {
                "check" => RunCheck(rest, stdin, stdout),
                "orient" => RunOrient(rest, stdin, stdout),
                "export" => RunExport(rest, stdin, stdout),
                "profiles" => RunProfiles(rest, stdout),
                _ => FailUsage(stderr, $"Unknown command '{args[0]}'. Expected check, orient, export, profiles, or --mcp."),
            };
        }
        catch (PrintException ex)
        {
            if (HasFlag(args, "--json"))
            {
                stdout.WriteLine(SerializeErrorJson(ex.Kind.ToString(), ex.Message));
            }
            else
            {
                stderr.WriteLine($"ERROR [{ex.Kind}]: {ex.Message}");
            }

            return 1;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"ERROR: {ex.Message}");
            return 1;
        }
    }

    private static int RunCheck(string[] args, TextReader stdin, TextWriter stdout)
    {
        ParsedArgs pa = ParseOptions(args);
        LoadedGeometry geom = LoadCliGeometry(pa, stdin);
        (PrinterProfile printer, MaterialProfile material) = ResolveHardware(pa);
        DfmReport report = DfmAuditor.Audit(geom, printer, material, DfmOptions.Default);

        string? heatmapPath = pa.GetOption("--heatmap");
        if (!string.IsNullOrWhiteSpace(heatmapPath))
        {
            int size = pa.GetInt("--size", 512);
            byte[] png = HeatmapRenderer.RenderGeometryHeatmapPng(geom, report, size);
            WriteFileWithDirs(heatmapPath, png);
        }

        if (pa.HasFlag("--json"))
        {
            JsonDetail detail = ResolveDetail(pa);
            stdout.WriteLine(PrintMcpServer.SerializeDfmJson(geom, report, detail, orient: null, exportPath: null, heatmapPath));
        }
        else
        {
            WriteHumanDfm(stdout, report, orient: null, heatmapPath);
        }

        return report.Printable ? 0 : 2;
    }

    private static int RunOrient(string[] args, TextReader stdin, TextWriter stdout)
    {
        ParsedArgs pa = ParseOptions(args);
        LoadedGeometry geom = LoadCliGeometry(pa, stdin);
        (PrinterProfile printer, MaterialProfile material) = ResolveHardware(pa);
        MultiPartOrientResult result = AutoOrientationSolver.AutoOrientAssembly(geom, printer, material, DfmOptions.Default);

        string? outPath = pa.GetOption("--out", "-o");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            var opts = new Export3mfOptions(printer, material, ModifierPartNames: pa.ModifierParts);
            byte[] bytes = PrintExporter.ExportByExtension(result.OrientedGeometry, Path.GetExtension(outPath), opts);
            WriteFileWithDirs(outPath, bytes);
        }

        string? heatmapPath = pa.GetOption("--heatmap");
        if (!string.IsNullOrWhiteSpace(heatmapPath))
        {
            int size = pa.GetInt("--size", 512);
            byte[] png = HeatmapRenderer.RenderGeometryHeatmapPng(result.OrientedGeometry, result.Report, size);
            WriteFileWithDirs(heatmapPath, png);
        }

        if (pa.HasFlag("--json"))
        {
            JsonDetail detail = ResolveDetail(pa);
            stdout.WriteLine(PrintMcpServer.SerializeDfmJson(result.OrientedGeometry, result.Report, detail, result, outPath, heatmapPath));
        }
        else
        {
            WriteHumanDfm(stdout, result.Report, result, heatmapPath);
        }

        return result.Report.Printable ? 0 : 2;
    }

    private static int RunExport(string[] args, TextReader stdin, TextWriter stdout)
    {
        ParsedArgs pa = ParseOptions(args);
        string? outPath = pa.GetOption("--out", "-o");
        if (string.IsNullOrWhiteSpace(outPath))
        {
            throw new PrintException(PrintErrorKind.Export, "Missing required --out <path> option.");
        }

        LoadedGeometry geom = LoadCliGeometry(pa, stdin);
        (PrinterProfile printer, MaterialProfile material) = ResolveHardware(pa);

        bool doOrient = pa.HasFlag("--orient");
        MultiPartOrientResult? orient = null;
        if (doOrient)
        {
            orient = AutoOrientationSolver.AutoOrientAssembly(geom, printer, material, DfmOptions.Default);
            geom = orient.OrientedGeometry;
        }

        var opts = new Export3mfOptions(printer, material, ModifierPartNames: pa.ModifierParts);
        byte[] bytes = PrintExporter.ExportByExtension(geom, Path.GetExtension(outPath), opts);
        WriteFileWithDirs(outPath, bytes);

        if (pa.HasFlag("--json"))
        {
            string ext = Path.GetExtension(outPath).TrimStart('.').ToLowerInvariant();
            using var ms = new MemoryStream(256);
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
                w.WriteBoolean("oriented", doOrient);
                w.WriteEndObject();
            }

            stdout.WriteLine(Encoding.UTF8.GetString(ms.ToArray()));
        }
        else
        {
            stdout.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"OK exported {outPath} ({bytes.Length} bytes, printer={printer.Id}, material={material.Id})"));
        }

        return 0;
    }

    private static int RunProfiles(string[] args, TextWriter stdout)
    {
        ParsedArgs pa = ParseOptions(args);
        PrintTech? tech = PrintCatalog.ParseTech(pa.GetOption("--tech"));
        bool json = pa.HasFlag("--json");

        if (json)
        {
            string techProp = tech.HasValue
                ? $"\"tech\":\"{tech.Value.ToString().ToLowerInvariant()}\""
                : string.Empty;
            string req = $"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{{\"name\":\"print_profiles\",\"arguments\":{{{techProp}}}}}}}";
            string? resp = PrintMcpServer.HandleJsonRpcRequest(req);
            using JsonDocument doc = JsonDocument.Parse(resp!);
            string payload = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            stdout.WriteLine(payload);
            return 0;
        }

        stdout.WriteLine($"Printers ({PrintCatalog.ListPrinters(tech).Count}):");
        foreach (PrinterProfile p in PrintCatalog.ListPrinters(tech))
        {
            stdout.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "  {0,-22} [{1,-4}] {2,6:0.##}x{3,6:0.##}x{4,6:0.##} mm  slots={5}",
                p.Id, p.Tech.ToString().ToUpperInvariant(), p.BuildXMm, p.BuildYMm, p.BuildZMm, p.MultiMaterialSlots));
        }

        stdout.WriteLine($"\nMaterials ({PrintCatalog.ListMaterials(tech).Count}):");
        foreach (MaterialProfile m in PrintCatalog.ListMaterials(tech))
        {
            stdout.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "  {0,-12} [{1,-4}] min_wall={2:0.00}mm overhang={3:0}deg clearance={4:0.00}mm",
                m.Id, m.Tech.ToString().ToUpperInvariant(), m.MinWallMm, m.MaxOverhangDeg, m.MinClearanceMm));
        }

        stdout.WriteLine($"\nHeat-Set Inserts ({PrintCatalog.HeatInserts.Length}):");
        foreach (HeatInsertSpec h in PrintCatalog.HeatInserts)
        {
            stdout.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "  {0,-10} pilot={1:0.0}mm depth={2:0.0}mm boss_od>={3:0.0}mm chamfer={4:0.0}mm",
                h.Id, h.PilotHoleDiameterMm, h.BlindDepthMm, h.MinBossOdMm, h.LeadInChamferMm));
        }

        return 0;
    }

    private static LoadedGeometry LoadCliGeometry(ParsedArgs pa, TextReader stdin)
    {
        UnitMode unitMode = PrintUnitBridge.ParseUnitMode(pa.GetOption("--unit"));
        string? inlineScript = pa.GetOption("--script", "-e");
        if (!string.IsNullOrWhiteSpace(inlineScript))
        {
            return PrintInputLoader.LoadFormaScript(inlineScript, "inline.sculta", unitMode, strict: true);
        }

        if (pa.Positionals.Count > 0 && pa.Positionals[0] != "-")
        {
            return PrintInputLoader.LoadFromPath(pa.Positionals[0], unitMode, strict: true);
        }

        string piped = stdin.ReadToEnd();
        return PrintInputLoader.LoadFormaScript(piped, "stdin.sculta", unitMode, strict: true);
    }

    private static (PrinterProfile Printer, MaterialProfile Material) ResolveHardware(ParsedArgs pa)
    {
        string printerId = pa.GetOption("--printer", "-p") ?? PrintCatalog.DefaultPrinterId;
        PrinterProfile printer = PrintCatalog.GetPrinter(printerId);
        string? matId = pa.GetOption("--material", "-m");
        MaterialProfile material = string.IsNullOrWhiteSpace(matId)
            ? PrintCatalog.DefaultMaterialForPrinter(printer)
            : PrintCatalog.GetMaterial(matId);
        return (printer, material);
    }

    private static void WriteHumanDfm(
        TextWriter stdout,
        DfmReport report,
        MultiPartOrientResult? orient,
        string? heatmapPath)
    {
        stdout.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0} printer={1} material={2} size=[{3:F1},{4:F1},{5:F1}]mm mass={6:F1}g time={7:F0}min",
            report.Printable ? "PRINTABLE" : "DFM_FAIL",
            report.PrinterId,
            report.MaterialId,
            report.Stats.SizeMm[0],
            report.Stats.SizeMm[1],
            report.Stats.SizeMm[2],
            report.Stats.EstMassG,
            report.Stats.EstPrintTimeMin));

        if (orient is not null)
        {
            stdout.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "orient: source={0} rotated={1} candidates={2} score={3:F1}",
                orient.Best.Source, orient.RotatedFromInput, orient.CandidatesEvaluated, orient.Best.Score));
        }

        foreach (DfmIssue issue in report.Issues)
        {
            stdout.WriteLine($"  [{issue.Severity.ToString().ToUpperInvariant()}] {issue.Check}: {issue.Message}");
        }

        if (!string.IsNullOrWhiteSpace(heatmapPath))
        {
            stdout.WriteLine($"heatmap: {heatmapPath}");
        }
    }

    private static JsonDetail ResolveDetail(ParsedArgs pa)
    {
        if (pa.HasFlag("--include-faces"))
        {
            return JsonDetail.Full;
        }

        string? raw = pa.GetOption("--detail");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return JsonDetail.Compact;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "summary" => JsonDetail.Summary,
            "compact" => JsonDetail.Compact,
            "full" => JsonDetail.Full,
            _ => throw PrintException.InvalidUnit($"--detail must be summary, compact, or full (got '{raw}')."),
        };
    }

    private static ParsedArgs ParseOptions(string[] args)
    {
        var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pos = new List<string>();
        var modifiers = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);

        for (int i = 0; i < args.Length; i++)
        {
            string tok = args[i];
            int eq = tok.StartsWith("--", StringComparison.Ordinal) ? tok.IndexOf('=') : -1;
            if (eq > 0)
            {
                string key = tok[..eq];
                string val = tok[(eq + 1)..];
                if (key.Equals("--modifier", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers.Add(val);
                }
                else
                {
                    opts[key] = val;
                }
            }
            else if (tok is "--json" or "--orient" or "--include-faces" or "-h" or "--help" or "-V" or "--version")
            {
                flags.Add(tok);
            }
            else if (tok.Equals("--modifier", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                modifiers.Add(args[++i]);
            }
            else if (tok.StartsWith('-') && tok != "-" && i + 1 < args.Length)
            {
                opts[tok] = args[++i];
            }
            else
            {
                pos.Add(tok);
            }
        }

        return new ParsedArgs(opts, flags, pos, modifiers.Count > 0 ? modifiers.ToImmutable() : null);
    }

    private static bool HasFlag(string[] args, params string[] names)
    {
        foreach (string a in args)
        {
            foreach (string n in names)
            {
                if (a.Equals(n, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int FailUsage(TextWriter stderr, string msg)
    {
        stderr.WriteLine(msg);
        return 1;
    }

    private static string SerializeErrorJson(string kind, string message)
    {
        using var ms = new MemoryStream(256);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", false);
            w.WriteString("error_kind", kind);
            w.WriteString("error", message);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteFileWithDirs(string path, byte[] data)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllBytes(path, data);
    }

    private static void PrintUsage(TextWriter stdout)
    {
        stdout.WriteLine("""
            sculta-print — Opt-in Tier 1 3D Printing DFM, Auto-Orientation, Heatmap & Slicer-Native 3MF Tool

            Usage:
              sculta-print check    <input|-> [--printer ID] [--material ID] [--unit auto|m|mm] [--heatmap out.png] [--json] [--detail summary|compact|full] [--include-faces]
              sculta-print orient   <input|-> [--printer ID] [--material ID] [--out out.3mf] [--heatmap out.png] [--json] [--detail summary|compact|full] [--include-faces]
              sculta-print export   <input|-> --out <file.{3mf,step,stl,obj,glb}> [--printer ID] [--material ID] [--orient] [--modifier part] [--json]
              sculta-print profiles [--tech fdm|msla|sls] [--json]
              sculta-print --mcp    [--root DIR]...  Start opt-in 4-tool stdio JSON-RPC 2.0 MCP server (<= 400 tokens)
              sculta-print --version
            """);
    }

    private sealed record ParsedArgs(
        Dictionary<string, string> Options,
        HashSet<string> Flags,
        List<string> Positionals,
        ImmutableHashSet<string>? ModifierParts)
    {
        public bool HasFlag(string name) => Flags.Contains(name);

        public string? GetOption(params string[] names)
        {
            foreach (string n in names)
            {
                if (Options.TryGetValue(n, out string? v))
                {
                    return v;
                }
            }

            return null;
        }

        public int GetInt(string name, int fallback) =>
            Options.TryGetValue(name, out string? raw) &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
                ? v
                : fallback;
    }
}
