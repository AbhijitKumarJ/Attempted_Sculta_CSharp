using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Sculta.Cad.CncDfm;
using Sculta.Cad.Fits;
using Sculta.Cad.Params;
using Sculta.Cad.SpatialProbe;
using Sculta.Cad.StepImport;

namespace Sculta.Cad.Serialization;

public sealed record CadExportInfo(string Out, int Bytes);

public sealed record CadStepImportJson(
    StepDocumentSummary Summary,
    ImmutableArray<string> Parts,
    bool Watertight,
    SortedDictionary<string, int> SkippedFaces,
    ImmutableArray<string> OpenParts,
    CadExportInfo? Exported);

public sealed record CadCncOutputJson(bool Machinable, ImmutableArray<CncReport> Parts);

public sealed record CadFastenersJson(ImmutableArray<MetricFastenerSpec> Fasteners);

public sealed record CadParamsOutputJson(
    ParamSchema Schema,
    ImmutableArray<ParamDelta> Deltas,
    ImmutableArray<string>? Parts = null,
    CadExportInfo? Exported = null);

public sealed record CadAnchorsOutputJson(ImmutableArray<AnchorCheckResult> Anchors);

public sealed record CadErrorJson(string Error);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(StepColor))]
[JsonSerializable(typeof(StepAssemblyNode))]
[JsonSerializable(typeof(StepSolidSummary))]
[JsonSerializable(typeof(StepDocumentSummary))]
[JsonSerializable(typeof(CadStepImportJson))]
[JsonSerializable(typeof(CadExportInfo))]
[JsonSerializable(typeof(CncCheck))]
[JsonSerializable(typeof(CncReport))]
[JsonSerializable(typeof(CadCncOutputJson))]
[JsonSerializable(typeof(ToleranceBand))]
[JsonSerializable(typeof(IsoFitResult))]
[JsonSerializable(typeof(MetricFastenerSpec))]
[JsonSerializable(typeof(ImmutableArray<MetricFastenerSpec>))]
[JsonSerializable(typeof(CadFastenersJson))]
[JsonSerializable(typeof(ParamSpec))]
[JsonSerializable(typeof(ParamSchema))]
[JsonSerializable(typeof(ParamDelta))]
[JsonSerializable(typeof(CadParamsOutputJson))]
[JsonSerializable(typeof(ProbedSurfaceKind))]
[JsonSerializable(typeof(SurfaceProbeResult))]
[JsonSerializable(typeof(NamedAnchor))]
[JsonSerializable(typeof(ImmutableArray<NamedAnchor>))]
[JsonSerializable(typeof(List<NamedAnchor>))]
[JsonSerializable(typeof(AnchorCheckResult))]
[JsonSerializable(typeof(CadAnchorsOutputJson))]
[JsonSerializable(typeof(CadErrorJson))]
[JsonSerializable(typeof(SortedDictionary<string, int>))]
internal sealed partial class CadJsonContext : JsonSerializerContext;
