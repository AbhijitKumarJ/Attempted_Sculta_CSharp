using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json.Serialization;

namespace Sculta.Primitives.Diagnostics;

[JsonConverter(typeof(JsonStringEnumConverter<LintProfile>))]
public enum LintProfile : byte
{
    General = 0,
    Mechanical = 1,
    Print = 2,
    Visual = 3
}

[JsonConverter(typeof(JsonStringEnumConverter<LintSeverity>))]
public enum LintSeverity : byte
{
    Info = 0,
    Warn = 1
}

[JsonConverter(typeof(JsonStringEnumConverter<ContactKind>))]
public enum ContactKind : byte
{
    Intersecting = 0,
    FlushContact = 1,
    NearGap = 2,
    Disjoint = 3
}

public sealed record LintFinding(
    [property: JsonPropertyName("severity")] LintSeverity Severity,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("part")] string Part,
    [property: JsonPropertyName("message")] string Message);

public sealed record PartContact(
    [property: JsonPropertyName("a")] string PartA,
    [property: JsonPropertyName("b")] string PartB,
    [property: JsonPropertyName("kind")] ContactKind Kind,
    [property: JsonPropertyName("min_distance")] double MinDistance);

public static class LintProfiles
{
    public static LintProfile Parse(string? value) => (value ?? "general").Trim().ToLowerInvariant() switch
    {
        "general" or "default" => LintProfile.General,
        "mechanical" or "mech" => LintProfile.Mechanical,
        "print" or "dfm" => LintProfile.Print,
        var other => throw new ArgumentException(
            $"unknown lint profile '{other}' (valid: general, mechanical, print)", nameof(value)),
    };

    public static string AsStr(LintProfile profile) => profile switch
    {
        LintProfile.Mechanical => "mechanical",
        LintProfile.Print => "print",
        _ => "general",
    };

    /// <summary>Exact upstream 0.4.7 thresholds for each profile.</summary>
    public static LintOptions ForProfile(LintProfile profile) => profile switch
    {
        LintProfile.Mechanical => new LintOptions(
            ExtremeAspectRatio: 25.0,
            SheetAspectRatio: 100.0,
            GrazingRatio: 5e-4),
        LintProfile.Print => new LintOptions(
            ThinWallProxyThreshold: 0.01,
            ExtremeAspectRatio: 20.0,
            SheetAspectRatio: 80.0,
            GrazingRatio: 5e-4),
        _ => new LintOptions(),
    };
}

public sealed record LintOptions(
    bool IncludeRawBox = false,
    double ThinWallProxyThreshold = 0.005,
    double ExtremeAspectRatio = 45.0,
    double DegenerateFaceFraction = 0.005,
    double SheetAspectRatio = 200.0,
    double GrazingRatio = 3e-4,
    double? ContactTolerance = null,
    bool ReportDisjoint = false,
    bool IncludeConsumedHelpers = false);

public sealed record LintReport(
    [property: JsonPropertyName("clean")] bool Clean,
    [property: JsonPropertyName("findings")] ImmutableArray<LintFinding> Findings,
    [property: JsonPropertyName("contacts")] ImmutableArray<PartContact> Contacts,
    [property: JsonPropertyName("text")] string Text)
{
    [JsonIgnore]
    public bool HasWarnings => Findings.Any(f => f.Severity == LintSeverity.Warn);
}
