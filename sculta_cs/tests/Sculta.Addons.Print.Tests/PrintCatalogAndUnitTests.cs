using System;
using System.Globalization;
using Sculta.Addons.Print;
using Sculta.Addons.Print.Profiles;
using Sculta.Addons.Print.Units;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.Addons.Print.Tests;

public sealed class PrintCatalogAndUnitTests
{
    [Fact]
    public void Catalog_Contains_All_Brief_Profiles()
    {
        Assert.Equal(18, PrintCatalog.Printers.Length);
        Assert.Equal(9, PrintCatalog.Materials.Length);
        Assert.Equal(6, PrintCatalog.HeatInserts.Length);
        Assert.Equal(14, PrintCatalog.ListPrinters(PrintTech.Fdm).Count);
        Assert.Equal(3, PrintCatalog.ListPrinters(PrintTech.Msla).Count);
        Assert.Single(PrintCatalog.ListPrinters(PrintTech.Sls));
        Assert.Equal(6, PrintCatalog.ListMaterials(PrintTech.Fdm).Count);
        Assert.Equal(2, PrintCatalog.ListMaterials(PrintTech.Msla).Count);
        Assert.Single(PrintCatalog.ListMaterials(PrintTech.Sls));
    }

    [Fact]
    public void Catalog_Lookups_Are_Case_Insensitive_And_Normalized()
    {
        PrinterProfile printer = PrintCatalog.GetPrinter("BAMBU_P1S");
        Assert.Equal("bambu_p1s", printer.Id);
        Assert.Equal(256.0, printer.BuildXMm);
        Assert.True(printer.Enclosed);
        Assert.False(printer.ExclusionZones.IsDefaultOrEmpty);

        MaterialProfile material = PrintCatalog.GetMaterial("pa-cf");
        Assert.Equal("PA_CF", material.Id);
        Assert.True(material.RequiresHardenedNozzle);

        HeatInsertSpec insert = PrintCatalog.GetHeatInsert("m3_voron");
        Assert.Equal(5.0, insert.InsertOdMm);
        Assert.Equal(4.0, insert.PilotHoleDiameterMm);
    }

    [Fact]
    public void Catalog_Defaults_Match_Printer_Technology()
    {
        Assert.Equal("PLA", PrintCatalog.DefaultMaterialForPrinter(PrintCatalog.GetPrinter("voron_24_300")).Id);
        Assert.Equal("RESIN_STD", PrintCatalog.DefaultMaterialForPrinter(PrintCatalog.GetPrinter("elegoo_mars_5_ultra")).Id);
        Assert.Equal("SLS_PA12", PrintCatalog.DefaultMaterialForPrinter(PrintCatalog.GetPrinter("formlabs_fuse_1p")).Id);
        Assert.Equal(PrintTech.Sls, PrintCatalog.ParseTech("SLS"));
        Assert.Null(PrintCatalog.ParseTech(" "));
    }

    [Fact]
    public void Catalog_Unknown_Ids_Throw_Typed_Errors()
    {
        PrintException p = Assert.Throws<PrintException>(() => PrintCatalog.GetPrinter("nope"));
        Assert.Equal(PrintErrorKind.UnknownPrinter, p.Kind);

        PrintException m = Assert.Throws<PrintException>(() => PrintCatalog.GetMaterial("nope"));
        Assert.Equal(PrintErrorKind.UnknownMaterial, m.Kind);

        PrintException i = Assert.Throws<PrintException>(() => PrintCatalog.GetHeatInsert("nope"));
        Assert.Equal(PrintErrorKind.UnknownHeatInsert, i.Kind);

        PrintException t = Assert.Throws<PrintException>(() => PrintCatalog.ParseTech("fdm-ish"));
        Assert.Equal(PrintErrorKind.InvalidUnit, t.Kind);
    }

    [Fact]
    public void UnitMode_Parses_Explicit_And_Auto_Spellings()
    {
        Assert.Equal(UnitMode.Auto, PrintUnitBridge.ParseUnitMode(null));
        Assert.Equal(UnitMode.Auto, PrintUnitBridge.ParseUnitMode(" AUTO "));
        Assert.Equal(UnitMode.Meters, PrintUnitBridge.ParseUnitMode("m"));
        Assert.Equal(UnitMode.Meters, PrintUnitBridge.ParseUnitMode("metres"));
        Assert.Equal(UnitMode.Millimeters, PrintUnitBridge.ParseUnitMode("MM"));
        Assert.Equal(UnitMode.Millimeters, PrintUnitBridge.ParseUnitMode("millimetres"));

        PrintException ex = Assert.Throws<PrintException>(() => PrintUnitBridge.ParseUnitMode("inches"));
        Assert.Equal(PrintErrorKind.InvalidUnit, ex.Kind);
    }

    [Fact]
    public void Auto_Unit_Respects_Declared_Forma_Units()
    {
        Aabb bounds = Bounds(0.02);
        UnitScale mm = PrintUnitBridge.ResolveScale(
            bounds, UnitMode.Auto, isFormaSource: true, declaredSceneUnit: LengthUnit.Millimeter);
        Assert.Equal(1.0, mm.ScaleToMm);
        Assert.Equal("mm", mm.SourceUnitLabel);
        Assert.Null(mm.Warning);

        UnitScale meters = PrintUnitBridge.ResolveScale(
            bounds, UnitMode.Auto, isFormaSource: true, declaredSceneUnit: LengthUnit.Meter);
        Assert.Equal(1000.0, meters.ScaleToMm);
        Assert.Null(meters.Warning);
    }

    [Fact]
    public void Auto_Unit_Infers_External_Mesh_Scale_From_Magnitude()
    {
        UnitScale millimeters = PrintUnitBridge.ResolveScale(
            Bounds(10.0), UnitMode.Auto, isFormaSource: false);
        Assert.Equal(1.0, millimeters.ScaleToMm);

        UnitScale meters = PrintUnitBridge.ResolveScale(
            Bounds(0.01), UnitMode.Auto, isFormaSource: false);
        Assert.Equal(1000.0, meters.ScaleToMm);
        Assert.NotNull(meters.Warning);
    }

    [Fact]
    public void Explicit_Units_Always_Win()
    {
        Assert.Equal(1000.0, PrintUnitBridge.ResolveScale(
            Bounds(0.02), UnitMode.Meters, isFormaSource: false).ScaleToMm);
        Assert.Equal(1.0, PrintUnitBridge.ResolveScale(
            Bounds(0.02), UnitMode.Millimeters, isFormaSource: true).ScaleToMm);
    }

    [Fact]
    public void ScaleMeshToMm_Rejects_Invalid_Factors_And_Is_Exact_For_Millimeters()
    {
        PolyMesh mesh = Box(10, 10, 10);

        Assert.Same(mesh, PrintUnitBridge.ScaleMeshToMm(mesh, 1.0));

        PolyMesh scaled = PrintUnitBridge.ScaleMeshToMm(mesh, 1000.0);
        Assert.Equal(10_000.0, scaled.Bounds.Size.X, 6);

        PrintException negative = Assert.Throws<PrintException>(
            () => PrintUnitBridge.ScaleMeshToMm(mesh, -1.0));
        Assert.Equal(PrintErrorKind.InvalidUnit, negative.Kind);

        PrintException zero = Assert.Throws<PrintException>(
            () => PrintUnitBridge.ScaleMeshToMm(mesh, 0.0));
        Assert.Equal(PrintErrorKind.InvalidUnit, zero.Kind);
    }

    [Fact]
    public void Empty_Bounds_Are_Rejected_Deterministically()
    {
        PrintException ex = Assert.Throws<PrintException>(
            () => PrintUnitBridge.ValidateBoundsFinite(Aabb.Empty));
        Assert.Equal(PrintErrorKind.InvalidMesh, ex.Kind);
    }

    private static Aabb Bounds(double extent)
    {
        var half = new Vec3(extent * 0.5, extent * 0.5, extent * 0.5);
        return new Aabb(-half, half);
    }

    private static PolyMesh Box(double sx, double sy, double sz) =>
        new Sculta.Kernel.Primitives.PrimitiveFactory().CreateBox(sx, sy, sz);
}
