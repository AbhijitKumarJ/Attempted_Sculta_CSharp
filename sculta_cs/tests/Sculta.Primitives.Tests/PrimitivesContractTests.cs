using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Serialization;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.Primitives.Tests;

public sealed class PrimitivesContractTests
{
    [Fact]
    public void EdgeKey_DirectedPacked_Identifies_Opposite_HalfEdges()
    {
        ulong ab = EdgeKey.DirectedPacked(3, 17);
        ulong ba = EdgeKey.DirectedPacked(17, 3);

        Assert.True(EdgeKey.AreOppositeHalfEdges(ab, ba));
        Assert.Equal(EdgeKey.UndirectedBase(ab), EdgeKey.UndirectedBase(ba));
        Assert.False(EdgeKey.AreOppositeHalfEdges(ab, ab));
    }

    [Fact]
    public void EdgeKey_Undirected_Is_Order_Independent()
    {
        Assert.Equal(EdgeKey.Undirected(4, 99), EdgeKey.Undirected(99, 4));
        Assert.NotEqual(EdgeKey.Undirected(4, 99), EdgeKey.Undirected(4, 98));
    }

    [Fact]
    public void LengthUnit_Exact_Conversions_Match_Forma_Spec()
    {
        Assert.Equal(1.0, LengthUnit.Meter.MetersPerUnit);
        Assert.Equal(1e-2, LengthUnit.Centimeter.MetersPerUnit);
        Assert.Equal(1e-3, LengthUnit.Millimeter.MetersPerUnit);
        Assert.Equal(1e-6, LengthUnit.Micrometer.MetersPerUnit);
        Assert.Equal(0.0254, LengthUnit.Inch.MetersPerUnit);
        Assert.Equal(0.3048, LengthUnit.Foot.MetersPerUnit);
        Assert.Equal(LengthUnit.Millimeter, LengthUnitExtensions.Parse("mm"));
        Assert.Equal("millimeter", LengthUnit.Millimeter.ThreeMfName);
        Assert.Equal(25.4, LengthUnit.Inch.MillimetersPerUnit, 12);
    }

    [Theory]
    [InlineData("M", LengthUnit.Meter)]
    [InlineData("metres", LengthUnit.Meter)]
    [InlineData("centimetres", LengthUnit.Centimeter)]
    [InlineData("millimeters", LengthUnit.Millimeter)]
    [InlineData("micron", LengthUnit.Micrometer)]
    [InlineData("\u00b5m", LengthUnit.Micrometer)]
    [InlineData("inches", LengthUnit.Inch)]
    [InlineData("feet", LengthUnit.Foot)]
    public void LengthUnit_Parses_All_Accepted_Aliases(string text, LengthUnit expected)
    {
        Assert.True(LengthUnitExtensions.TryParse(text, out LengthUnit parsed));
        Assert.Equal(expected, parsed);
    }

    [Fact]
    public void LengthUnit_Rejects_Unknown_Values()
    {
        Assert.False(LengthUnitExtensions.TryParse("furlong", out _));
        Assert.Throws<FormatException>(() => LengthUnitExtensions.Parse("furlong"));
    }

    [Fact]
    public void Vec3_Cross_Product_Is_Right_Handed()
    {
        Assert.Equal(Vec3.UnitZ, Vec3.UnitX.Cross(Vec3.UnitY));
        Assert.Equal(Vec3.UnitX, Vec3.UnitY.Cross(Vec3.UnitZ));
        Assert.Equal(Vec3.UnitY, Vec3.UnitZ.Cross(Vec3.UnitX));
        Assert.Equal(Vec3.Zero, Vec3.UnitX.Cross(Vec3.UnitY).Cross(Vec3.UnitZ));
    }

    [Fact]
    public void Vec3_Arithmetic_And_Normalization_Are_Exact()
    {
        var v = new Vec3(3, 0, 4);
        Assert.Equal(25.0, v.LengthSquared);
        Assert.Equal(5.0, v.Length);
        Assert.Equal(new Vec3(0.6, 0, 0.8), v.Normalized());
        Assert.Equal(Vec3.Zero, Vec3.Zero.Normalized());
        Assert.Equal(new Vec3(3, 6, 9), new Vec3(1, 2, 3) * 3);
        Assert.Equal(new Vec3(-1, -2, -3), -new Vec3(1, 2, 3));
        Assert.Equal(new Vec3(5, 7, 9), new Vec3(1, 2, 3) + new Vec3(4, 5, 6));
    }

    [Fact]
    public void Vec3_ToString_Is_Culture_Invariant()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("(1.5, -2.25, 0)", new Vec3(1.5, -2.25, 0).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Aabb_Include_Union_And_Empty_Semantics()
    {
        Assert.False(Aabb.Empty.IsValid);
        Assert.Equal(Vec3.Zero, Aabb.Empty.Center);
        Assert.Equal(Vec3.Zero, Aabb.Empty.Size);

        Aabb box = Aabb.Empty
            .Include(new Vec3(-1, 2, 0))
            .Include(new Vec3(3, -4, 5));

        Assert.True(box.IsValid);
        Assert.Equal(new Vec3(-1, -4, 0), box.Min);
        Assert.Equal(new Vec3(3, 2, 5), box.Max);
        Assert.Equal(new Vec3(4, 6, 5), box.Size);
        Assert.Equal(new Vec3(1, -1, 2.5), box.Center);
        Assert.True(box.Contains(new Vec3(0, 0, 0)));
        Assert.False(box.Contains(new Vec3(4, 0, 0)));

        Aabb union = box.Union(new Aabb(new Vec3(-2, -2, -2), new Vec3(-1, -1, -1)));
        Assert.Equal(new Vec3(-2, -4, -2), union.Min);
        Assert.Equal(new Vec3(3, 2, 5), union.Max);
        Assert.Equal(box, box.Union(Aabb.Empty));
    }

    [Fact]
    public void Transform3D_Compose_Applies_Inner_Then_Outer()
    {
        Transform3D translate = Transform3D.FromTranslation(new Vec3(10, 0, 0));
        Transform3D scale = Transform3D.FromScale(2, 2, 2);
        Transform3D composed = Transform3D.Compose(translate, scale);

        Assert.Equal(new Vec3(12, 0, 0), composed.TransformPoint(new Vec3(1, 0, 0)));
        Assert.Equal(new Vec3(2, 0, 0), composed.TransformVector(new Vec3(1, 0, 0)));
    }

    [Fact]
    public void Transform3D_Rotation_Quarter_Turn_Maps_X_To_Y()
    {
        Transform3D rotate = Transform3D.FromAxisAngle(Axis.Z, System.Math.PI / 2);
        Vec3 p = rotate.TransformPoint(Vec3.UnitX);

        Assert.Equal(0.0, p.X, 12);
        Assert.Equal(1.0, p.Y, 12);
        Assert.Equal(0.0, p.Z, 12);
        Assert.False(rotate.FlipsOrientation);
        Assert.True(Transform3D.FromScale(-1, 1, 1).FlipsOrientation);
    }

    [Fact]
    public void PolyMesh_NegativeDeterminantTransform_FlipsFaceWinding()
    {
        var builder = new PolyMeshBuilder();
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(0, 1, 0));
        builder.AddFace([v0, v1, v2], opId: 1, tag: "top");
        PolyMesh mesh = builder.Build();

        Assert.Equal(Vec3.UnitZ, mesh.ComputeFaceNormal(0));
        Assert.Equal(0.5, mesh.ComputeFaceArea(0), 12);

        PolyMesh mirrored = mesh.Transform(Transform3D.FromScale(-1, 1, 1));
        Assert.Equal(Vec3.UnitZ, mirrored.ComputeFaceNormal(0));
        Assert.Equal([v2, v1, v0], mirrored.Faces[0].VertexIndices);
        Assert.Equal(mesh.Faces[0].Lineage, mirrored.Faces[0].Lineage);
        Assert.True(mirrored.Faces[0].HasTag("top"));
    }

    [Fact]
    public void PolyMesh_Builder_Freezes_State_At_Build_Time()
    {
        var builder = new PolyMeshBuilder();
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(0, 1, 0));
        builder.AddFace([v0, v1, v2], opId: 7, tag: "top");

        PolyMesh frozen = builder.Build();

        builder.AddVertex(new Vec3(9, 9, 9));
        builder.AddFace([v0, v1, v2], opId: 8, tag: "second");

        Assert.Equal(3, frozen.Vertices.Length);
        Assert.Equal(4, builder.VertexCount);
        Assert.Single(frozen.Faces);
        Assert.Equal(2, builder.FaceCount);
    }

    [Fact]
    public void PolyMeshBuilder_Rejects_Invalid_Faces()
    {
        var builder = new PolyMeshBuilder();
        builder.AddVertex(Vec3.Zero);
        builder.AddVertex(Vec3.UnitX);
        builder.AddVertex(Vec3.UnitY);

        Assert.Throws<ArgumentException>(() => builder.AddFace([0, 1], opId: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.AddFace([0, 1, 3], opId: 1));
    }

    [Fact]
    public void PolyMeshBuilder_Assigns_Monotonic_Lineage_And_Preserves_Explicit_Lineage()
    {
        var builder = new PolyMeshBuilder();
        int v0 = builder.AddVertex(Vec3.Zero);
        int v1 = builder.AddVertex(Vec3.UnitX);
        int v2 = builder.AddVertex(Vec3.UnitY);

        LineageId first = builder.AddFace([v0, v1, v2], opId: 1);
        LineageId explicitId = builder.AddFace([v2, v1, v0], opId: 2, explicitLineage: new LineageId(50));
        LineageId afterExplicit = builder.AddFace([v0, v1, v2], opId: 3);
        PolyMesh mesh = builder.Build();

        Assert.Equal(new LineageId(1), first);
        Assert.Equal(new LineageId(50), explicitId);
        Assert.Equal(new LineageId(51), afterExplicit);
        Assert.Equal(52UL, mesh.NextLineage);
    }

    [Fact]
    public void PolyMeshBuilder_Deduplicates_Tags_Deterministically()
    {
        var builder = new PolyMeshBuilder();
        int v0 = builder.AddVertex(Vec3.Zero);
        int v1 = builder.AddVertex(Vec3.UnitX);
        int v2 = builder.AddVertex(Vec3.UnitY);

        builder.AddFaceWithTags(
            [v0, v1, v2],
            opId: 1,
            tags: ["side", "", "side", "top"],
            materialId: 3);
        PolyMesh mesh = builder.Build();

        Assert.Equal(["side", "top"], mesh.Faces[0].Tags);
        Assert.Equal((ushort)3, mesh.Faces[0].MaterialId);
        Assert.True(mesh.Faces[0].HasTag("top"));
        Assert.False(mesh.Faces[0].HasTag("bottom"));
    }

    [Fact]
    public void PolyMesh_Transform_Preserves_Materials_And_Bounds()
    {
        var builder = new PolyMeshBuilder();
        int v0 = builder.AddVertex(new Vec3(-1, -1, 0));
        int v1 = builder.AddVertex(new Vec3(1, -1, 0));
        int v2 = builder.AddVertex(new Vec3(1, 1, 0));
        int v3 = builder.AddVertex(new Vec3(-1, 1, 0));
        builder.AddMaterial(new MaterialDescriptor { Name = "steel", Metallic = 1.0f });
        builder.AddFace([v0, v1, v2, v3], opId: 1, materialId: 0);

        PolyMesh mesh = builder.Build();
        Assert.Equal(new Vec3(2, 2, 0), mesh.Bounds.Size);

        PolyMesh moved = mesh.Translate(new Vec3(5, 0, 2));
        Assert.Equal(new Vec3(5, 0, 2), moved.Bounds.Center);
        Assert.Equal("steel", moved.Materials[0].Name);
        Assert.Single(moved.Faces);
    }

    [Fact]
    public void MaterialDescriptor_Enforces_Clamps_And_SrgbLinear_RoundTrip()
    {
        var mat = new MaterialDescriptor
        {
            Name = "  brushed_steel  ",
            Color = new ColorRgba(0.55f, 0.68f, 0.85f, 1.0f),
            Metallic = 1.8f,
            Roughness = -0.2f,
            Ior = 9.0f,
            EmissiveStrength = -1.0f
        };

        Assert.Equal("brushed_steel", mat.Name);
        Assert.Equal(1.0f, mat.Metallic);
        Assert.Equal(0.0f, mat.Roughness);
        Assert.Equal(3.0f, mat.Ior);
        Assert.Equal(1.0f, mat.EmissiveStrength);
        Assert.False(mat.HasEmissive);

        float linear = ColorSpaceMath.SrgbToLinear(0.55f);
        float back = ColorSpaceMath.LinearToSrgb(linear);
        Assert.InRange(System.Math.Abs(back - 0.55f), 0f, 1e-5f);
    }

    [Fact]
    public void MaterialDescriptor_Rejects_Empty_Name()
    {
        Assert.Throws<ArgumentException>(() => new MaterialDescriptor { Name = "   " });
    }

    [Fact]
    public void MaterialDescriptor_Reports_Emissive_And_Alpha_State()
    {
        var emissive = new MaterialDescriptor
        {
            Emissive = new ColorRgb(0.1f, 0.2f, 0.3f),
            EmissiveStrength = 4.0f,
            Color = new ColorRgba(1, 1, 1, 0.5f)
        };

        Assert.True(emissive.HasEmissive);
        Assert.True(emissive.IsAlphaBlended);
        Assert.False(MaterialDescriptor.Default.HasEmissive);
        Assert.False(MaterialDescriptor.Default.IsAlphaBlended);
    }

    [Fact]
    public void PrimitivesJsonContext_Serializes_Invariants_Without_Reflection()
    {
        var inv = new MeshInvariants(
            Verts: 8, Edges: 12, Faces: 6, Tris: 12,
            Watertight: true, NonManifoldEdges: 0, BoundaryEdges: 0,
            Euler: 2, Genus: 0, ConsistentWinding: true,
            DegenerateFaces: 0, NanVerts: 0, Components: 1,
            SignedVolume: 8.0, Volume: 8.0, SurfaceArea: 24.0,
            BboxMin: [-1, -1, -1], BboxMax: [1, 1, 1], Size: [2, 2, 2],
            Tags: new SortedDictionary<string, int>(StringComparer.Ordinal)
            {
                ["top"] = 1,
                ["bottom"] = 1,
                ["side"] = 4
            });

        string json = JsonSerializer.Serialize(inv, PrimitivesJsonContext.Default.MeshInvariants);
        Assert.Contains("\"watertight\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"non_manifold_edges\":0", json, StringComparison.Ordinal);
        Assert.Contains("\"non_manifold_verts\":0", json, StringComparison.Ordinal);

        int bottom = json.IndexOf("\"bottom\"", StringComparison.Ordinal);
        int side = json.IndexOf("\"side\"", StringComparison.Ordinal);
        int top = json.IndexOf("\"top\"", StringComparison.Ordinal);
        Assert.True(bottom < side && side < top, $"Tags were not sorted: {json}");

        MeshInvariants? roundTripped = JsonSerializer.Deserialize(
            json, PrimitivesJsonContext.Default.MeshInvariants);
        Assert.NotNull(roundTripped);
        Assert.Equal(inv.Volume, roundTripped!.Volume);
        Assert.Equal(3, roundTripped.Tags.Count);
        Assert.True(roundTripped.PassesStrictGate);
    }

    [Fact]
    public void PrimitivesJsonContext_Serializes_Lint_And_Spatial_Reports()
    {
        var report = new LintReport(
            Clean: false,
            Findings: [new LintFinding(LintSeverity.Warn, "thin_wall", "body", "wall below threshold")],
            Contacts: [new PartContact("a", "b", ContactKind.NearGap, 0.002)],
            Text: "1 finding");

        string lintJson = JsonSerializer.Serialize(report, PrimitivesJsonContext.Default.LintReport);
        Assert.Contains("\"severity\":\"Warn\"", lintJson, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"NearGap\"", lintJson, StringComparison.Ordinal);

        var clearance = new ClearanceReport(
            Intersecting: false,
            MinDistance: 1.25,
            ClosestA: new Vec3(0, 0, 0),
            ClosestB: new Vec3(1.25, 0, 0));
        string clearanceJson = JsonSerializer.Serialize(
            clearance, PrimitivesJsonContext.Default.ClearanceReport);
        Assert.Contains("\"min_distance\":1.25", clearanceJson, StringComparison.Ordinal);
        Assert.Contains("\"closest_a\":{\"x\":0,\"y\":0,\"z\":0}", clearanceJson, StringComparison.Ordinal);
    }

    [Fact]
    public void EdgeKey_Packed_Values_Are_Stable_For_Reference_Indices()
    {
        ulong packed = EdgeKey.DirectedPacked(1, 2);
        Assert.Equal((1UL << 33) | (2UL << 1), packed);

        ulong reversed = EdgeKey.DirectedPacked(2, 1);
        Assert.Equal((1UL << 33) | (2UL << 1) | 1UL, reversed);
        Assert.Equal((1UL << 32) | 2UL, EdgeKey.UndirectedBase(packed));
    }

    [Fact]
    public void InlineBuffer8_Supports_Span_Access()
    {
        InlineBuffer8<double> buffer = default;
        Span<double> span = buffer;
        span[0] = 3.5;
        span[7] = -1.25;

        Assert.Equal(3.5, span[0]);
        Assert.Equal(-1.25, span[7]);
        Assert.Equal(8, span.Length);
    }

    [Fact]
    public void Selectors_Are_Structural_And_Composable()
    {
        var selector = new Sculta.Primitives.Selectors.FaceSelector.And(
            new Sculta.Primitives.Selectors.FaceSelector.Sides(),
            new Sculta.Primitives.Selectors.FaceSelector.Not(
                new Sculta.Primitives.Selectors.FaceSelector.Tag("hidden")));

        Assert.Equal(selector, selector with { });
        Assert.NotEqual<object>(
            selector,
            new Sculta.Primitives.Selectors.FaceSelector.All());
    }
}
