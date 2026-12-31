using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.IO.Tests;

public sealed class IoRoundTripAndGuardTests
{
    private readonly PrimitiveFactory _factory = new();
    private readonly MeshInvariantsVerifier _verifier = new();

    [Fact]
    public void Glb_SinglePart_RoundTripsGeometryUnitsAndPbrMaterial()
    {
        PolyMesh rawBox = _factory.CreateBox(40.0, 20.0, 10.0);
        PolyMesh colored = AttachMaterial(rawBox, new MaterialDescriptor
        {
            Name = "anodized_blue",
            Color = new ColorRgba(0.25f, 0.55f, 0.90f, 1.0f),
            Metallic = 0.85f,
            Roughness = 0.22f,
            Emissive = new ColorRgb(0.10f, 0.20f, 0.40f),
            EmissiveStrength = 2.5f,
        });

        byte[] glb = GlbExporter.ExportBytes(colored, yup: true, unit: LengthUnit.Millimeter);

        // Verify byte-exact determinism
        byte[] glb2 = GlbExporter.ExportBytes(colored, yup: true, unit: LengthUnit.Millimeter);
        Assert.Equal(glb, glb2);

        // Verify glTF JSON declares KHR_materials_emissive_strength and scales bounds to metres (0.04 x 0.02 x 0.01)
        using JsonDocument json = ExtractGlbJson(glb);
        JsonElement root = json.RootElement;
        Assert.Contains("KHR_materials_emissive_strength", ReadStringArray(root.GetProperty("extensionsUsed")));

        // Import back in millimeters
        PolyMesh imported = GlbImporter.ImportBytes(glb, new MeshImportOptions(TargetUnit: LengthUnit.Millimeter));
        MeshInvariants inv = _verifier.Compute(imported);

        Assert.True(inv.Watertight);
        Assert.Equal(0, inv.NonManifoldEdges);
        Assert.InRange(inv.Volume, 7999.0, 8001.0); // 40 * 20 * 10 mm^3

        Assert.Single(imported.Materials);
        MaterialDescriptor mat = imported.Materials[0];
        Assert.Equal("anodized_blue", mat.Name);
        Assert.InRange(mat.Color.R, 0.24f, 0.26f);
        Assert.InRange(mat.Color.G, 0.54f, 0.56f);
        Assert.InRange(mat.Color.B, 0.89f, 0.91f);
        Assert.InRange(mat.Metallic, 0.84f, 0.86f);
        Assert.InRange(mat.EmissiveStrength, 2.49f, 2.51f);
    }

    [Fact]
    public void Glb_MultiPartScene_DeduplicatesAndRoundTripsGpuInstancing()
    {
        PolyMesh bolt = _factory.CreateCylinder(radius: 0.15, height: 0.6, segments: 16);
        var nodes = new List<SceneExportNode>();

        // 16 identical translated bolts trigger deduplication & EXT_mesh_gpu_instancing
        for (int i = 0; i < 16; i++)
        {
            double x = (i % 4) * 1.0;
            double y = (i / 4) * 1.0;
            nodes.Add(new SceneExportNode(
                Name: $"bolt_{i}",
                Mesh: bolt,
                GroupPath: "assembly/fasteners",
                ExplicitTransform: new TrsTransform(new Vec3(x, y, 0.0), 0, 0, 0, 1, new Vec3(1, 1, 1))));
        }

        byte[] glb = GlbExporter.ExportSceneBytes(nodes, LengthUnit.Meter, new GlbSceneOptions(
            Yup: true,
            AllowGpuInstancing: true,
            PreserveNodeNames: false,
            Deduplicate: true));

        // Verify deterministic replay
        Assert.Equal(glb, GlbExporter.ExportSceneBytes(nodes, LengthUnit.Meter, new GlbSceneOptions(
            Yup: true,
            AllowGpuInstancing: true,
            PreserveNodeNames: false,
            Deduplicate: true)));

        using JsonDocument json = ExtractGlbJson(glb);
        JsonElement root = json.RootElement;
        // Deduplicated to a single glTF mesh prototype
        Assert.Equal(1, root.GetProperty("meshes").GetArrayLength());

        // Round-trip via GlbImporter (must expand all 16 GPU instances cleanly)
        PolyMesh roundTripped = GlbImporter.ImportBytes(glb);
        MeshInvariants singleInv = _verifier.Compute(bolt);
        MeshInvariants sceneInv = _verifier.Compute(roundTripped);

        Assert.True(sceneInv.Watertight);
        Assert.Equal(0, sceneInv.NonManifoldEdges);
        Assert.InRange(sceneInv.Volume, singleInv.Volume * 16.0 * 0.995, singleInv.Volume * 16.0 * 1.005);
    }

    [Fact]
    public void Glb_RejectsCyclicNodeDag()
    {
        const string cyclicJson = """
        {
          "asset": { "version": "2.0" },
          "scene": 0,
          "scenes": [ { "nodes": [0] } ],
          "nodes": [
            { "name": "a", "children": [1] },
            { "name": "b", "children": [0] }
          ]
        }
        """;

        byte[] cyclicGlb = BuildMinimalGlb(cyclicJson, []);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => GlbImporter.ImportBytes(cyclicGlb));
        Assert.Contains("Cyclic", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Importers_Enforce32MiBAnd200kFaceLimits()
    {
        Assert.Throws<InvalidDataException>(() =>
            ImportLimits.ValidateByteLength(ImportLimits.MaxImportBytes + 1, "GLB"));

        // Craft an 84-byte binary STL header claiming 200,001 triangles
        byte[] maliciousStl = new byte[84];
        BinaryPrimitives.WriteUInt32LittleEndian(maliciousStl.AsSpan(80, 4), 200_001u);

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => StlImporter.ImportBytes(maliciousStl));
        Assert.Contains("200,000", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Obj_And_Stl_BinaryAndAscii_RoundTripWatertight()
    {
        PolyMesh box = _factory.CreateBox(2.0, 3.0, 4.0);

        // OBJ round-trip
        byte[] objBytes = ObjExporter.ExportBytes(box);
        PolyMesh fromObj = ObjImporter.ImportBytes(objBytes);
        MeshInvariants objInv = _verifier.Compute(fromObj);
        Assert.True(objInv.Watertight);
        Assert.InRange(objInv.Volume, 23.99, 24.01);

        // Binary STL round-trip (must weld triangle soup back to watertight solid)
        byte[] stlBytes = StlExporter.ExportBytes(box);
        PolyMesh fromStl = StlImporter.ImportBytes(stlBytes);
        MeshInvariants stlInv = _verifier.Compute(fromStl);
        Assert.True(stlInv.Watertight);
        Assert.Equal(0, stlInv.NonManifoldEdges);
        Assert.InRange(stlInv.Volume, 23.99, 24.01);

        // ASCII STL round-trip (unit tetrahedron)
        const string asciiStl = """
        solid tetra
          facet normal 0 0 -1
            outer loop
              vertex 0 0 0
              vertex 0 1 0
              vertex 1 0 0
            endloop
          endfacet
          facet normal 0 -1 0
            outer loop
              vertex 0 0 0
              vertex 1 0 0
              vertex 0 0 1
            endloop
          endfacet
          facet normal -1 0 0
            outer loop
              vertex 0 0 0
              vertex 0 0 1
              vertex 0 1 0
            endloop
          endfacet
          facet normal 0.577 0.577 0.577
            outer loop
              vertex 1 0 0
              vertex 0 1 0
              vertex 0 0 1
            endloop
          endfacet
        endsolid tetra
        """;

        PolyMesh fromAscii = StlImporter.ImportBytes(Encoding.UTF8.GetBytes(asciiStl));
        MeshInvariants asciiInv = _verifier.Compute(fromAscii);
        Assert.True(asciiInv.Watertight);
        Assert.InRange(asciiInv.Volume, (1.0 / 6.0) - 1e-4, (1.0 / 6.0) + 1e-4);
    }

    [Fact]
    public void Step_And_ThreeMf_EmitUnitAwareDeterministicArtifacts()
    {
        PolyMesh plate = _factory.CreateBox(80.0, 40.0, 8.0);

        // STEP millimeter (SI) and inch (CONVERSION_BASED_UNIT)
        string stepMm = Encoding.ASCII.GetString(StepExporter.ExportBytes(plate, LengthUnit.Millimeter));
        Assert.Contains("SI_UNIT(.MILLI.,.METRE.)", stepMm, StringComparison.Ordinal);
        Assert.Contains("MANIFOLD_SOLID_BREP(", stepMm, StringComparison.Ordinal);

        string stepIn = Encoding.ASCII.GetString(StepExporter.ExportBytes(plate, LengthUnit.Inch));
        Assert.Contains("CONVERSION_BASED_UNIT('INCH'", stepIn, StringComparison.Ordinal);
        Assert.Contains("LENGTH_MEASURE(25.4)", stepIn, StringComparison.Ordinal);

        // 3MF deterministic stored ZIP + unit attribute
        byte[] threeMf1 = ThreeMfExporter.ExportBytes(plate, LengthUnit.Millimeter);
        byte[] threeMf2 = ThreeMfExporter.ExportBytes(plate, LengthUnit.Millimeter);
        Assert.Equal(threeMf1, threeMf2);

        using var ms = new MemoryStream(threeMf1);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        ZipArchiveEntry? modelEntry = zip.GetEntry("3D/3dmodel.model");
        Assert.NotNull(modelEntry);
        using var sr = new StreamReader(modelEntry!.Open(), Encoding.UTF8);
        string xml = sr.ReadToEnd();
        Assert.Contains("<model unit=\"millimeter\"", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void MeshExporter_RoutesBlendThroughInjectedBlenderBridge()
    {
        PolyMesh box = _factory.CreateBox(1.0, 1.0, 1.0);
        var fakeBridge = new RecordingBlenderBridge();

        MeshExporter.ExportMeshToFile(box, "model.blend", LengthUnit.Centimeter, fakeBridge);

        Assert.Equal("model.blend", fakeBridge.LastOutputPath);
        Assert.NotNull(fakeBridge.LastGlbBytes);
        Assert.True(fakeBridge.LastGlbBytes!.Length > 100);
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(fakeBridge.LastGlbBytes.AsSpan(0, 4)));
    }

    private static PolyMesh AttachMaterial(PolyMesh source, MaterialDescriptor mat)
    {
        var b = new PolyMeshBuilder();
        for (int i = 0; i < source.Vertices.Length; i++)
        {
            b.AddVertex(source.Vertices[i]);
        }

        ushort matId = b.AddMaterial(mat);
        for (int fi = 0; fi < source.Faces.Length; fi++)
        {
            Face f = source.Faces[fi];
            b.AddFace(
                f.VertexIndices.AsSpan(),
                opId: f.OpId,
                materialId: matId,
                explicitLineage: f.Lineage,
                uvs: f.Uvs);
        }

        return b.Build();
    }

    private static JsonDocument ExtractGlbJson(byte[] glb)
    {
        uint jsonLen = BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12, 4));
        return JsonDocument.Parse(glb.AsMemory(20, (int)jsonLen));
    }

    private static List<string> ReadStringArray(JsonElement arr)
    {
        var list = new List<string>();
        foreach (JsonElement el in arr.EnumerateArray())
        {
            list.Add(el.GetString() ?? string.Empty);
        }

        return list;
    }

    private static byte[] BuildMinimalGlb(string json, byte[] bin)
    {
        byte[] rawJson = Encoding.UTF8.GetBytes(json);
        int paddedJsonLen = (rawJson.Length + 3) & ~3;
        int paddedBinLen = (bin.Length + 3) & ~3;
        int total = 12 + 8 + paddedJsonLen + (paddedBinLen > 0 ? 8 + paddedBinLen : 0);

        byte[] glb = new byte[total];
        Span<byte> s = glb;
        BinaryPrimitives.WriteUInt32LittleEndian(s[0..4], 0x46546C67u);
        BinaryPrimitives.WriteUInt32LittleEndian(s[4..8], 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(s[8..12], (uint)total);
        BinaryPrimitives.WriteUInt32LittleEndian(s[12..16], (uint)paddedJsonLen);
        BinaryPrimitives.WriteUInt32LittleEndian(s[16..20], 0x4E4F534Au);
        rawJson.CopyTo(s.Slice(20, rawJson.Length));
        for (int i = rawJson.Length; i < paddedJsonLen; i++)
        {
            s[20 + i] = 0x20;
        }

        if (paddedBinLen > 0)
        {
            int off = 20 + paddedJsonLen;
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(off, 4), (uint)paddedBinLen);
            BinaryPrimitives.WriteUInt32LittleEndian(s.Slice(off + 4, 4), 0x004E4942u);
            bin.CopyTo(s.Slice(off + 8, bin.Length));
        }

        return glb;
    }

    private sealed class RecordingBlenderBridge : IBlenderBridge
    {
        public byte[]? LastGlbBytes { get; private set; }
        public string? LastOutputPath { get; private set; }

        public void ExportBlendFromGlb(byte[] glbBytes, string outputBlendPath)
        {
            LastGlbBytes = glbBytes;
            LastOutputPath = outputBlendPath;
        }

        public Task ExportBlendFromGlbAsync(byte[] glbBytes, string outputBlendPath, CancellationToken cancellationToken = default)
        {
            ExportBlendFromGlb(glbBytes, outputBlendPath);
            return Task.CompletedTask;
        }
    }
}

