using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using System.Xml.Linq;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Rendering;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class RenderingTests
{
    private readonly PrimitiveFactory _primitives = new();
    private readonly SoftwareRenderer _renderer = new();

    private static readonly byte[] ExpectedPngSig = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    [Fact]
    public void SoftwareRenderer_Emits_Valid_Png_Across_All_Seven_Views_On_Elongated_Beam()
    {
        PolyMesh beam = _primitives.CreateBox(8.0, 0.4, 0.4);
        RenderView[] views =
        [
            RenderView.Quad,
            RenderView.Front,
            RenderView.Back,
            RenderView.Right,
            RenderView.Left,
            RenderView.Top,
            RenderView.Iso
        ];

        byte[][] outputs = new byte[views.Length][];
        for (int i = 0; i < views.Length; i++)
        {
            byte[] png = _renderer.RenderViewPng(beam, views[i], size: 256);
            AssertValidRgb24Png(png, expectedSize: 256);
            Assert.True(png.Length > 1000, $"View {views[i]} PNG unexpectedly tiny ({png.Length} bytes).");
            outputs[i] = png;
        }

        // Front (+Y) and Right (-X) views of an 8.0 x 0.4 x 0.4 beam must differ significantly.
        Assert.False(outputs[1].AsSpan().SequenceEqual(outputs[3]));
        Assert.False(outputs[1].AsSpan().SequenceEqual(outputs[6]));
    }

    [Fact]
    public async Task SoftwareRenderer_Is_Byte_Identical_Across_Concurrent_Threads()
    {
        PolyMesh gear = _primitives.CreateGear(teeth: 16, module: 0.2, height: 0.5, boreRadius: 0.4);
        byte[] reference = _renderer.RenderQuadPng(gear, size: 256);

        Task<byte[]>[] tasks = new Task<byte[]>[4];
        for (int i = 0; i < tasks.Length; i++)
        {
            tasks[i] = Task.Run(() => _renderer.RenderQuadPng(gear, size: 256));
        }

        byte[][] results = await Task.WhenAll(tasks);
        for (int i = 0; i < results.Length; i++)
        {
            Assert.True(reference.AsSpan().SequenceEqual(results[i]), $"Concurrent render {i} diverged byte-wise.");
        }
    }

    [Fact]
    public void SvgBlueprint_Produces_Valid_1200x900_Xml_Honoring_Units_And_Scene_Bounds()
    {
        PolyMesh slab = _primitives.CreateBox(100.0, 50.0, 20.0);

        string svgMm = _renderer.RenderBlueprintSvg(slab, "bracket <A&B>", LengthUnit.Millimeter);
        Assert.StartsWith("<svg ", svgMm, StringComparison.Ordinal);
        Assert.EndsWith("</svg>", svgMm.TrimEnd(), StringComparison.Ordinal);
        Assert.Contains("bracket &lt;A&amp;B&gt;", svgMm, StringComparison.Ordinal);
        Assert.Contains("100.000 mm", svgMm, StringComparison.Ordinal);
        Assert.Contains("SIZE: 100.000 x 50.000 x 20.000 mm", svgMm, StringComparison.Ordinal);
        Assert.Contains("VOL:  100000.0000 mm^3", svgMm, StringComparison.Ordinal);
        Assert.Contains("WATERTIGHT (NM=0)", svgMm, StringComparison.Ordinal);
        Assert.DoesNotContain("100.000 m<", svgMm, StringComparison.Ordinal);

        // Must parse cleanly as strict XML, and the escaped title must decode back to the raw title.
        XDocument doc = XDocument.Parse(svgMm);
        Assert.Equal("1200", doc.Root?.Attribute("width")?.Value);
        Assert.Equal("900", doc.Root?.Attribute("height")?.Value);
        Assert.Contains(doc.Root!.Descendants(), e => e.Name.LocalName == "text" && e.Value == "bracket <A&B>");

        // Multi-part scene blueprint spans combined bounds and combined volume.
        PolyMesh left = AssignColor(_primitives.CreateBox(2.0, 2.0, 2.0).Translate(new(-3.0, 0, 0)), new(0.9f, 0.2f, 0.2f));
        PolyMesh right = AssignColor(_primitives.CreateBox(2.0, 2.0, 2.0).Translate(new(3.0, 0, 0)), new(0.2f, 0.4f, 0.9f));

        byte[] scenePng = _renderer.RenderScenePng([left, right], RenderView.Quad, size: 256);
        AssertValidRgb24Png(scenePng, expectedSize: 256);

        string sceneSvg = _renderer.RenderSceneBlueprintSvg([left, right], "sculta_scene", LengthUnit.Meter);
        Assert.Contains("sculta_scene", sceneSvg, StringComparison.Ordinal);
        Assert.Contains("SIZE: 8.000 x 2.000 x 2.000 m", sceneSvg, StringComparison.Ordinal);
        Assert.Contains("VOL:  16.0000 m^3", sceneSvg, StringComparison.Ordinal);
        _ = XDocument.Parse(sceneSvg);
    }

    private static PolyMesh AssignColor(PolyMesh mesh, ColorRgba color)
    {
        var b = PolyMeshBuilder.FromMesh(mesh);
        b.AddMaterial(new MaterialDescriptor { Name = "mat", Color = color });
        return b.Build();
    }

    private static void AssertValidRgb24Png(byte[] png, int expectedSize)
    {
        Assert.True(png.Length > 45);
        Assert.True(png.AsSpan(0, 8).SequenceEqual(ExpectedPngSig), "Missing PNG 8-byte signature.");
        Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(png, 12, 4));

        uint width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        Assert.Equal((uint)expectedSize, width);
        Assert.Equal((uint)expectedSize, height);
        Assert.Equal((byte)8, png[24]); // 8-bit depth.
        Assert.Equal((byte)2, png[25]); // RGB truecolor.

        // The last 12 bytes must be the empty IEND chunk.
        Assert.Equal("IEND", System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4));

        AssertValidPngChunkCrcs(png);
    }

    private static void AssertValidPngChunkCrcs(byte[] png)
    {
        int offset = 8;
        while (offset + 12 <= png.Length)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            ReadOnlySpan<byte> chunk = png.AsSpan(offset + 4, 4 + length);
            uint crc = 0xFFFF_FFFFU;
            for (int i = 0; i < chunk.Length; i++)
            {
                crc = CrcTable[(crc ^ chunk[i]) & 0xFFU] ^ (crc >> 8);
            }

            uint stored = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + length, 4));
            Assert.Equal(~crc, stored);
            offset += 12 + length;
        }

        Assert.Equal(png.Length, offset);
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1U) != 0 ? (0xEDB8_8320U ^ (c >> 1)) : (c >> 1);
            }

            table[n] = c;
        }

        return table;
    }
}
