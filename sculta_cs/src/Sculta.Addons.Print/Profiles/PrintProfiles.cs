using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace Sculta.Addons.Print.Profiles;

public enum PrintTech
{
    Fdm,
    Msla,
    Sls,
}

public enum PrinterKinematics
{
    Bedslinger,
    CoreXy,
    FlyingGantryCoreXy,
    CoreXyToolchanger,
    DualNozzleCoreXy,
    TiltReleaseLcd,
    MaskedSla,
    LaserPowderBed,
}

public readonly record struct ExclusionZoneMm(
    string Label,
    double MinX,
    double MinY,
    double MaxX,
    double MaxY);

public readonly record struct PurgeModel(
    double GramsPerSwap,
    double SecondsPerSwap,
    double PrimeTowerMinFootprintMm);

public sealed record PrinterProfile(
    string Id,
    string Name,
    string Manufacturer,
    PrintTech Tech,
    PrinterKinematics Kinematics,
    double BuildXMm,
    double BuildYMm,
    double BuildZMm,
    double PhysicalBedXMm,
    double PhysicalBedYMm,
    double UsableOriginOffsetXMm,
    double UsableOriginOffsetYMm,
    ImmutableArray<ExclusionZoneMm> ExclusionZones,
    ImmutableArray<double> NozzleDiametersMm,
    double DefaultNozzleMm,
    double XyResXMm,
    double XyResYMm,
    double MinLayerHeightMm,
    double MaxLayerHeightMm,
    double DefaultLayerHeightMm,
    bool Enclosed,
    int? HeatedChamberC,
    int? MaxNozzleTempC,
    int? MaxBedTempC,
    bool HardenedNozzle,
    int MultiMaterialSlots,
    int Toolheads,
    PurgeModel Purge,
    double DefaultOverhangDeg,
    double MinWallMm,
    double MinClearanceMm,
    double MaxBridgeMm,
    string Notes);

public sealed record MaterialProfile(
    string Id,
    string Name,
    PrintTech Tech,
    double DensityGPerCm3,
    int? NozzleTempMinC,
    int? NozzleTempMaxC,
    int? BedTempMinC,
    int? BedTempMaxC,
    int? ChamberTempC,
    bool RequiresEnclosure,
    bool RequiresHardenedNozzle,
    double ShrinkagePct,
    double MaxBridgeMm,
    double MaxOverhangDeg,
    double MinWallMm,
    double MinClearanceMm,
    double MaxVolumetricFlowMm3PerS);

public sealed record HeatInsertSpec(
    string Id,
    double InsertOdMm,
    double InsertLengthMm,
    double PilotHoleDiameterMm,
    double BlindDepthMm,
    double MinBossOdMm,
    double LeadInChamferMm);

public static class PrintCatalog
{
    public const string DefaultPrinterId = "bambu_p1s";

    private static readonly PurgeModel PurgeNone = new(0.0, 0.0, 0.0);
    private static readonly PurgeModel PurgeAmsSingleNozzle = new(0.85, 65.0, 35.0);
    private static readonly PurgeModel PurgeMmuSingleNozzle = new(0.70, 55.0, 35.0);
    private static readonly PurgeModel PurgeToolchanger = new(0.05, 8.0, 15.0);

    private static readonly ImmutableArray<ExclusionZoneMm> NoExclusions = [];
    private static readonly ImmutableArray<ExclusionZoneMm> BambuCutterCorner =
    [
        new ExclusionZoneMm("filament_cutter_lever", 0.0, 0.0, 18.0, 28.0),
    ];

    private static readonly ImmutableArray<double> BambuNozzles = [0.2, 0.4, 0.6, 0.8];
    private static readonly ImmutableArray<double> PrusaNozzles = [0.25, 0.4, 0.6, 0.8];
    private static readonly ImmutableArray<double> VoronNozzles = [0.4, 0.6];
    private static readonly ImmutableArray<double> CrealityK2Nozzles = [0.4, 0.6, 0.8];
    private static readonly ImmutableArray<double> NoNozzles = [];

    public static readonly ImmutableArray<PrinterProfile> Printers =
    [
        new("bambu_a1_mini", "Bambu Lab A1 mini", "Bambu Lab", PrintTech.Fdm, PrinterKinematics.Bedslinger,
            180, 180, 180, 180, 180, 0, 0, NoExclusions, BambuNozzles, 0.4, 0.05, 0.05, 0.08, 0.28, 0.20,
            false, null, 300, 80, false, 4, 1, PurgeAmsSingleNozzle, 48.0, 0.84, 0.20, 22.0,
            "AMS Lite (4 slots); bedslinger Y-inertia favors low-Z orientation."),

        new("bambu_a1", "Bambu Lab A1", "Bambu Lab", PrintTech.Fdm, PrinterKinematics.Bedslinger,
            256, 256, 256, 256, 256, 0, 0, NoExclusions, BambuNozzles, 0.4, 0.05, 0.05, 0.08, 0.28, 0.20,
            false, null, 300, 100, false, 4, 1, PurgeAmsSingleNozzle, 48.0, 0.84, 0.20, 22.0,
            "AMS Lite (4 slots); full 256 mm bedslinger build plate."),

        new("bambu_p1s", "Bambu Lab P1S", "Bambu Lab", PrintTech.Fdm, PrinterKinematics.CoreXy,
            256, 256, 256, 256, 256, 0, 0, BambuCutterCorner, BambuNozzles, 0.4, 0.05, 0.05, 0.08, 0.28, 0.20,
            true, null, 300, 100, false, 16, 1, PurgeAmsSingleNozzle, 50.0, 0.84, 0.20, 25.0,
            "Enclosed CoreXY; AMS up to 16 slots; front-left cutter exclusion (18x28 mm)."),

        new("bambu_x1c", "Bambu Lab X1-Carbon", "Bambu Lab", PrintTech.Fdm, PrinterKinematics.CoreXy,
            256, 256, 256, 256, 256, 0, 0, BambuCutterCorner, BambuNozzles, 0.4, 0.05, 0.05, 0.08, 0.28, 0.20,
            true, null, 300, 110, true, 16, 1, PurgeAmsSingleNozzle, 55.0, 0.84, 0.20, 25.0,
            "Hardened steel nozzle, LiDAR, AMS up to 16 slots; ABS/ASA/PA-CF ready."),

        new("bambu_h2d_single", "Bambu Lab H2D (Single-Nozzle Zone)", "Bambu Lab", PrintTech.Fdm, PrinterKinematics.DualNozzleCoreXy,
            325, 320, 325, 350, 320, 0, 0, NoExclusions, BambuNozzles, 0.4, 0.05, 0.05, 0.08, 0.28, 0.20,
            true, 65, 350, 120, true, 16, 1, PurgeAmsSingleNozzle, 55.0, 0.84, 0.20, 25.0,
            "Single-nozzle printable zone (325x320x325 mm inside 350x320 mm physical bed)."),

        new("bambu_h2d_dual", "Bambu Lab H2D (Dual-Nozzle Overlap)", "Bambu Lab", PrintTech.Fdm, PrinterKinematics.DualNozzleCoreXy,
            300, 320, 320, 350, 320, 25, 0, NoExclusions, BambuNozzles, 0.4, 0.05, 0.05, 0.08, 0.28, 0.20,
            true, 65, 350, 120, true, 16, 2, PurgeToolchanger, 55.0, 0.84, 0.20, 25.0,
            "Dual-nozzle overlap zone (300x320x320 mm); dissimilar support interfaces, near-zero purge."),

        new("prusa_mk4s", "Prusa MK4S", "Prusa Research", PrintTech.Fdm, PrinterKinematics.Bedslinger,
            250, 210, 220, 250, 210, 0, 0, NoExclusions, PrusaNozzles, 0.4, 0.05, 0.05, 0.05, 0.30, 0.20,
            false, null, 290, 120, false, 5, 1, PurgeMmuSingleNozzle, 55.0, 0.84, 0.20, 25.0,
            "360-degree high-flow cooling (strong overhangs up to 55 deg), MMU3 (5 slots)."),

        new("prusa_core_one", "Prusa CORE One", "Prusa Research", PrintTech.Fdm, PrinterKinematics.CoreXy,
            250, 220, 270, 250, 220, 0, 0, NoExclusions, PrusaNozzles, 0.4, 0.05, 0.05, 0.05, 0.30, 0.20,
            true, 55, 290, 120, false, 5, 1, PurgeMmuSingleNozzle, 55.0, 0.84, 0.20, 25.0,
            "Enclosed CoreXY with active chamber temperature control and MMU3 support."),

        new("prusa_xl", "Original Prusa XL (5-Toolhead)", "Prusa Research", PrintTech.Fdm, PrinterKinematics.CoreXyToolchanger,
            360, 360, 360, 360, 360, 0, 0, NoExclusions, PrusaNozzles, 0.4, 0.05, 0.05, 0.05, 0.30, 0.20,
            false, null, 290, 120, false, 5, 5, PurgeToolchanger, 50.0, 0.84, 0.20, 25.0,
            "1-5 independent toolheads; near-zero purge waste; supports dissimilar TPU+PLA."),

        new("voron_24_250", "Voron 2.4 250", "Voron Design", PrintTech.Fdm, PrinterKinematics.FlyingGantryCoreXy,
            250, 250, 250, 250, 250, 0, 0, NoExclusions, VoronNozzles, 0.4, 0.05, 0.05, 0.08, 0.30, 0.20,
            true, 55, 300, 115, true, 1, 1, PurgeNone, 48.0, 0.84, 0.20, 22.0,
            "Flying-gantry CoreXY; Klipper/Moonraker native; ABS/ASA workhorse."),

        new("voron_24_300", "Voron 2.4 300", "Voron Design", PrintTech.Fdm, PrinterKinematics.FlyingGantryCoreXy,
            300, 300, 300, 300, 300, 0, 0, NoExclusions, VoronNozzles, 0.4, 0.05, 0.05, 0.08, 0.30, 0.20,
            true, 55, 300, 115, true, 1, 1, PurgeNone, 48.0, 0.84, 0.20, 22.0,
            "Flying-gantry CoreXY 300 mm^3; Klipper/Moonraker native; ABS/ASA workhorse."),

        new("voron_24_350", "Voron 2.4 350", "Voron Design", PrintTech.Fdm, PrinterKinematics.FlyingGantryCoreXy,
            350, 350, 350, 350, 350, 0, 0, NoExclusions, VoronNozzles, 0.4, 0.05, 0.05, 0.08, 0.30, 0.20,
            true, 55, 300, 115, true, 1, 1, PurgeNone, 48.0, 0.84, 0.20, 22.0,
            "Flying-gantry CoreXY 350 mm^3; Klipper/Moonraker native; ABS/ASA workhorse."),

        new("creality_k1c", "Creality K1C", "Creality", PrintTech.Fdm, PrinterKinematics.CoreXy,
            220, 220, 250, 220, 220, 0, 0, NoExclusions, [0.4], 0.4, 0.05, 0.05, 0.10, 0.30, 0.20,
            true, null, 300, 100, true, 1, 1, PurgeNone, 48.0, 0.84, 0.20, 22.0,
            "Enclosed Klipper CoreXY with hardened 0.4 mm nozzle (CF-ready)."),

        new("creality_k2_plus", "Creality K2 Plus", "Creality", PrintTech.Fdm, PrinterKinematics.CoreXy,
            350, 350, 350, 350, 350, 0, 0, NoExclusions, CrealityK2Nozzles, 0.4, 0.05, 0.05, 0.08, 0.30, 0.20,
            true, 60, 350, 120, true, 16, 1, PurgeAmsSingleNozzle, 50.0, 0.84, 0.20, 24.0,
            "Enclosed actively heated CoreXY with CFS multi-color up to 16 slots."),

        new("elegoo_mars_5_ultra", "Elegoo Mars 5 Ultra", "Elegoo", PrintTech.Msla, PrinterKinematics.TiltReleaseLcd,
            153.36, 77.76, 165.0, 153.36, 77.76, 0, 0, NoExclusions, NoNozzles, 0.05, 0.018, 0.018, 0.01, 0.20, 0.05,
            true, null, null, null, false, 1, 1, PurgeNone, 30.0, 1.00, 0.15, 2.5,
            "9K tilt-release MSLA resin printer (18 um XY pixel pitch)."),

        new("elegoo_saturn_4_ultra", "Elegoo Saturn 4 Ultra", "Elegoo", PrintTech.Msla, PrinterKinematics.TiltReleaseLcd,
            218.88, 122.88, 220.0, 218.88, 122.88, 0, 0, NoExclusions, NoNozzles, 0.05, 0.019, 0.024, 0.01, 0.20, 0.05,
            true, null, null, null, false, 1, 1, PurgeNone, 30.0, 1.00, 0.15, 2.5,
            "12K tilt-release MSLA resin printer (19x24 um XY pixel pitch)."),

        new("formlabs_form_4", "Formlabs Form 4", "Formlabs", PrintTech.Msla, PrinterKinematics.MaskedSla,
            200.0, 125.0, 210.0, 200.0, 125.0, 0, 0, NoExclusions, NoNozzles, 0.05, 0.050, 0.050, 0.025, 0.20, 0.05,
            true, null, null, null, false, 1, 1, PurgeNone, 30.0, 1.00, 0.10, 3.0,
            "Low Force Display (LFD) masked SLA resin printer (50 um XY)."),

        new("formlabs_fuse_1p", "Formlabs Fuse 1+", "Formlabs", PrintTech.Sls, PrinterKinematics.LaserPowderBed,
            165.0, 165.0, 300.0, 165.0, 165.0, 0, 0, NoExclusions, NoNozzles, 0.11, 0.110, 0.110, 0.11, 0.11, 0.11,
            true, null, null, null, false, 1, 1, PurgeNone, 90.0, 0.80, 0.50, 165.0,
            "Powder-bed SLS PA12 printer; self-supporting powder bed (no overhang/island limits)."),
    ];

    public static readonly ImmutableArray<MaterialProfile> Materials =
    [
        new("PLA", "PLA", PrintTech.Fdm, 1.24, 195, 225, 55, 65, null, false, false, 0.30, 25.0, 50.0, 0.84, 0.20, 21.0),
        new("PETG", "PETG", PrintTech.Fdm, 1.27, 225, 255, 70, 85, null, false, false, 0.40, 18.0, 45.0, 0.84, 0.25, 16.0),
        new("ABS", "ABS", PrintTech.Fdm, 1.05, 240, 270, 95, 110, 45, true, false, 0.60, 12.0, 45.0, 0.90, 0.25, 18.0),
        new("ASA", "ASA", PrintTech.Fdm, 1.07, 245, 275, 95, 110, 50, true, false, 0.55, 12.0, 45.0, 0.90, 0.25, 18.0),
        new("TPU", "TPU 95A", PrintTech.Fdm, 1.21, 215, 240, 40, 60, null, false, false, 0.80, 8.0, 40.0, 1.20, 0.35, 4.5),
        new("PA_CF", "PA-CF (Carbon Fiber Nylon)", PrintTech.Fdm, 1.18, 270, 300, 85, 100, 60, true, true, 0.30, 15.0, 45.0, 1.00, 0.25, 12.0),
        new("RESIN_STD", "Standard Photopolymer Resin", PrintTech.Msla, 1.15, null, null, null, null, 25, true, false, 1.20, 2.5, 30.0, 1.00, 0.15, 0.0),
        new("RESIN_TOUGH", "Tough / Engineering Resin", PrintTech.Msla, 1.18, null, null, null, null, 25, true, false, 1.00, 3.0, 30.0, 0.80, 0.15, 0.0),
        new("SLS_PA12", "SLS Nylon 12 (PA12)", PrintTech.Sls, 1.01, null, null, null, null, 170, true, false, 1.50, 165.0, 90.0, 0.80, 0.50, 0.0),
    ];

    public static readonly ImmutableArray<HeatInsertSpec> HeatInserts =
    [
        new("M2", 3.2, 3.0, 3.2, 4.0, 6.4, 0.4),
        new("M2.5", 3.6, 4.0, 3.6, 5.0, 7.2, 0.4),
        new("M3_voron", 5.0, 4.0, 4.0, 5.0, 8.5, 0.5),
        new("M3_std", 4.6, 5.7, 4.0, 6.7, 8.5, 0.5),
        new("M4", 6.3, 8.1, 5.6, 9.1, 11.0, 0.6),
        new("M5", 7.5, 9.5, 6.4, 10.5, 13.0, 0.7),
    ];

    public static PrinterProfile GetPrinter(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        foreach (PrinterProfile p in Printers)
        {
            if (p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            {
                return p;
            }
        }

        throw PrintException.UnknownPrinter(id);
    }

    public static MaterialProfile GetMaterial(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        string normalized = id.Trim().Replace('-', '_');
        foreach (MaterialProfile m in Materials)
        {
            if (m.Id.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            {
                return m;
            }
        }

        throw PrintException.UnknownMaterial(id);
    }

    public static HeatInsertSpec GetHeatInsert(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        foreach (HeatInsertSpec h in HeatInserts)
        {
            if (h.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            {
                return h;
            }
        }

        throw PrintException.UnknownHeatInsert(id);
    }

    public static MaterialProfile DefaultMaterialForPrinter(PrinterProfile printer) => printer.Tech switch
    {
        PrintTech.Fdm => GetMaterial("PLA"),
        PrintTech.Msla => GetMaterial("RESIN_STD"),
        PrintTech.Sls => GetMaterial("SLS_PA12"),
        _ => GetMaterial("PLA"),
    };

    public static PrintTech? ParseTech(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "fdm" => PrintTech.Fdm,
            "msla" or "sla" or "resin" => PrintTech.Msla,
            "sls" => PrintTech.Sls,
            _ => throw PrintException.InvalidUnit($"Unsupported technology filter '{raw}' (expected fdm, msla, or sls)."),
        };
    }

    public static IReadOnlyList<PrinterProfile> ListPrinters(PrintTech? tech = null)
    {
        if (tech is null)
        {
            return Printers;
        }

        var list = new List<PrinterProfile>(Printers.Length);
        foreach (PrinterProfile p in Printers)
        {
            if (p.Tech == tech.Value)
            {
                list.Add(p);
            }
        }

        return list;
    }

    public static IReadOnlyList<MaterialProfile> ListMaterials(PrintTech? tech = null)
    {
        if (tech is null)
        {
            return Materials;
        }

        var list = new List<MaterialProfile>(Materials.Length);
        foreach (MaterialProfile m in Materials)
        {
            if (m.Tech == tech.Value)
            {
                list.Add(m);
            }
        }

        return list;
    }
}
