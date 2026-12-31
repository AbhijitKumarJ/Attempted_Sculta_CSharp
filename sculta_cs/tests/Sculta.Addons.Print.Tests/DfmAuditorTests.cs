using System;
using System.Collections.Generic;
using System.Linq;
using Sculta.Addons.Print.Dfm;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Profiles;
using Sculta.Addons.Print.Units;
using Sculta.Application;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Addons.Print.Tests;

public sealed class DfmAuditorTests
{
    private readonly PrimitiveFactory _primitives = new();

    [Fact]
    public void Flat_Box_Passes_All_Nine_Checks()
    {
        PolyMesh box = _primitives.CreateBox(20, 20, 10).Translate(new Vec3(0, 0, 5));
        DfmReport report = Audit(box, "bambu_p1s", "PLA");

        Assert.True(report.Printable);
        Assert.Equal(9, report.Checks.Count);
        Assert.All(report.Checks.Values, status => Assert.Equal(DfmCheckStatus.Pass, status));
        Assert.True(report.Stats.Watertight);
        Assert.Equal(4000.0, report.Stats.VolumeMm3, 3);
        Assert.Equal(400.0, report.Stats.BedContactAreaMm2, 6);
        Assert.InRange(report.Stats.MinWallMm!.Value, 9.9, 10.5);
        Assert.Equal(box.Faces.Length, report.FaceSeverities.Length);
        Assert.Contains(FaceSeverity.BedContact, report.FaceSeverities);
    }

    [Fact]
    public void Thin_Plate_Fails_Wall_Thickness()
    {
        PolyMesh plate = _primitives.CreateBox(20, 20, 0.5).Translate(new Vec3(0, 0, 0.25));
        DfmReport report = Audit(plate, "bambu_p1s", "PLA");

        Assert.False(report.Printable);
        Assert.Equal(DfmCheckStatus.Fail, report.Checks["wall_thickness"]);
        Assert.Contains(report.Issues, i => i.Check == "wall_thickness" && i.Severity == FaceSeverity.Critical);
        Assert.True(report.Stats.MinWallMm < 0.84);
    }

    [Fact]
    public void Oversized_Part_Fails_Build_Volume()
    {
        PolyMesh big = _primitives.CreateBox(300, 20, 10).Translate(new Vec3(0, 0, 5));
        DfmReport report = Audit(big, "bambu_a1_mini", "PLA");

        Assert.False(report.Printable);
        Assert.Equal(DfmCheckStatus.Fail, report.Checks["build_volume"]);
        Assert.Contains(report.Issues, i => i.Check == "build_volume" && i.Severity == FaceSeverity.Critical);
    }

    [Fact]
    public void Exclusion_Zone_Intrusion_Fails_Build_Volume()
    {
        // P1S has an 18x28 mm front-left filament-cutter exclusion zone.
        PolyMesh part = _primitives.CreateBox(20, 20, 10).Translate(new Vec3(10, 10, 5));
        DfmReport report = Audit(
            part,
            "bambu_p1s",
            "PLA",
            DfmOptions.Default with { PlateCenterXy = false });

        Assert.False(report.Printable);
        Assert.Equal(DfmCheckStatus.Fail, report.Checks["build_volume"]);
        Assert.Contains(report.Issues, i => i.Check == "build_volume" && i.Message.Contains("exclusion zone", StringComparison.Ordinal));
    }

    [Fact]
    public void Elevated_Shell_Fails_Floating_Islands_Without_Breaking_Bed_Adhesion()
    {
        PolyMesh bed = _primitives.CreateBox(20, 20, 10).Translate(new Vec3(0, 0, 5));
        PolyMesh floating = _primitives.CreateBox(10, 10, 10).Translate(new Vec3(0, 0, 25));
        var parts = new SortedDictionary<string, PolyMesh>(StringComparer.Ordinal)
        {
            ["bed"] = bed,
            ["floating"] = floating,
        };

        DfmReport report = Audit(PrintInputLoader.MergeParts(parts), "bambu_p1s", "PLA");

        Assert.False(report.Printable);
        Assert.Equal(DfmCheckStatus.Fail, report.Checks["floating_islands"]);
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["bed_adhesion"]);
        Assert.True(report.Stats.FloatingIslandCount >= 1);
    }

    [Fact]
    public void Cantilever_Shelf_Fails_Bridges_Check()
    {
        PolyMesh wall = _primitives.CreateBox(2, 10, 22).Translate(new Vec3(-10, 0, 11));
        PolyMesh shelf = _primitives.CreateBox(20, 10, 2).Translate(new Vec3(0, 0, 21));
        PolyMesh table = KernelServices.CreateDefault().Boolean.Apply(wall, shelf, BoolOp.Union);

        DfmReport report = Audit(table, "bambu_a1_mini", "PLA");

        Assert.False(report.Printable);
        Assert.Equal(DfmCheckStatus.Fail, report.Checks["bridges"]);
        Assert.True(report.Stats.UnsupportedCeilingCount >= 1);
    }

    [Fact]
    public void Assembly_Clearance_Distinguishes_Pass_Warn_And_Collision()
    {
        PolyMesh a = _primitives.CreateBox(10, 10, 10).Translate(new Vec3(0, 0, 5));

        DfmReport pass = AuditAssembly(a, a.Translate(new Vec3(10.5, 0, 0)));
        Assert.Equal(DfmCheckStatus.Pass, pass.Checks["clearance"]);
        Assert.Equal(0.5, pass.Stats.MinPartClearanceMm!.Value, 3);

        DfmReport warn = AuditAssembly(a, a.Translate(new Vec3(10.1, 0, 0)));
        Assert.Equal(DfmCheckStatus.Warn, warn.Checks["clearance"]);

        DfmReport collision = AuditAssembly(a, a.Translate(new Vec3(9.9, 0, 0)));
        Assert.Equal(DfmCheckStatus.Fail, collision.Checks["clearance"]);
        Assert.Contains(collision.Issues, i => i.Check == "clearance" && i.Severity == FaceSeverity.Critical);
    }

    [Fact]
    public void Sls_Powder_Bed_Skips_Support_And_Overhang_Checks()
    {
        PolyMesh floating = _primitives.CreateBox(20, 20, 10).Translate(new Vec3(0, 0, 30));
        DfmReport report = Audit(floating, "formlabs_fuse_1p", "SLS_PA12");

        Assert.Equal(DfmCheckStatus.Pass, report.Checks["overhangs"]);
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["bridges"]);
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["floating_islands"]);
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["bed_adhesion"]);
        Assert.True(report.Printable);
    }

    [Fact]
    public void Material_Compatibility_Warns_For_Open_Frame_And_Missing_Hardened_Nozzle()
    {
        PolyMesh box = _primitives.CreateBox(20, 20, 10).Translate(new Vec3(0, 0, 5));

        DfmReport abs = Audit(box, "voron_24_300", "ABS");
        Assert.Equal(DfmCheckStatus.Pass, abs.Checks["cavities_and_ams"]);

        DfmReport cf = Audit(box, "bambu_a1", "PA_CF");
        Assert.Equal(DfmCheckStatus.Warn, cf.Checks["cavities_and_ams"]);
        Assert.Contains(cf.Issues, i => i.Check == "cavities_and_ams" && i.Message.Contains("hardened", StringComparison.Ordinal));

        DfmReport openAbs = Audit(box, "bambu_a1", "ABS");
        Assert.Equal(DfmCheckStatus.Warn, openAbs.Checks["cavities_and_ams"]);
        Assert.Contains(openAbs.Issues, i => i.Check == "cavities_and_ams" && i.Message.Contains("enclosed", StringComparison.Ordinal));
    }

    [Fact]
    public void Audit_Is_Byte_Deterministic_Across_Repeated_Runs()
    {
        PolyMesh box = _primitives.CreateBox(20, 20, 10).Translate(new Vec3(0, 0, 5));

        DfmReport first = Audit(box, "bambu_p1s", "PLA");
        DfmReport second = Audit(box, "bambu_p1s", "PLA");

        Assert.Equal(
            string.Join("|", first.Checks.Select(kv => $"{kv.Key}:{kv.Value}")),
            string.Join("|", second.Checks.Select(kv => $"{kv.Key}:{kv.Value}")));
        Assert.Equal(string.Join(",", first.FaceSeverities), string.Join(",", second.FaceSeverities));
        Assert.Equal(
            string.Join("|", first.Issues.Select(i => i.Message)),
            string.Join("|", second.Issues.Select(i => i.Message)));
    }

    private static DfmReport Audit(
        PolyMesh mesh,
        string printerId,
        string materialId,
        DfmOptions? options = null) =>
        DfmAuditor.AuditMesh(
            mesh,
            PrintCatalog.GetPrinter(printerId),
            PrintCatalog.GetMaterial(materialId),
            options);

    private static DfmReport AuditAssembly(PolyMesh a, PolyMesh b)
    {
        var parts = new SortedDictionary<string, PolyMesh>(StringComparer.Ordinal)
        {
            ["a"] = a,
            ["b"] = b,
        };
        PolyMesh merged = PrintInputLoader.MergeParts(parts);
        var geometry = new LoadedGeometry(
            "assembly",
            IsFormaSource: false,
            new UnitScale(UnitMode.Millimeters, "mm", 1.0, null),
            parts,
            merged);

        return DfmAuditor.Audit(
            geometry,
            PrintCatalog.GetPrinter("bambu_p1s"),
            PrintCatalog.GetMaterial("PLA"));
    }
}
