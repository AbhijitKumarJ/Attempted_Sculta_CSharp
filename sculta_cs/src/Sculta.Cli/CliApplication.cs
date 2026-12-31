using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Units;

namespace Sculta.Cli;

internal static class CliApplication
{
    public static int Run(
        string[] args,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr)
    {
        CliCommand command;
        try
        {
            command = CliArgumentParser.Parse(args);
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return CliExitCode.UsageError;
        }

        return command switch
        {
            HelpCommand help => ExecuteHelp(help, stdout, stderr),
            VersionCommand => WriteLineAndReturn(stdout, HelpText.VersionLine, CliExitCode.Success),
            DoctorCommand doc => ExecuteDoctor(doc, stdout),
            SpecCommand spec => ExecuteSpec(spec, stdout, stderr),
            ConvertCommand conv => ExecuteConvert(conv, stdout, stderr),
            LedgerCommand led => ExecuteLedger(led, stdin, stdout, stderr),
            ScriptCommand script => ExecuteScript(script, stdin, stdout, stderr),
            _ => CliExitCode.UsageError,
        };
    }

    private static int ExecuteHelp(HelpCommand help, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            stdout.WriteLine(HelpText.UsageFor(help.Subcommand));
            return CliExitCode.Success;
        }
        catch (CliUsageException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return CliExitCode.UsageError;
        }
    }

    private static int ExecuteSpec(SpecCommand cmd, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            string output = cmd.Topic is not null
                ? SpecCatalog.GetTopic(cmd.Topic)
                : SpecCatalog.GetSpec(cmd.Dialect, cmd.Gbnf);
            stdout.WriteLine(output);
            return CliExitCode.Success;
        }
        catch (ArgumentException ex)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return CliExitCode.UsageError;
        }
    }

    private static int ExecuteDoctor(DoctorCommand cmd, TextWriter stdout)
    {
        string? mcpRoot = Environment.GetEnvironmentVariable("SCULTA_MCP_ROOT");
        if (cmd.AsJson)
        {
            var resp = new CliDoctorResponse(true, HelpText.Version, mcpRoot, SceneConverter.ImportExtensions, SceneConverter.ExportExtensions);
            stdout.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.CliDoctorResponse));
        }
        else
        {
            stdout.WriteLine($"sculta doctor: ok (v{HelpText.Version})");
            stdout.WriteLine($"  SCULTA_MCP_ROOT: {mcpRoot ?? "(unset)"}");
            stdout.WriteLine($"  import formats:  {SceneConverter.ImportExtensions.Length} (.{string.Join(", .", SceneConverter.ImportExtensions)})");
            stdout.WriteLine($"  export formats:  {SceneConverter.ExportExtensions.Length} (.{string.Join(", .", SceneConverter.ExportExtensions)})");
        }
        return CliExitCode.Success;
    }

    private static int ExecuteConvert(ConvertCommand cmd, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            string outPath = cmd.OutputPath!;
            string inExt = (cmd.FromFormat ?? Path.GetExtension(cmd.InputPath)).Trim().TrimStart('.').ToLowerInvariant();
            if (inExt == "sculta")
            {
                string src = File.ReadAllText(cmd.InputPath);
                var policy = ExecutionPolicy.CreateLocalDefault();
                var scene = new ModelingScene(policy);
                ScriptEvaluator.Evaluate(scene, src, cmd.Dialect, strictOverride: true);
                scene.ExportToFile(outPath, scene: true, pngSize: cmd.RenderSize, view: cmd.RenderView);
                if (cmd.AsJson)
                {
                    var rep = new ConversionReport("sculta", Path.GetExtension(outPath).TrimStart('.').ToLowerInvariant(), scene.PartNames.Count, 0, 0, (int)new FileInfo(outPath).Length, cmd.Repair, scene.Unit.ShortCode);
                    stdout.WriteLine(JsonSerializer.Serialize(rep, CliJsonContext.Default.ConversionReport));
                }
                else
                {
                    stdout.WriteLine($"converted {cmd.InputPath} -> {outPath} ({scene.PartNames.Count} parts)");
                }
                return CliExitCode.Success;
            }

            ConversionReport report = SceneConverter.ConvertFile(
                cmd.InputPath, outPath,
                fromUnit: cmd.FromUnit, toUnit: cmd.ToUnit,
                fromUp: cmd.FromUp, toUp: cmd.ToUp,
                ascii: cmd.Ascii, binary: cmd.Binary,
                merge: cmd.Merge, repair: cmd.Repair,
                extrudeHeight: cmd.ExtrudeHeight, sectionZ: cmd.SectionZ,
                voxelRes: cmd.VoxelRes, renderSize: cmd.RenderSize, renderView: cmd.RenderView);

            if (cmd.AsJson)
            {
                stdout.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.ConversionReport));
            }
            else
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"converted {report.InputFormat} -> {report.OutputFormat}: {report.PartCount} part(s), {report.TotalVertices}v/{report.TotalFaces}f, {report.OutputBytes} bytes ({report.EffectiveUnit})"));
            }

            return CliExitCode.Success;
        }
        catch (Exception ex)
        {
            return EmitFailure(ex.Message, CliExitCode.RuntimeError, cmd.AsJson, stdout, stderr);
        }
    }

    private static int ExecuteLedger(LedgerCommand cmd, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            string raw = ReadScriptInput(cmd.InputFile, stdin);
            LedgerReport report = SessionLedger.AnalyzeJsonl(raw, cmd.SchemaTokens, cmd.SkillFiles, cmd.VisionTokensPerImage);
            if (cmd.AsJson)
            {
                stdout.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.LedgerReport));
            }
            else
            {
                stdout.WriteLine(SessionLedger.FormatText(report));
            }
            return CliExitCode.Success;
        }
        catch (Exception ex)
        {
            return EmitFailure(ex.Message, CliExitCode.RuntimeError, cmd.AsJson, stdout, stderr);
        }
    }

    private static int ExecuteScript(
        ScriptCommand cmd,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr)
    {
        string source;
        try
        {
            source = ReadScriptInput(cmd.InputFile, stdin);
        }
        catch (Exception ex)
        {
            return EmitFailure(ex.Message, CliExitCode.RuntimeError, cmd.AsJson, stdout, stderr);
        }

        var policy = ExecutionPolicy.CreateLocalDefault();
        policy.StrictManifold = cmd.Strict;
        policy.RejectBooleanNudges = cmd.RejectBooleanNudges;
        policy.AllowFsImport = cmd.AllowFsImport;
        policy.FsImportRoot = cmd.FsImportRoot;

        var scene = new ModelingScene(policy);
        if (cmd.Unit is LengthUnit initialUnit)
        {
            scene.Unit = initialUnit;
        }

        Observation observation;
        try
        {
            observation = ScriptEvaluator.Evaluate(scene, source, cmd.Dialect, strictOverride: cmd.Strict);
        }
        catch (Exception ex)
        {
            int code = ScriptEvaluator.IsInvariantViolation(ex)
                ? CliExitCode.InvariantViolation
                : CliExitCode.RuntimeError;
            return EmitFailure(ex.Message, code, cmd.AsJson, stdout, stderr);
        }

        // Remind caller on stderr when a multi-part scene exports/renders without --scene
        bool hasAnyArtifactOutput =
            cmd.OutPath is not null ||
            cmd.RenderPath is not null ||
            cmd.DrawPath is not null;

        if (!cmd.ExportScene && hasAnyArtifactOutput && scene.PartNames.Count > 1)
        {
            string exportedPart = scene.LastModifiedPartName ?? scene.PartNames[^1];
            stderr.WriteLine(
                $"note: scene has {scene.PartNames.Count} named parts ({string.Join(", ", scene.PartNames)}); " +
                $"exporting only last-modified part '{exportedPart}'. Pass --scene to export/render all parts together.");
        }

        try
        {
            if (cmd.OutPath is not null)
            {
                scene.ExportToFile(
                    path: cmd.OutPath,
                    scene: cmd.ExportScene,
                    pngSize: cmd.RenderSize,
                    view: cmd.RenderView);
            }

            if (cmd.RenderPath is not null)
            {
                scene.ExportToFile(
                    path: cmd.RenderPath,
                    scene: cmd.ExportScene,
                    partName: null,
                    pngSize: cmd.RenderSize,
                    view: cmd.RenderView,
                    mode: cmd.RenderMode);
            }

            if (cmd.DrawPath is not null)
            {
                scene.ExportToFile(
                    path: cmd.DrawPath,
                    scene: cmd.ExportScene);
            }
        }
        catch (Exception ex)
        {
            return EmitFailure(ex.Message, CliExitCode.RuntimeError, cmd.AsJson, stdout, stderr);
        }

        if (cmd.Kind == ScriptCommandKind.Inspect)
        {
            string? part = cmd.InspectPart ?? scene.LastModifiedPartName;
            if (string.IsNullOrEmpty(part) || !scene.TryGetPartFeatures(part, out MeshFeatures? features) || features is null)
            {
                return EmitFailure(
                    $"Part '{part ?? "(none)"}' not found or has no geometry.",
                    CliExitCode.RuntimeError,
                    cmd.AsJson,
                    stdout,
                    stderr);
            }

            if (cmd.AsJson)
            {
                stdout.WriteLine(JsonSerializer.Serialize(features, Sculta.Application.Observations.ApplicationJsonContext.Default.MeshFeatures));
            }
            else
            {
                stdout.WriteLine(features.Summary(part, scene.Unit));
            }

            return CliExitCode.Success;
        }

        if (cmd.Kind == ScriptCommandKind.Lint)
        {
            LintReport lint = scene.Lint(cmd.IncludeRawBox, cmd.Profile);
            if (cmd.AsJson)
            {
                stdout.WriteLine(JsonSerializer.Serialize(lint, CliJsonContext.Default.LintReport));
            }
            else
            {
                stdout.WriteLine(FormatLintFullText(lint));
            }

            return CliExitCode.Success;
        }

        if (cmd.Critique)
        {
            LintReport lint = scene.Lint(cmd.IncludeRawBox, cmd.Profile);
            if (cmd.AsJson)
            {
                var combined = CliEvalWithLintResponse.From(observation, lint);
                stdout.WriteLine(JsonSerializer.Serialize(combined, CliJsonContext.Default.CliEvalWithLintResponse));
            }
            else
            {
                stdout.WriteLine(observation.Text);
                string? critiqueText = FormatLintCritiqueText(lint);
                if (!string.IsNullOrEmpty(critiqueText))
                {
                    stdout.WriteLine(critiqueText);
                }
            }

            return CliExitCode.Success;
        }

        if (cmd.AsJson)
        {
            stdout.WriteLine(JsonSerializer.Serialize(observation, CliJsonContext.Default.Observation));
        }
        else
        {
            stdout.WriteLine(observation.Text);
        }

        return CliExitCode.Success;
    }

    private static string ReadScriptInput(string? inputFile, TextReader stdin)
    {
        if (string.IsNullOrEmpty(inputFile) || inputFile == "-")
        {
            return stdin.ReadToEnd();
        }

        if (!File.Exists(inputFile))
        {
            throw new FileNotFoundException($"Input script not found: '{inputFile}'.", inputFile);
        }

        return File.ReadAllText(inputFile);
    }

    private static int EmitFailure(
        string message,
        int exitCode,
        bool asJson,
        TextWriter stdout,
        TextWriter stderr)
    {
        if (asJson)
        {
            var err = new CliErrorResponse(Ok: false, Error: message);
            stdout.WriteLine(JsonSerializer.Serialize(err, CliJsonContext.Default.CliErrorResponse));
        }
        else
        {
            stderr.WriteLine($"error: {message}");
        }

        return exitCode;
    }

    private static int WriteLineAndReturn(TextWriter writer, string content, int code)
    {
        writer.WriteLine(content);
        return code;
    }

    internal static string? FormatLintCritiqueText(LintReport report)
    {
        if (report.Findings.Length == 0)
        {
            return null; // 0 extra tokens on clean --critique builds
        }

        var sb = new StringBuilder(report.Findings.Length * 64);
        for (int i = 0; i < report.Findings.Length; i++)
        {
            LintFinding f = report.Findings[i];
            if (i > 0) sb.Append('\n');
            string sev = f.Severity == LintSeverity.Warn ? "WARN" : "INFO";
            sb.Append($"lint[{sev}|{f.Code}]: {f.Part}: {f.Message}");
        }

        return sb.ToString();
    }

    internal static string FormatLintFullText(LintReport report)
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
}
