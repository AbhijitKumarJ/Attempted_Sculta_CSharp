using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Units;

namespace Sculta.Cli;

internal enum ScriptCommandKind : byte
{
    Eval = 0,
    Lint,
    Render,
    Draw,
    Inspect,
}

internal abstract record CliCommand;

internal sealed record HelpCommand(string? Subcommand = null) : CliCommand;

internal sealed record VersionCommand : CliCommand;

internal sealed record SpecCommand(
    Dialect Dialect,
    bool Gbnf,
    string? Topic) : CliCommand;

internal sealed record DoctorCommand(bool AsJson) : CliCommand;

internal sealed record ConvertCommand(
    string InputPath,
    string? OutputPath,
    string? FromFormat,
    string? ToFormat,
    string? FromUnit,
    string? ToUnit,
    string? FromUp,
    string? ToUp,
    bool Ascii,
    bool Binary,
    bool Merge,
    bool Repair,
    double ExtrudeHeight,
    double? SectionZ,
    int VoxelRes,
    int RenderSize,
    string RenderView,
    Dialect Dialect,
    bool AsJson) : CliCommand;

internal sealed record LedgerCommand(
    string? InputFile,
    bool AsJson,
    int SchemaTokens,
    string[] SkillFiles,
    int? VisionTokensPerImage) : CliCommand;

internal sealed record ScriptCommand(
    ScriptCommandKind Kind,
    Dialect Dialect,
    LengthUnit? Unit,
    bool Strict,
    bool RejectBooleanNudges,
    bool AllowFsImport,
    string? FsImportRoot,
    bool Critique,
    bool IncludeRawBox,
    LintProfile Profile,
    bool AsJson,
    bool ExportScene,
    string? OutPath,
    string? RenderPath,
    string? DrawPath,
    int RenderSize,
    string RenderView,
    string? InputFile,
    string? InspectPart = null,
    string RenderMode = "shaded") : CliCommand;

internal sealed class CliUsageException(string message) : System.Exception(message);
