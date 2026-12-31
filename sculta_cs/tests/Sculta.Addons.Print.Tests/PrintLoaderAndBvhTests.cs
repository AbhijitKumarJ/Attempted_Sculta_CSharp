using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Sculta.Addons.Print;
using Sculta.Addons.Print.Geometry;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Units;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Addons.Print.Tests;

public sealed class PrintLoaderAndBvhTests
{
    private readonly PrimitiveFactory _primitives = new();

    [Fact]
    public void LoadFormaScript_Honors_Declared_Millimeter_Units()
    {
        const string script = """
        units("mm")
        plate = box(20, 20, 10, z0=0)
        """;

        LoadedGeometry loaded = PrintInputLoader.LoadFormaScript(script, "inline.sculta", UnitMode.Auto);

        Assert.True(loaded.IsFormaSource);
        Assert.False(loaded.IsMultiPart);
        Assert.Equal(1.0, loaded.UnitScale.ScaleToMm);
        Assert.Equal("mm", loaded.UnitScale.SourceUnitLabel);
        Assert.Single(loaded.PartsMm);
        Assert.Equal(20.0, loaded.PartsMm["plate"].Bounds.Size.X, 6);
        Assert.Equal(10.0, loaded.PartsMm["plate"].Bounds.Size.Z, 6);
        Assert.Equal(20.0, loaded.MergedMm.Bounds.Size.X, 6);
    }

    [Fact]
    public void LoadFormaScript_Defaults_To_Meters_And_Scales_To_Mm()
    {
        const string script = "plate = box(0.02, 0.02, 0.01, z0=0)";

        LoadedGeometry loaded = PrintInputLoader.LoadFormaScript(script, "inline.sculta", UnitMode.Auto);

        Assert.Equal(1000.0, loaded.UnitScale.ScaleToMm);
        Assert.Null(loaded.UnitScale.Warning);
        Assert.Equal(20.0, loaded.MergedMm.Bounds.Size.X, 6);
        Assert.Equal(10.0, loaded.MergedMm.Bounds.Size.Z, 6);
    }

    [Fact]
    public void Explicit_Millimeter_Mode_Overrides_Forma_Declared_Meters()
    {
        const string script = "plate = box(0.02, 0.02, 0.01, z0=0)";

        LoadedGeometry loaded = PrintInputLoader.LoadFormaScript(
            script, "inline.sculta", UnitMode.Millimeters);

        Assert.Equal(1.0, loaded.UnitScale.ScaleToMm);
        Assert.Equal(0.02, loaded.MergedMm.Bounds.Size.X, 9);
    }

    [Fact]
    public void Multi_Part_Scripts_Merge_In_Sorted_Name_Order()
    {
        const string script = """
        units("mm")
        zeta = box(10, 10, 10, z0=0)
        alpha = box(10, 10, 10, z0=0) | move(20, 0, 0)
        """;

        LoadedGeometry loaded = PrintInputLoader.LoadFormaScript(script, "inline.sculta", UnitMode.Auto);

        Assert.True(loaded.IsMultiPart);
        Assert.Equal(2, loaded.PartsMm.Count);
        Assert.Equal("alpha,zeta", string.Join(",", loaded.PartsMm.Keys));
        Assert.Equal(30.0, loaded.MergedMm.Bounds.Size.X, 6);
        Assert.Equal(16, loaded.MergedMm.Vertices.Length);
        Assert.Equal(12, loaded.MergedMm.Faces.Length);
        Assert.Single(loaded.MergedMm.Materials);
        foreach (Face face in loaded.MergedMm.Faces)
        {
            Assert.Equal((ushort)0, face.MaterialId);
        }
    }

    [Fact]
    public void LoadExternalMesh_Infers_Millimeters_From_Magnitude()
    {
        byte[] obj = Encoding.UTF8.GetBytes(CubeObj(10.0));

        LoadedGeometry loaded = PrintInputLoader.LoadExternalMeshBytes(
            obj, ".obj", "cube.obj", UnitMode.Auto);

        Assert.False(loaded.IsFormaSource);
        Assert.Equal(1.0, loaded.UnitScale.ScaleToMm);
        Assert.Null(loaded.UnitScale.Warning);
        Assert.Equal(10.0, loaded.MergedMm.Bounds.Size.X, 6);
        Assert.Single(loaded.PartsMm);
        Assert.Equal("cube", loaded.PartsMm.Keys.First());
    }

    [Fact]
    public void LoadExternalMesh_Infers_Meters_For_Tiny_Meshes_And_Scales_Up()
    {
        byte[] obj = Encoding.UTF8.GetBytes(CubeObj(0.01));

        LoadedGeometry loaded = PrintInputLoader.LoadExternalMeshBytes(
            obj, "obj", "tiny.obj", UnitMode.Auto);

        Assert.Equal(1000.0, loaded.UnitScale.ScaleToMm);
        Assert.NotNull(loaded.UnitScale.Warning);
        Assert.Equal(10.0, loaded.MergedMm.Bounds.Size.X, 6);
    }

    [Fact]
    public void Missing_And_Empty_Inputs_Throw_Typed_Errors()
    {
        string missing = Path.Combine(Path.GetTempPath(), "sculta-print-missing-6b1.stl");
        PrintException io = Assert.Throws<PrintException>(
            () => PrintInputLoader.LoadFromPath(missing, UnitMode.Auto));
        Assert.Equal(PrintErrorKind.Io, io.Kind);

        PrintException empty = Assert.Throws<PrintException>(
            () => PrintInputLoader.LoadExternalMeshBytes(
                ReadOnlySpan<byte>.Empty, ".obj", "empty.obj", UnitMode.Auto));
        Assert.Equal(PrintErrorKind.InvalidMesh, empty.Kind);
    }

    [Fact]
    public void MergeParts_Deduplicates_Default_Materials()
    {
        var parts = new SortedDictionary<string, PolyMesh>(StringComparer.Ordinal)
        {
            ["a"] = _primitives.CreateBox(10, 10, 10),
            ["b"] = _primitives.CreateBox(10, 10, 10).Translate(new Vec3(20, 0, 0)),
        };

        PolyMesh merged = PrintInputLoader.MergeParts(parts);

        Assert.Equal(16, merged.Vertices.Length);
        Assert.Equal(12, merged.Faces.Length);
        Assert.Single(merged.Materials);
        Assert.Equal(30.0, merged.Bounds.Size.X, 6);
    }

    [Fact]
    public void TriBvh_Raycast_Returns_Nearest_Hit_And_Can_Skip_Faces()
    {
        PolyMesh box = _primitives.CreateBox(10, 10, 10);
        TriBvh bvh = TriBvh.Build(box);

        Assert.Equal(12, bvh.TriangleCount);

        bool found = bvh.TryRaycastClosest(
            new Vec3(0, 0, 20), new Vec3(0, 0, -1), 0.0, 100.0, -1, out RayHit hit);
        Assert.True(found);
        Assert.Equal(15.0, hit.Distance, 9);
        Assert.Equal(5.0, hit.Point.Z, 9);

        // Face 0 is the +Z box cap; skipping it lets the ray reach the bottom cap.
        bool through = bvh.TryRaycastClosest(
            new Vec3(0, 0, 20), new Vec3(0, 0, -1), 0.0, 100.0, 0, out RayHit skipped);
        Assert.True(through);
        Assert.Equal(25.0, skipped.Distance, 9);
    }

    [Fact]
    public void TriBvh_ClosestDistance_Is_Analytic_For_A_Box()
    {
        PolyMesh box = _primitives.CreateBox(10, 10, 10);
        TriBvh bvh = TriBvh.Build(box);

        Assert.Equal(5.0, bvh.ClosestDistance(Vec3.Zero), 9);
        Assert.Equal(25.0, bvh.ClosestDistance(new Vec3(0, 0, 30), maxSearchDist: 100.0), 9);
        Assert.Equal(double.PositiveInfinity, bvh.ClosestDistance(new Vec3(0, 0, 30), maxSearchDist: 5.0));
    }

    private static string CubeObj(double size)
    {
        double h = size * 0.5;
        var sb = new StringBuilder();
        sb.AppendLine("o cube");
        sb.AppendLine(FormattableString.Invariant($"v {-h} {-h} {-h}"));
        sb.AppendLine(FormattableString.Invariant($"v {h} {-h} {-h}"));
        sb.AppendLine(FormattableString.Invariant($"v {h} {h} {-h}"));
        sb.AppendLine(FormattableString.Invariant($"v {-h} {h} {-h}"));
        sb.AppendLine(FormattableString.Invariant($"v {-h} {-h} {h}"));
        sb.AppendLine(FormattableString.Invariant($"v {h} {-h} {h}"));
        sb.AppendLine(FormattableString.Invariant($"v {h} {h} {h}"));
        sb.AppendLine(FormattableString.Invariant($"v {-h} {h} {h}"));
        sb.AppendLine("f 1 4 3");
        sb.AppendLine("f 1 3 2");
        sb.AppendLine("f 5 6 7");
        sb.AppendLine("f 5 7 8");
        sb.AppendLine("f 1 2 6");
        sb.AppendLine("f 1 6 5");
        sb.AppendLine("f 4 8 7");
        sb.AppendLine("f 4 7 3");
        sb.AppendLine("f 1 5 8");
        sb.AppendLine("f 1 8 4");
        sb.AppendLine("f 2 3 7");
        sb.AppendLine("f 2 7 6");
        return sb.ToString();
    }
}
