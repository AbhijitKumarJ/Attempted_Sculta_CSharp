using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Text;
using Sculta.Addons.Print;
using Sculta.Addons.Print.Dfm;
using Sculta.Addons.Print.Export;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Orient;
using Sculta.Addons.Print.Profiles;
using Sculta.Addons.Print.Rendering;
using Sculta.Addons.Print.Units;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Addons.Print.Tests;

public sealed class PrintPipelineTests
{
    [Fact]
    public void Hardware_Catalog_Contains_Exact_18_Printers_9_Materials_6_HeatInserts()
    {
        Assert.Equal(18, PrintCatalog.Printers.Length);
        Assert.Equal(9, PrintCatalog.Materials.Length);
        Assert.Equal(6, PrintCatalog.HeatInserts.Length);

        PrinterProfile p1s = PrintCatalog.GetPrinter("bambu_p1s");
        Assert.Equal(PrintTech.Fdm, p1s.Tech);
        Assert.Single(p1s.ExclusionZones);

        PrinterProfile fuse = PrintCatalog.GetPrinter("formlabs_fuse_1p");
        Assert.Equal(PrintTech.Sls, fuse.Tech);

        HeatInsertSpec m3Voron = PrintCatalog.GetHeatInsert("M3_voron");
        Assert.Equal(4.0, m3Voron.PilotHoleDiameterMm);
        Assert.Equal(5.0, m3Voron.BlindDepthMm);
        Assert.Equal(8.5, m3Voron.MinBossOdMm);
    }

    [Fact]
    public void Clean_Functional_Bracket_Passes_All_9_Dfm_Checks_And_Renders_Heatmap()
    {
        const string script = """
            bracket = box(0.060, 0.040, 0.012, z0=0)
              | bevel(vertical, 0.004, segs=2)
              | cut(cyl(0.005, 0.030, segs=20))
            """;

        LoadedGeometry geom = PrintInputLoader.LoadFormaScript(script, "bracket.sculta", UnitMode.Auto);
        Assert.Equal(1000.0, geom.UnitScale.ScaleToMm);

        PrinterProfile p1s = PrintCatalog.GetPrinter("bambu_p1s");
        MaterialProfile pla = PrintCatalog.GetMaterial("PLA");
        DfmReport report = DfmAuditor.Audit(geom, p1s, pla);

        Assert.True(report.Printable, string.Join("; ", report.Issues));
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["watertight"]);
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["build_volume"]);
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["wall_thickness"]);
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["overhangs"]);
        Assert.Equal(DfmCheckStatus.Pass, report.Checks["bed_adhesion"]);
        Assert.True(report.Stats.BedContactAreaMm2 > 1_000.0);

        byte[] png = HeatmapRenderer.RenderGeometryHeatmapPng(geom, report, size: 256);
        AssertValidPng(png);

        // Determinism: identical geometry + report yields byte-identical PNG.
        byte[] png2 = HeatmapRenderer.RenderGeometryHeatmapPng(geom, report, size: 256);
        Assert.True(png.AsSpan().SequenceEqual(png2));
    }

    [Fact]
    public void Thin_Wall_And_P1S_Cutter_Zone_And_MultiPart_Collision_Are_Caught()
    {
        PrinterProfile p1s = PrintCatalog.GetPrinter("bambu_p1s");
        MaterialProfile pla = PrintCatalog.GetMaterial("PLA");

        // 1. Thin 0.35 mm wall (< 0.84 mm FDM floor)
        LoadedGeometry thin = PrintInputLoader.LoadFormaScript(
            "sheet = box(0.040, 0.040, 0.00035, z0=0)",
            "thin.sculta",
            UnitMode.Auto);
        DfmReport thinReport = DfmAuditor.Audit(thin, p1s, pla);
        Assert.False(thinReport.Printable);
        Assert.Equal(DfmCheckStatus.Fail, thinReport.Checks["wall_thickness"]);

        // 2. Bambu P1S front-left cutter exclusion zone intrusion (254x254 mm footprint centered on 256x256 bed)
        LoadedGeometry cutter = PrintInputLoader.LoadFormaScript(
            "plate = box(0.254, 0.254, 0.006, z0=0)",
            "p1s_cutter.sculta",
            UnitMode.Auto);
        DfmReport cutterReport = DfmAuditor.Audit(cutter, p1s, pla);
        Assert.False(cutterReport.Printable);
        Assert.Equal(DfmCheckStatus.Fail, cutterReport.Checks["build_volume"]);

        // 3. Multi-part volumetric collision vs. clean clearance
        LoadedGeometry colliding = PrintInputLoader.LoadFormaScript("""
            a = box(0.020, 0.020, 0.020, z0=0)
            b = box(0.020, 0.020, 0.020, z0=0) | move(0.010, 0, 0)
            """, "collide.sculta", UnitMode.Auto);
        DfmReport colReport = DfmAuditor.Audit(colliding, p1s, pla);
        Assert.Equal(DfmCheckStatus.Fail, colReport.Checks["clearance"]);

        // 4. SLS powder-bed self-support exempts overhangs & floating islands
        PrinterProfile fuse = PrintCatalog.GetPrinter("formlabs_fuse_1p");
        MaterialProfile pa12 = PrintCatalog.GetMaterial("SLS_PA12");
        LoadedGeometry slsPart = PrintInputLoader.LoadFormaScript(
            "t = box(0.012, 0.012, 0.030, z0=0) | union(box(0.050, 0.012, 0.008, z0=0.030))",
            "sls.sculta",
            UnitMode.Auto);
        DfmReport slsReport = DfmAuditor.Audit(slsPart, fuse, pa12);
        Assert.Equal(DfmCheckStatus.Pass, slsReport.Checks["overhangs"]);
        Assert.Equal(DfmCheckStatus.Pass, slsReport.Checks["floating_islands"]);
    }

    [Fact]
    public void AutoOrient_Flips_UpsideDown_T_Into_Printable_Bed_Aligned_Solid()
    {
        const string upsideDownT = """
            part = box(0.014, 0.014, 0.036, z0=0)
              | union(box(0.060, 0.014, 0.010, z0=0.036))
            """;

        LoadedGeometry geom = PrintInputLoader.LoadFormaScript(upsideDownT, "upside_down_t.sculta", UnitMode.Auto);
        PrinterProfile p1s = PrintCatalog.GetPrinter("bambu_p1s");
        MaterialProfile pla = PrintCatalog.GetMaterial("PLA");

        DfmReport before = DfmAuditor.Audit(geom, p1s, pla);
        Assert.False(before.Printable);

        MultiPartOrientResult oriented = AutoOrientationSolver.AutoOrientAssembly(geom, p1s, pla);
        Assert.True(oriented.RotatedFromInput);
        Assert.True(oriented.Report.Printable, string.Join("; ", oriented.Report.Issues));
        Assert.InRange(oriented.OrientedGeometry.MergedMm.Bounds.Min.Z, -1e-4, 1e-4);
        Assert.True(oriented.Report.Stats.BedContactAreaMm2 > before.Stats.BedContactAreaMm2 * 2.0);
    }

    [Fact]
    public void PureCSharp_Deflate_MultiColor_3mf_And_Mm_Step_Are_SpecCompliant_And_Deterministic()
    {
        const string multiColor = """
            body = box(0.050, 0.030, 0.010, z0=0) | mat("pla_blue", color=(0.15, 0.42, 0.88))
            boss = cyl(0.008, 0.008, segs=20, z0=0.010) | mat("pla_orange", color=(0.95, 0.40, 0.12))
            """;

        LoadedGeometry geom = PrintInputLoader.LoadFormaScript(multiColor, "ams_part.sculta", UnitMode.Auto);
        PrinterProfile p1s = PrintCatalog.GetPrinter("bambu_p1s");
        MaterialProfile pla = PrintCatalog.GetMaterial("PLA");

        var opts = new Export3mfOptions(
            Printer: p1s,
            Material: pla,
            ModifierPartNames: ImmutableHashSet.Create("boss"),
            IncludeThumbnail: true,
            ThumbnailSize: 256);

        byte[] threeMf1 = PrintExporter.Export3mfBytes(geom, opts);
        byte[] threeMf2 = PrintExporter.Export3mfBytes(geom, opts);
        Assert.True(threeMf1.AsSpan().SequenceEqual(threeMf2), "Pure-C# Deflate .3mf must be 100% byte-identical.");

        // Verify pure-C# RFC-1951 Deflate (method=8) via standard .NET ZipArchive decompression.
        using var ms = new MemoryStream(threeMf1);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);

        var entryNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            entryNames.Add(entry.FullName);
        }

        string[] expectedEntries =
        [
            "[Content_Types].xml",
            "_rels/.rels",
            "3D/3dmodel.model",
            "Metadata/model_settings.config",
            "Metadata/project_settings.config",
            "Metadata/plate_1.json",
            "Metadata/Slic3r_PE_model.config",
            "Metadata/plate_1.png",
        ];

        Assert.Equal(8, zip.Entries.Count);
        foreach (string expected in expectedEntries)
        {
            Assert.Contains(expected, entryNames);
        }

        // Confirm 3D/3dmodel.model is truly Deflate-compressed (compressed < uncompressed) and declares millimeter + colors.
        ZipArchiveEntry modelEntry = zip.GetEntry("3D/3dmodel.model")!;
        Assert.True(modelEntry.CompressedLength < modelEntry.Length, "3D/3dmodel.model must be Deflate-compressed.");

        using (var sr = new StreamReader(modelEntry.Open(), Encoding.UTF8))
        {
            string xml = sr.ReadToEnd();
            Assert.Contains("unit=\"millimeter\"", xml);
            Assert.Contains("<basematerials id=\"1\">", xml);
            Assert.Contains("<m:colorgroup id=\"2\">", xml);
        }

        // Confirm modifier_part tagging in Bambu model_settings.config.
        using (var sr = new StreamReader(zip.GetEntry("Metadata/model_settings.config")!.Open(), Encoding.UTF8))
        {
            string cfg = sr.ReadToEnd();
            Assert.Contains("subtype=\"modifier_part\"", cfg);
        }

        // Confirm thumbnail PNG header.
        using (var thumbStream = new MemoryStream())
        {
            zip.GetEntry("Metadata/plate_1.png")!.Open().CopyTo(thumbStream);
            AssertValidPng(thumbStream.ToArray());
        }

        // Confirm mm-scaled AP214 STEP export.
        byte[] stepBytes = PrintExporter.ExportStepMmBytes(geom);
        string stepText = Encoding.UTF8.GetString(stepBytes);
        Assert.Contains("ISO-10303-21;", stepText);
        Assert.Contains("AUTOMOTIVE_DESIGN", stepText);
        Assert.Contains("SI_UNIT(.MILLI.,.METRE.)", stepText);
    }

    [Fact]
    public void Heatmap_Palette_Maps_Five_Severities_And_Rejects_Invalid_Input()
    {
        LoadedGeometry geom = PrintInputLoader.LoadFormaScript(
            "bracket = box(0.040, 0.030, 0.010, z0=0)",
            "palette.sculta",
            UnitMode.Auto);
        PrinterProfile p1s = PrintCatalog.GetPrinter("bambu_p1s");
        MaterialProfile pla = PrintCatalog.GetMaterial("PLA");
        DfmReport report = DfmAuditor.Audit(geom, p1s, pla);

        PolyMesh heatmapMesh = HeatmapRenderer.BuildHeatmapMesh(geom.MergedMm, report.FaceSeverities);
        Assert.Equal(5, heatmapMesh.Materials.Length);
        Assert.Equal(geom.MergedMm.Faces.Length, heatmapMesh.Faces.Length);

        for (int fi = 0; fi < heatmapMesh.Faces.Length; fi++)
        {
            Assert.Equal((ushort)report.FaceSeverities[fi], heatmapMesh.Faces[fi].MaterialId);
        }

        ImmutableArray<FaceSeverity> truncated = report.FaceSeverities.RemoveAt(report.FaceSeverities.Length - 1);
        PrintException mismatch = Assert.Throws<PrintException>(
            () => HeatmapRenderer.RenderHeatmapPng(geom.MergedMm, truncated));
        Assert.Equal(PrintErrorKind.Render, mismatch.Kind);

        PrintException badSize = Assert.Throws<PrintException>(
            () => HeatmapRenderer.RenderHeatmapPng(geom.MergedMm, report.FaceSeverities, size: 0));
        Assert.Equal(PrintErrorKind.Render, badSize.Kind);
    }

    [Fact]
    public void ExportByExtension_Produces_All_Millimeter_Formats_And_Rejects_Unknown()
    {
        LoadedGeometry geom = PrintInputLoader.LoadFormaScript(
            "part = box(0.020, 0.015, 0.008, z0=0)",
            "formats.sculta",
            UnitMode.Auto);
        var opts = new Export3mfOptions(
            PrintCatalog.GetPrinter("bambu_p1s"),
            PrintCatalog.GetMaterial("PLA"),
            IncludeThumbnail: false);

        byte[] step = PrintExporter.ExportByExtension(geom, "step", opts);
        Assert.Contains("SI_UNIT(.MILLI.,.METRE.)", Encoding.UTF8.GetString(step));

        byte[] stl = PrintExporter.ExportByExtension(geom, ".stl", opts);
        Assert.True(stl.Length > 84);

        byte[] obj = PrintExporter.ExportByExtension(geom, ".obj", opts);
        Assert.Contains("v ", Encoding.UTF8.GetString(obj));

        byte[] glb = PrintExporter.ExportByExtension(geom, ".glb", opts);
        Assert.True(glb.Length > 20);
        Assert.Equal("glTF", Encoding.ASCII.GetString(glb, 0, 4));

        byte[] threeMf = PrintExporter.ExportByExtension(geom, ".3mf", opts);
        Assert.True(threeMf.Length > 1_000);

        PrintException unsupported = Assert.Throws<PrintException>(
            () => PrintExporter.ExportByExtension(geom, ".xyz", opts));
        Assert.Equal(PrintErrorKind.Export, unsupported.Kind);
    }

    private static void AssertValidPng(byte[] png)
    {
        Assert.True(png.Length > 64);
        ReadOnlySpan<byte> sig = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.True(png.AsSpan(0, 8).SequenceEqual(sig), "Invalid PNG signature.");
        uint width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        Assert.True(width >= 128 && height >= 128);
    }
}
