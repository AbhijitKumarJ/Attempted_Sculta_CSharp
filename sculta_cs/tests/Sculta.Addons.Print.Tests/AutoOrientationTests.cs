using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sculta.Addons.Print;
using Sculta.Addons.Print.Dfm;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Orient;
using Sculta.Addons.Print.Profiles;
using Sculta.Addons.Print.Units;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Addons.Print.Tests;

public sealed class AutoOrientationTests
{
    private readonly PrimitiveFactory _primitives = new();

    [Fact]
    public void Tall_Box_Is_Laid_Down_For_A_Stable_Print()
    {
        PolyMesh upright = _primitives.CreateBox(10, 10, 40).Translate(new Vec3(0, 0, 20));

        OrientResult result = AutoOrientationSolver.AutoOrient(
            upright,
            PrintCatalog.GetPrinter("bambu_a1_mini"),
            PrintCatalog.GetMaterial("PLA"));

        Assert.True(result.RotatedFromInput);
        Assert.True(result.Report.Printable);
        Assert.True(result.CandidatesEvaluated >= 7);
        Assert.Equal(10.0, result.Mesh.Bounds.Size.Z, 6);
        Assert.Equal(0.0, result.Mesh.Bounds.Min.Z, 6);
        Assert.NotEqual(0, result.Best.Index);
    }

    [Fact]
    public void Flat_Box_Keeps_Its_Input_Orientation()
    {
        PolyMesh flat = _primitives.CreateBox(40, 40, 5).Translate(new Vec3(0, 0, 2.5));

        OrientResult result = AutoOrientationSolver.AutoOrient(
            flat,
            PrintCatalog.GetPrinter("bambu_a1_mini"),
            PrintCatalog.GetMaterial("PLA"));

        Assert.False(result.RotatedFromInput);
        Assert.Equal(0, result.Best.Index);
        Assert.Equal("input", result.Best.Source);
        Assert.True(result.Report.Printable);
        Assert.Equal(5.0, result.Mesh.Bounds.Size.Z, 6);
    }

    [Fact]
    public void AutoOrient_Is_Deterministic_Across_Repeated_Runs()
    {
        PolyMesh tall = _primitives.CreateBox(10, 10, 40).Translate(new Vec3(0, 0, 20));
        PrinterProfile printer = PrintCatalog.GetPrinter("bambu_a1_mini");
        MaterialProfile material = PrintCatalog.GetMaterial("PLA");

        OrientResult first = AutoOrientationSolver.AutoOrient(tall, printer, material);
        OrientResult second = AutoOrientationSolver.AutoOrient(tall, printer, material);

        Assert.Equal(first.Best.Index, second.Best.Index);
        Assert.Equal(first.Best.Source, second.Best.Source);
        Assert.Equal(first.Best.Score, second.Best.Score, 9);
        Assert.Equal(
            string.Join(";", first.Best.RotationMatrix.SelectMany(row =>
                row.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))),
            string.Join(";", second.Best.RotationMatrix.SelectMany(row =>
                row.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))));
        Assert.Equal(
            string.Join(";", first.Mesh.Vertices.Select(v => string.Create(
                CultureInfo.InvariantCulture, $"{v.X:R},{v.Y:R},{v.Z:R}"))),
            string.Join(";", second.Mesh.Vertices.Select(v => string.Create(
                CultureInfo.InvariantCulture, $"{v.X:R},{v.Y:R},{v.Z:R}"))));
    }

    [Fact]
    public void Assembly_Orientation_Applies_One_Rigid_Transform_And_Preserves_Clearance()
    {
        PolyMesh a = _primitives.CreateBox(10, 10, 10).Translate(new Vec3(-20, 0, 5));
        PolyMesh b = _primitives.CreateBox(10, 10, 10).Translate(new Vec3(20, 0, 5));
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

        MultiPartOrientResult result = AutoOrientationSolver.AutoOrientAssembly(
            geometry,
            PrintCatalog.GetPrinter("bambu_a1_mini"),
            PrintCatalog.GetMaterial("PLA"));

        Assert.Equal(2, result.OrientedGeometry.PartsMm.Count);
        Assert.True(result.Report.Printable);

        double lowest = double.PositiveInfinity;
        foreach (PolyMesh part in result.OrientedGeometry.PartsMm.Values)
        {
            Assert.True(part.Bounds.Min.Z >= -1e-6);
            lowest = Math.Min(lowest, part.Bounds.Min.Z);
        }

        Assert.Equal(0.0, lowest, 6);

        ClearanceReport clearance = new SpatialQueryService().ComputeClearance(
            result.OrientedGeometry.PartsMm["a"],
            result.OrientedGeometry.PartsMm["b"]);
        Assert.False(clearance.Intersecting);
        Assert.Equal(30.0, clearance.MinDistance, 4);
        Assert.Equal(30.0, result.Report.Stats.MinPartClearanceMm!.Value, 4);
    }

    [Fact]
    public void Empty_Mesh_Is_Rejected()
    {
        PrintException ex = Assert.Throws<PrintException>(() => AutoOrientationSolver.AutoOrient(
            PolyMesh.Empty,
            PrintCatalog.GetPrinter("bambu_a1_mini"),
            PrintCatalog.GetMaterial("PLA")));
        Assert.Equal(PrintErrorKind.InvalidMesh, ex.Kind);
    }
}
