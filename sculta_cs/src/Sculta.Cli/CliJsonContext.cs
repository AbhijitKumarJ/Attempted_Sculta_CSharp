using System.Collections.Generic;
using System.Text.Json.Serialization;
using Sculta.Application.Observations;
using Sculta.Application.Sessions;
using Sculta.Primitives.Diagnostics;

namespace Sculta.Cli;

internal sealed record CliDoctorResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("mcp_root")] string? McpRoot,
    [property: JsonPropertyName("import_formats")] string[] ImportFormats,
    [property: JsonPropertyName("export_formats")] string[] ExportFormats);

internal sealed record CliErrorResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] string Error);

internal sealed record CliEvalWithLintResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("elapsed_ms")] double ElapsedMs,
    [property: JsonPropertyName("revision")] ulong Revision,
    [property: JsonPropertyName("parts")] SortedDictionary<string, MeshInvariants> Parts,
    [property: JsonPropertyName("diff")] string Diff,
    [property: JsonPropertyName("warnings")] List<string> Warnings,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("lint")] LintReport Lint)
{
    public static CliEvalWithLintResponse From(Observation obs, LintReport lint) => new(
        Ok: obs.Ok,
        ElapsedMs: obs.ElapsedMs,
        Revision: obs.Revision,
        Parts: obs.Parts,
        Diff: obs.Diff,
        Warnings: obs.Warnings,
        Text: obs.Text,
        Lint: lint);
}

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(Observation))]
[JsonSerializable(typeof(LintReport))]
[JsonSerializable(typeof(CliErrorResponse))]
[JsonSerializable(typeof(CliEvalWithLintResponse))]
[JsonSerializable(typeof(ConversionReport))]
[JsonSerializable(typeof(LedgerReport))]
[JsonSerializable(typeof(CliDoctorResponse))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
