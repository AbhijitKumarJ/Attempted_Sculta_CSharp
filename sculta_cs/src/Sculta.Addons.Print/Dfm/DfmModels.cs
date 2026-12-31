using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace Sculta.Addons.Print.Dfm;

/// <summary>
/// 5-slot severity enum mapped directly to heatmap material slots (0..4).
/// </summary>
public enum FaceSeverity : ushort
{
    Ok = 0,
    BedContact = 1,
    Bridge = 2,
    Warning = 3,
    Critical = 4,
}

public enum DfmCheckStatus
{
    Pass,
    Warn,
    Fail,
    Skipped,
}

public sealed record DfmOptions(
    double? LayerHeightMm = null,
    double? NozzleMm = null,
    double? OverhangDeg = null,
    double? MinWallMm = null,
    double? MinClearanceMm = null,
    double? MaxBridgeMm = null,
    double InfillRatio = 0.15,
    int WallLoops = 2,
    bool SkipWallThickness = false,
    bool PlateCenterXy = true,
    double? SliceStepMm = null)
{
    public static DfmOptions Default { get; } = new();
}

public sealed record DfmIssue(
    string Check,
    FaceSeverity Severity,
    string Message,
    int Count,
    ImmutableArray<int> AffectedFaces,
    double[]? LocationMm = null,
    double? MeasuredValue = null,
    double? ThresholdValue = null);

public sealed record PrintStats(
    double[] BboxMinMm,
    double[] BboxMaxMm,
    double[] SizeMm,
    double VolumeMm3,
    double SurfaceAreaMm2,
    double EstMassG,
    double EstPrintTimeMin,
    double BedContactAreaMm2,
    double OverhangAreaMm2,
    double SupportVolumeProxyMm3,
    int FloatingIslandCount,
    int UnsupportedCeilingCount,
    double? MinWallMm,
    double HeightToWidthRatio,
    double[] ComMm,
    double? MinPartClearanceMm,
    int UniqueMaterials,
    int AmsSwapCount,
    double PurgeMassG,
    double PurgeTimeMin,
    bool Watertight,
    int NonManifoldEdges,
    int NonManifoldVerts,
    int BoundaryEdges);

public sealed record DfmReport(
    bool Printable,
    string PrinterId,
    string MaterialId,
    SortedDictionary<string, DfmCheckStatus> Checks,
    ImmutableArray<DfmIssue> Issues,
    PrintStats Stats,
    ImmutableArray<FaceSeverity> FaceSeverities);

public enum JsonDetail
{
    Summary,
    Compact,
    Full,
}

/// <summary>
/// Bounded issue view for CLI/MCP JSON serialization (omits unbounded per-face index lists).
/// </summary>
public sealed record CompactDfmIssue(
    string Check,
    FaceSeverity Severity,
    string Message,
    int Count,
    double[]? LocationMm,
    double? MeasuredValue,
    double? ThresholdValue)
{
    public static CompactDfmIssue From(DfmIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return new CompactDfmIssue(
            issue.Check,
            issue.Severity,
            issue.Message,
            issue.Count,
            issue.LocationMm,
            issue.MeasuredValue,
            issue.ThresholdValue);
    }
}

/// <summary>
/// Bounded report view for CLI/MCP JSON serialization (omits <c>face_severities</c> and <c>affected_faces</c>).
/// </summary>
public sealed record CompactDfmReport(
    bool Printable,
    string PrinterId,
    string MaterialId,
    SortedDictionary<string, DfmCheckStatus> Checks,
    ImmutableArray<CompactDfmIssue> Issues,
    PrintStats Stats)
{
    public static CompactDfmReport From(DfmReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var compact = ImmutableArray.CreateBuilder<CompactDfmIssue>(report.Issues.Length);
        foreach (DfmIssue issue in report.Issues)
        {
            compact.Add(CompactDfmIssue.From(issue));
        }

        return new CompactDfmReport(
            report.Printable,
            report.PrinterId,
            report.MaterialId,
            new SortedDictionary<string, DfmCheckStatus>(report.Checks, StringComparer.Ordinal),
            compact.MoveToImmutable(),
            report.Stats);
    }
}

/// <summary>
/// Minimal summary view for <c>--detail summary</c> pass/fail gates.
/// </summary>
public sealed record SummaryDfmReport(
    bool Printable,
    string PrinterId,
    string MaterialId,
    SortedDictionary<string, DfmCheckStatus> Checks,
    int IssueCount,
    int FailCount,
    int WarnCount,
    double[] SizeMm,
    double VolumeMm3,
    double EstMassG,
    double EstPrintTimeMin)
{
    public static SummaryDfmReport From(DfmReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        int failCount = 0;
        int warnCount = 0;
        foreach (DfmIssue issue in report.Issues)
        {
            if (issue.Severity == FaceSeverity.Critical)
            {
                failCount++;
            }
            else if (issue.Severity == FaceSeverity.Warning)
            {
                warnCount++;
            }
        }

        return new SummaryDfmReport(
            report.Printable,
            report.PrinterId,
            report.MaterialId,
            new SortedDictionary<string, DfmCheckStatus>(report.Checks, StringComparer.Ordinal),
            report.Issues.Length,
            failCount,
            warnCount,
            report.Stats.SizeMm,
            report.Stats.VolumeMm3,
            report.Stats.EstMassG,
            report.Stats.EstPrintTimeMin);
    }
}
