using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sculta.Addons.Print.Profiles;
using Sculta.Primitives.Math;

namespace Sculta.Addons.Print.Calibration;

[JsonConverter(typeof(JsonStringEnumConverter<BoreOrientation>))]
public enum BoreOrientation : byte
{
    Vertical = 0,
    Horizontal = 1,
    Angled = 2,
}

[JsonConverter(typeof(JsonStringEnumConverter<CalibrationStatus>))]
public enum CalibrationStatus : byte
{
    Calibrated = 0,
    Missing = 1,
}

public sealed record FitCalibrationEntry(
    string Printer,
    double NozzleMm,
    string Material,
    BoreOrientation Orientation,
    double BoreUndersizeDiameterMm,
    string? Notes = null);

public sealed record FitCalibrationProfile(
    string Units,
    IReadOnlyList<FitCalibrationEntry> Entries)
{
    public static FitCalibrationProfile Empty { get; } = new("mm", []);

    public void Validate()
    {
        if (!string.Equals(Units?.Trim(), "mm", StringComparison.OrdinalIgnoreCase))
        {
            throw new PrintException(PrintErrorKind.InvalidOption, $"Calibration profile units must be 'mm' (got '{Units}').");
        }

        for (int i = 0; i < Entries.Count; i++)
        {
            FitCalibrationEntry e = Entries[i];
            if (string.IsNullOrWhiteSpace(e.Printer) || string.IsNullOrWhiteSpace(e.Material))
            {
                throw new PrintException(PrintErrorKind.InvalidOption, $"Calibration entry {i} must specify non-empty printer and material.");
            }

            if (!double.IsFinite(e.NozzleMm) || e.NozzleMm <= 0.0)
            {
                throw new PrintException(PrintErrorKind.InvalidOption, $"Calibration entry {i} nozzle_mm must be finite and > 0.");
            }

            if (!double.IsFinite(e.BoreUndersizeDiameterMm))
            {
                throw new PrintException(PrintErrorKind.InvalidOption, $"Calibration entry {i} bore_undersize_diameter_mm must be finite.");
            }
        }
    }

    public FitCalibrationEntry? Lookup(string printerId, double nozzleMm, string materialId, BoreOrientation orientation)
    {
        string pKey = FitCalibrationService.CanonicalPrinterKey(printerId);
        string mKey = FitCalibrationService.CanonicalMaterialKey(materialId);
        foreach (FitCalibrationEntry e in Entries)
        {
            if (FitCalibrationService.CanonicalPrinterKey(e.Printer) == pKey &&
                FitCalibrationService.CanonicalMaterialKey(e.Material) == mKey &&
                e.Orientation == orientation &&
                Math.Abs(e.NozzleMm - nozzleMm) <= 1e-3)
            {
                return e;
            }
        }

        return null;
    }
}

public sealed record FitResolution(
    string Units,
    string PrinterId,
    double NozzleMm,
    string MaterialId,
    BoreOrientation Orientation,
    double NominalShaftDiameterMm,
    double RadialClearanceMm,
    double TargetFinishedBoreDiameterMm,
    double? DiametralCorrectionMm,
    double CompensatedCutterDiameterMm,
    CalibrationStatus CalibrationStatus,
    string? Note = null);

/// <summary>
/// Local measured fit-allowance calibration keyed strictly by (printer, nozzle, material, orientation).
/// Never cross-inherits across orientations (upstream <c>sculta-print/src/calibration.rs</c>).
/// </summary>
public static class FitCalibrationService
{
    public static BoreOrientation OrientationFromAxis(Vec3 axis)
    {
        double len = axis.Length;
        if (!double.IsFinite(len) || len <= 1e-12) return BoreOrientation.Angled;
        double az = Math.Abs(axis.Z / len);
        if (az >= 0.996) return BoreOrientation.Vertical;
        if (az <= 0.087) return BoreOrientation.Horizontal;
        return BoreOrientation.Angled;
    }

    public static BoreOrientation ParseOrientation(string raw) =>
        (raw ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "vertical" or "v" or "z" => BoreOrientation.Vertical,
            "horizontal" or "h" or "xy" or "x" or "y" => BoreOrientation.Horizontal,
            "angled" or "oblique" => BoreOrientation.Angled,
            _ => throw new PrintException(PrintErrorKind.InvalidOption,
                $"Invalid bore orientation '{raw}' (expected vertical, horizontal, or angled)."),
        };

    public static FitResolution ResolveBoreFit(
        FitCalibrationProfile? profile,
        string printerId,
        double nozzleMm,
        string materialId,
        BoreOrientation orientation,
        double nominalShaftDiameterMm,
        double radialClearanceMm)
    {
        if (!double.IsFinite(nominalShaftDiameterMm) || nominalShaftDiameterMm <= 0.0)
            throw new PrintException(PrintErrorKind.InvalidOption, "nominal_shaft_diameter_mm must be finite and > 0.");
        if (!double.IsFinite(radialClearanceMm))
            throw new PrintException(PrintErrorKind.InvalidOption, "radial_clearance_mm must be finite.");
        if (!double.IsFinite(nozzleMm) || nozzleMm <= 0.0)
            throw new PrintException(PrintErrorKind.InvalidOption, "nozzle_mm must be finite and > 0.");

        double targetFinished = nominalShaftDiameterMm + (2.0 * radialClearanceMm);
        if (targetFinished <= 0.0)
            throw new PrintException(PrintErrorKind.InvalidOption, "Target finished bore diameter must be positive.");

        string pCanon = CanonicalPrinterKey(printerId);
        string mCanon = CanonicalMaterialKey(materialId);
        FitCalibrationEntry? entry = profile?.Lookup(pCanon, nozzleMm, mCanon, orientation);

        if (entry is not null)
        {
            double corr = entry.BoreUndersizeDiameterMm;
            double cutter = targetFinished + corr;
            if (cutter <= 0.0)
                throw new PrintException(PrintErrorKind.InvalidOption, "Compensated cutter diameter must be positive.");

            return new FitResolution(
                "mm", pCanon, nozzleMm, mCanon, orientation,
                nominalShaftDiameterMm, radialClearanceMm, targetFinished,
                corr, cutter, CalibrationStatus.Calibrated, entry.Notes);
        }

        return new FitResolution(
            "mm", pCanon, nozzleMm, mCanon, orientation,
            nominalShaftDiameterMm, radialClearanceMm, targetFinished,
            null, targetFinished, CalibrationStatus.Missing,
            $"No calibration entry for ({pCanon}, {nozzleMm:F2}mm, {mCanon}, {orientation}); using uncompensated target finished diameter.");
    }

    internal static string CanonicalPrinterKey(string raw)
    {
        try { return PrintCatalog.GetPrinter(raw).Id; }
        catch { return raw.Trim().ToLowerInvariant(); }
    }

    internal static string CanonicalMaterialKey(string raw)
    {
        try { return PrintCatalog.GetMaterial(raw).Id; }
        catch { return raw.Trim().ToUpperInvariant(); }
    }
}
