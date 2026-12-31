using System;
using System.Globalization;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Units;

namespace Sculta.Cli;

internal static class CliArgumentParser
{
    private static readonly string[] ValidViews =
    [
        "quad", "front", "back", "right", "left", "top", "iso",
    ];

    public static CliCommand Parse(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            return new HelpCommand();
        }

        if (args[0] == "help")
        {
            return new HelpCommand(args.Length > 1 ? args[1] : null);
        }

        string sub = args[0];
        return sub switch
        {
            "version" or "--version" or "-V" => ParseVersion(args),
            "doctor" => ParseDoctor(args),
            "spec" => ParseSpec(args),
            "convert" => ParseConvert(args),
            "ledger" => ParseLedger(args),
            "eval" => ParseScript(ScriptCommandKind.Eval, args),
            "inspect" => ParseScript(ScriptCommandKind.Inspect, args),
            "lint" => ParseScript(ScriptCommandKind.Lint, args),
            "render" => ParseScript(ScriptCommandKind.Render, args),
            "draw" => ParseScript(ScriptCommandKind.Draw, args),
            _ => throw new CliUsageException(
                $"unknown subcommand '{sub}'. Run `sculta --help`."),
        };
    }

    private static VersionCommand ParseVersion(string[] args)
    {
        if (args.Length > 1)
        {
            throw new CliUsageException(
                $"unexpected argument '{args[1]}' for `sculta version`. Run `sculta --help`.");
        }

        return new VersionCommand();
    }

    private static DoctorCommand ParseDoctor(string[] args)
    {
        bool asJson = false;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--json") asJson = true;
            else throw new CliUsageException($"unknown flag '{args[i]}' for `sculta doctor`.");
        }
        return new DoctorCommand(asJson);
    }

    private static ConvertCommand ParseConvert(string[] args)
    {
        string? fromFmt = null, toFmt = null, fromUnit = null, toUnit = null, fromUp = null, toUp = null;
        string? outPath = null, inputPath = null;
        bool ascii = false, binary = false, merge = false, repair = false, asJson = false, endOfFlags = false;
        double extrudeHeight = 1.0;
        double? sectionZ = null;
        int voxelRes = 32, renderSize = 512;
        string renderView = "iso";
        Dialect dialect = Dialect.Pipe;

        int i = 1;
        while (i < args.Length)
        {
            string arg = args[i];
            if (!endOfFlags && arg == "--") { endOfFlags = true; i++; continue; }
            if (endOfFlags)
            {
                if (inputPath is null) inputPath = arg;
                else if (outPath is null) outPath = arg;
                else throw new CliUsageException($"unexpected extra argument '{arg}' for `sculta convert`.");
                i++;
                continue;
            }

            switch (arg)
            {
                case "--from": fromFmt = RequireValue(args, ref i, "--from requires format"); break;
                case "--to": toFmt = RequireValue(args, ref i, "--to requires format"); break;
                case "--from-unit": fromUnit = RequireValue(args, ref i, "--from-unit requires unit"); break;
                case "--to-unit" or "--unit" or "-u": toUnit = RequireValue(args, ref i, $"{arg} requires unit"); break;
                case "--from-up": fromUp = RequireValue(args, ref i, "--from-up requires auto|y|z"); break;
                case "--to-up": toUp = RequireValue(args, ref i, "--to-up requires auto|y|z"); break;
                case "--out" or "-o": outPath = RequireValue(args, ref i, "--out requires path"); break;
                case "--dialect" or "-d": dialect = ParseDialect(RequireValue(args, ref i, "--dialect requires pipe|compact")); break;
                case "--view": renderView = RequireValue(args, ref i, "--view requires view").Trim().ToLowerInvariant(); break;
                case "--ascii": ascii = true; binary = false; i++; break;
                case "--binary": binary = true; ascii = false; i++; break;
                case "--merge": merge = true; i++; break;
                case "--repair": repair = true; i++; break;
                case "--json": asJson = true; i++; break;
                case "--extrude":
                    if (!double.TryParse(RequireValue(args, ref i, "--extrude requires depth"), NumberStyles.Float, CultureInfo.InvariantCulture, out extrudeHeight))
                        throw new CliUsageException("invalid --extrude depth");
                    break;
                case "--section":
                    if (!double.TryParse(RequireValue(args, ref i, "--section requires Z height"), NumberStyles.Float, CultureInfo.InvariantCulture, out double sz))
                        throw new CliUsageException("invalid --section Z");
                    sectionZ = sz;
                    break;
                case "--voxel-res":
                    if (!int.TryParse(RequireValue(args, ref i, "--voxel-res requires integer"), NumberStyles.Integer, CultureInfo.InvariantCulture, out voxelRes))
                        throw new CliUsageException("invalid --voxel-res");
                    break;
                case "--size":
                    if (!int.TryParse(RequireValue(args, ref i, "--size requires pixel integer"), NumberStyles.Integer, CultureInfo.InvariantCulture, out renderSize) || renderSize <= 0)
                        throw new CliUsageException("invalid --size");
                    break;
                default:
                    if (arg.StartsWith('-')) throw new CliUsageException($"unknown flag '{arg}' for `sculta convert`.");
                    if (inputPath is null) inputPath = arg;
                    else if (outPath is null) outPath = arg;
                    else throw new CliUsageException($"unexpected extra argument '{arg}' for `sculta convert`.");
                    i++;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath))
            throw new CliUsageException("`sculta convert` requires an input file path.");
        if (string.IsNullOrWhiteSpace(outPath))
            throw new CliUsageException("`sculta convert` requires an output path (positional or `--out FILE`).");

        return new ConvertCommand(
            inputPath, outPath, fromFmt, toFmt, fromUnit, toUnit, fromUp, toUp,
            ascii, binary, merge, repair, extrudeHeight, sectionZ, voxelRes, renderSize, renderView, dialect, asJson);
    }

    private static LedgerCommand ParseLedger(string[] args)
    {
        string? inputFile = null;
        bool asJson = false;
        int schemaTokens = SessionLedger.DefaultMcpSchemaTokens;
        var skillFiles = new System.Collections.Generic.List<string>();
        int? visionTokens = null;

        int i = 1;
        while (i < args.Length)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--json": asJson = true; i++; break;
                case "--schema-tokens":
                    if (!int.TryParse(RequireValue(args, ref i, "--schema-tokens requires integer"), NumberStyles.Integer, CultureInfo.InvariantCulture, out schemaTokens) || schemaTokens < 0)
                        throw new CliUsageException("invalid --schema-tokens");
                    break;
                case "--skill-file":
                    skillFiles.Add(RequireValue(args, ref i, "--skill-file requires path"));
                    break;
                case "--vision-tokens-per-image":
                    if (!int.TryParse(RequireValue(args, ref i, "--vision-tokens-per-image requires integer"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int vt) || vt < 0)
                        throw new CliUsageException("invalid --vision-tokens-per-image");
                    visionTokens = vt;
                    break;
                default:
                    if (arg.StartsWith('-') && arg != "-") throw new CliUsageException($"unknown flag '{arg}' for `sculta ledger`.");
                    if (inputFile is not null) throw new CliUsageException($"unexpected extra argument '{arg}' for `sculta ledger`.");
                    inputFile = arg;
                    i++;
                    break;
            }
        }

        return new LedgerCommand(inputFile, asJson, schemaTokens, [.. skillFiles], visionTokens);
    }

    private static SpecCommand ParseSpec(string[] args)
    {
        Dialect dialect = Dialect.Pipe;
        bool gbnf = false;
        string? topic = null;

        int i = 1;
        while (i < args.Length)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--dialect" or "-d":
                    dialect = ParseDialect(RequireValue(args, ref i, "--dialect requires value (pipe|compact)"));
                    break;

                case "--topic" or "-t":
                    topic = RequireValue(args, ref i, "--topic requires value (deform|curves|uv|remesh|scene)");
                    break;

                case "--gbnf":
                    gbnf = true;
                    i++;
                    break;

                case "-h" or "--help":
                    throw new CliUsageException("Usage: sculta spec [--dialect pipe|compact] [--topic TOPIC] [--gbnf]");

                default:
                    if (arg.StartsWith('-'))
                    {
                        throw new CliUsageException(
                            $"unknown flag '{arg}' for `sculta spec`. Run `sculta --help`.");
                    }

                    if (topic is null)
                    {
                        topic = arg;
                        i++;
                    }
                    else
                    {
                        throw new CliUsageException(
                            $"unexpected argument '{arg}' for `sculta spec`. Run `sculta --help`.");
                    }

                    break;
            }
        }

        return new SpecCommand(dialect, gbnf, topic);
    }

    private static ScriptCommand ParseScript(ScriptCommandKind kind, string[] args)
    {
        Dialect dialect = Dialect.Pipe;
        LengthUnit? unit = null;
        bool strict = true;
        bool rejectBooleanNudges = false;
        bool allowFsImport = true;
        string? fsImportRoot = null;
        string? inspectPart = null;
        bool endOfFlags = false;
        bool critique = kind == ScriptCommandKind.Lint;
        bool includeRawBox = false;
        LintProfile profile = LintProfile.General;
        bool asJson = false;
        bool exportScene = false;
        string? outPath = null;
        string? renderPath = null;
        string? drawPath = null;
        int renderSize = 512;
        string renderView = "quad";
        string renderMode = "shaded";
        string? inFile = null;

        int i = 1;
        while (i < args.Length)
        {
            string arg = args[i];
            if (!endOfFlags && arg == "--")
            {
                endOfFlags = true;
                i++;
                continue;
            }

            if (endOfFlags)
            {
                if (inFile is not null)
                {
                    throw new CliUsageException(
                        $"unexpected extra input file '{arg}' (only one script file is accepted)");
                }

                inFile = arg;
                i++;
                continue;
            }

            switch (arg)
            {
                case "--dialect" or "-d":
                    dialect = ParseDialect(RequireValue(args, ref i, "--dialect requires value (pipe|compact)"));
                    break;

                case "--unit" or "-u":
                    unit = ParseUnit(RequireValue(args, ref i, "--unit requires value (m|cm|mm|um|in|ft)"));
                    break;

                case "--out" or "-o":
                {
                    string path = RequireValue(args, ref i, "--out requires path");
                    if (kind == ScriptCommandKind.Render)
                    {
                        renderPath = path;
                    }
                    else if (kind == ScriptCommandKind.Draw)
                    {
                        drawPath = path;
                    }
                    else
                    {
                        outPath = path;
                    }

                    break;
                }

                case "--render":
                    renderPath = RequireValue(args, ref i, "--render requires PNG path");
                    break;

                case "--draw":
                    drawPath = RequireValue(args, ref i, "--draw requires SVG path");
                    break;

                case "--size":
                {
                    string raw = RequireValue(args, ref i, "--size requires pixel integer");
                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int px) || px <= 0)
                    {
                        throw new CliUsageException(
                            $"invalid --size '{raw}': expected positive integer");
                    }

                    renderSize = px;
                    break;
                }

                case "--view":
                {
                    string v = RequireValue(
                        args, ref i, "--view requires value (quad|front|back|right|left|top|iso)")
                        .Trim()
                        .ToLowerInvariant();
                    if (Array.IndexOf(ValidViews, v) < 0)
                    {
                        throw new CliUsageException(
                            $"invalid --view '{v}': expected one of {string.Join('|', ValidViews)}");
                    }

                    renderView = v;
                    break;
                }

                case "--mode":
                {
                    string m = RequireValue(args, ref i, "--mode requires value (shaded|section|wire|scale)").Trim().ToLowerInvariant();
                    if (m is not ("shaded" or "section" or "wire" or "wireframe" or "scale"))
                    {
                        throw new CliUsageException($"invalid --mode '{m}': expected shaded|section|wire|scale");
                    }

                    renderMode = m;
                    break;
                }

                case "--strict":
                    strict = true;
                    i++;
                    break;

                case "--no-strict":
                    strict = false;
                    i++;
                    break;

                case "--no-nudges":
                    rejectBooleanNudges = true;
                    i++;
                    break;

                case "--part":
                    inspectPart = RequireValue(args, ref i, "--part requires a part name");
                    break;

                case "--no-fs":
                    allowFsImport = false;
                    i++;
                    break;

                case "--allow-import-dir" or "--fs-root":
                    fsImportRoot = RequireValue(args, ref i, $"{arg} requires a directory path");
                    break;

                case "--critique":
                    critique = true;
                    i++;
                    break;

                case "--raw-box":
                    includeRawBox = true;
                    i++;
                    break;

                case "--profile":
                    string profileValue = RequireValue(args, ref i, "--profile requires general|mechanical|print");
                    try
                    {
                        profile = LintProfiles.Parse(profileValue);
                    }
                    catch (ArgumentException ex)
                    {
                        throw new CliUsageException(ex.Message);
                    }
                    critique = true;
                    break;

                case "--json":
                    asJson = true;
                    i++;
                    break;

                case "--scene":
                    exportScene = true;
                    i++;
                    break;

                default:
                    if (arg.StartsWith('-') && arg != "-")
                    {
                        throw new CliUsageException($"unknown flag '{arg}'. Run `sculta --help`.");
                    }

                    if (inFile is not null)
                    {
                        throw new CliUsageException(
                            $"unexpected extra input file '{arg}' (only one script file is accepted)");
                    }

                    inFile = arg;
                    i++;
                    break;
            }
        }

        if (kind == ScriptCommandKind.Render && string.IsNullOrWhiteSpace(renderPath))
        {
            throw new CliUsageException("`sculta render` requires `--out preview.png`");
        }

        if (kind == ScriptCommandKind.Draw && string.IsNullOrWhiteSpace(drawPath))
        {
            throw new CliUsageException("`sculta draw` requires `--out blueprint.svg`");
        }

        return new ScriptCommand(
            Kind: kind,
            Dialect: dialect,
            Unit: unit,
            Strict: strict,
            RejectBooleanNudges: rejectBooleanNudges,
            AllowFsImport: allowFsImport,
            FsImportRoot: fsImportRoot,
            Critique: critique,
            IncludeRawBox: includeRawBox,
            Profile: profile,
            AsJson: asJson,
            ExportScene: exportScene,
            OutPath: outPath,
            RenderPath: renderPath,
            DrawPath: drawPath,
            RenderSize: renderSize,
            RenderView: renderView,
            InputFile: inFile,
            InspectPart: inspectPart,
            RenderMode: renderMode);
    }

    private static string RequireValue(string[] args, ref int i, string errorMessage)
    {
        if (i + 1 >= args.Length)
        {
            throw new CliUsageException(errorMessage);
        }

        string value = args[i + 1];
        i += 2;
        return value;
    }

    private static Dialect ParseDialect(string value)
    {
        try
        {
            return DialectParser.Parse(value);
        }
        catch (ArgumentException ex)
        {
            throw new CliUsageException(ex.Message);
        }
    }

    private static LengthUnit ParseUnit(string value)
    {
        try
        {
            return LengthUnitExtensions.Parse(value);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            throw new CliUsageException(ex.Message);
        }
    }
}
