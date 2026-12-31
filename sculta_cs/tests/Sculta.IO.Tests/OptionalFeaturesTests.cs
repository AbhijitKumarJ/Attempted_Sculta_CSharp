using System;
using System.Collections.Immutable;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.IO.Tests;

public sealed class OptionalFeaturesTests
{
    private static readonly byte[] TinyPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53,
        0xDE, 0x00, 0x00, 0x00, 0x0C, 0x49, 0x44, 0x41,
        0x54, 0x08, 0xD7, 0x63, 0xF8, 0xCF, 0xC0, 0x00,
        0x00, 0x03, 0x01, 0x01, 0x00, 0x18, 0xDD, 0x8D,
        0xB0, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E,
        0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    [Fact]
    public void StepExporter_DefaultsToAnalyticBRep_AndFallsBackToFacetedWhenUntagged()
    {
        var factory = new PrimitiveFactory();
        PolyMesh box = factory.CreateBox(2.0, 3.0, 4.0);
        string analyticStep = Encoding.ASCII.GetString(StepExporter.ExportBytes(box, LengthUnit.Millimeter));
        Assert.Contains("MANIFOLD_SOLID_BREP", analyticStep);
        Assert.Contains("PLANE(", analyticStep);

        // Strip surface tags -> must fall back cleanly to FACETED_BREP.
        var builder = new PolyMeshBuilder();
        foreach (Vec3 v in box.Vertices) builder.AddVertex(v);
        foreach (Face f in box.Faces) builder.AddFace(f.VertexIndices.AsSpan(), f.OpId);
        PolyMesh untagged = builder.Build();
        string facetedStep = Encoding.ASCII.GetString(StepExporter.ExportBytes(untagged, LengthUnit.Millimeter));
        Assert.Contains("FACETED_BREP", facetedStep);
        Assert.DoesNotContain("MANIFOLD_SOLID_BREP", facetedStep);
    }

    [Fact]
    public void GlbTextures_RoundTripBaseColorAndEmissive_WithSampler()
    {
        var baseTex = new TextureDescriptor(
            "albedo",
            "image/png",
            ImmutableArray.Create(TinyPng),
            magFilter: 9729,
            minFilter: 9987,
            wrapS: 10497,
            wrapT: 10497);
        var emissiveTex = new TextureDescriptor(
            "glow",
            "image/png",
            ImmutableArray.Create(TinyPng));

        var mat = new MaterialDescriptor
        {
            Name = "textured",
            Color = ColorRgba.DefaultGray,
            Emissive = new ColorRgb(1.0f, 0.8f, 0.4f),
            BaseColorTexture = baseTex,
            EmissiveTexture = emissiveTex,
        };

        var builder = new PolyMeshBuilder();
        builder.AddMaterial(mat);
        int v0 = builder.AddVertex(new Vec3(0, 0, 0));
        int v1 = builder.AddVertex(new Vec3(1, 0, 0));
        int v2 = builder.AddVertex(new Vec3(0, 1, 0));
        builder.AddFace(
            [v0, v1, v2],
            opId: 1,
            materialId: 0,
            uvs: [new UvCoord(0, 0), new UvCoord(1, 0), new UvCoord(0, 1)]);
        PolyMesh mesh = builder.Build();

        byte[] glb = GlbExporter.ExportBytes(mesh, yup: true, LengthUnit.Meter);
        PolyMesh imported = GlbImporter.ImportBytes(glb);
        Assert.NotEmpty(imported.Materials);
        MaterialDescriptor impMat = imported.Materials[0];
        Assert.NotNull(impMat.BaseColorTexture);
        Assert.NotNull(impMat.EmissiveTexture);
        Assert.Equal("albedo", impMat.BaseColorTexture!.Name);
        Assert.Equal("image/png", impMat.BaseColorTexture.MimeType);
        Assert.Equal((ushort)9729, impMat.BaseColorTexture.MagFilter);
        Assert.Equal((ushort)10497, impMat.BaseColorTexture.WrapS);
        Assert.Equal(TinyPng, impMat.BaseColorTexture.Data.AsSpan().ToArray());
    }

    [Fact]
    public void GlbImporter_ImportSceneParts_PreservesGroupsAndSeparateMeshes()
    {
        var factory = new PrimitiveFactory();
        PolyMesh a = factory.CreateBox(1, 1, 1);
        PolyMesh b = factory.CreateBox(0.5, 0.5, 0.5).Transform(Transform3D.FromTranslation(new Vec3(2, 0, 0)));
        byte[] glb = GlbExporter.ExportSceneBytes(
            [new SceneExportNode("panel_a", a, GroupPath: "roof/panels"), new SceneExportNode("panel_b", b, GroupPath: "roof/panels")],
            LengthUnit.Meter);

        var parts = GlbImporter.ImportSceneParts(glb);
        Assert.Equal(2, parts.Count);
        Assert.Equal("panel_a", parts[0].Name);
        Assert.Equal("roof/panels", parts[0].GroupPath);
        Assert.Equal("panel_b", parts[1].Name);
        Assert.Equal("roof/panels", parts[1].GroupPath);

        var verifier = new MeshInvariantsVerifier();
        Assert.True(verifier.Compute(parts[0].Mesh).PassesStrictGate);
        Assert.True(verifier.Compute(parts[1].Mesh).PassesStrictGate);
    }

    [Fact]
    public void GlbExporter_UntexturedGlb_OmitsImagesTexturesSamplers()
    {
        var factory = new PrimitiveFactory();
        PolyMesh box = factory.CreateBox(1, 1, 1);
        byte[] glb = GlbExporter.ExportBytes(box, yup: true, LengthUnit.Meter);
        int jsonLen = BitConverter.ToInt32(glb, 12);
        string json = Encoding.UTF8.GetString(glb, 20, jsonLen);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.False(doc.RootElement.TryGetProperty("images", out _));
        Assert.False(doc.RootElement.TryGetProperty("textures", out _));
        Assert.False(doc.RootElement.TryGetProperty("samplers", out _));
    }
}
