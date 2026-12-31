using System;
using System.Text;
using Sculta.IO.Convert;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.IO.Tests;

public sealed class UniversalConverterTests
{
    private static readonly PrimitiveFactory s_factory = new();
    private static readonly MeshInvariantsVerifier s_verifier = new();

    private static PolyMesh MakeBox(double w = 2.0, double d = 3.0, double h = 4.0) =>
        s_factory.CreateBox(w, d, h);

    [Theory]
    [InlineData(MeshFormat.Glb)]
    [InlineData(MeshFormat.Gltf)]
    [InlineData(MeshFormat.Obj)]
    [InlineData(MeshFormat.Stl)]
    [InlineData(MeshFormat.ThreeMf)]
    [InlineData(MeshFormat.Ply)]
    [InlineData(MeshFormat.Off)]
    [InlineData(MeshFormat.Usda)]
    [InlineData(MeshFormat.Usdz)]
    [InlineData(MeshFormat.Dae)]
    [InlineData(MeshFormat.Amf)]
    [InlineData(MeshFormat.X3d)]
    [InlineData(MeshFormat.Wrl)]
    public void RoundTrip_Box_Through_All_Mesh_Formats_Preserves_Volume(MeshFormat targetFmt)
    {
        PolyMesh box = MakeBox(2.0, 3.0, 4.0);
        byte[] objBytes = ObjExporter.ExportBytes(box);

        var (outBytes, outReport) = UniversalConverter.ConvertBytes(
            objBytes,
            MeshFormat.Obj,
            targetFmt,
            new ConvertOptions(Encoding: ConvertEncoding.Binary));

        Assert.True(outBytes.Length > 0);
        Assert.Equal(MeshFormat.Obj, outReport.InputFormat);
        Assert.Equal(targetFmt, outReport.OutputFormat);
        Assert.True(outReport.TotalFaces > 0);

        var (roundTrippedObj, rtReport) = UniversalConverter.ConvertBytes(
            outBytes,
            targetFmt,
            MeshFormat.Obj);

        Assert.True(rtReport.TotalFaces > 0);
        PolyMesh recovered = ObjImporter.ImportBytes(roundTrippedObj);
        var inv = s_verifier.Compute(recovered);
        Assert.InRange(Math.Abs(inv.Volume), 23.9, 24.1);
    }

    [Fact]
    public void Ply_Ascii_And_Binary_RoundTrip()
    {
        PolyMesh box = MakeBox(1.0, 2.0, 3.0);
        byte[] stl = StlExporter.ExportBytes(box);

        var (asciiPly, _) = UniversalConverter.ConvertBytes(
            stl, MeshFormat.Stl, MeshFormat.Ply, new ConvertOptions(Encoding: ConvertEncoding.Ascii));
        Assert.Contains("format ascii 1.0", Encoding.ASCII.GetString(asciiPly), StringComparison.Ordinal);

        var (binPly, _) = UniversalConverter.ConvertBytes(
            stl, MeshFormat.Stl, MeshFormat.Ply, new ConvertOptions(Encoding: ConvertEncoding.Binary));
        Assert.Contains("format binary_little_endian 1.0", Encoding.ASCII.GetString(binPly), StringComparison.Ordinal);

        var (fromAscii, _) = UniversalConverter.ConvertBytes(asciiPly, MeshFormat.Ply, MeshFormat.Off);
        var (fromBin, _) = UniversalConverter.ConvertBytes(binPly, MeshFormat.Ply, MeshFormat.Off);

        var (obj1, _) = UniversalConverter.ConvertBytes(fromAscii, MeshFormat.Off, MeshFormat.Obj);
        var (obj2, _) = UniversalConverter.ConvertBytes(fromBin, MeshFormat.Off, MeshFormat.Obj);

        Assert.InRange(Math.Abs(s_verifier.Compute(ObjImporter.ImportBytes(obj1)).Volume), 5.95, 6.05);
        Assert.InRange(Math.Abs(s_verifier.Compute(ObjImporter.ImportBytes(obj2)).Volume), 5.95, 6.05);
    }

    [Fact]
    public void Vox_RoundTrip_Produces_Watertight_Voxel_Mesh()
    {
        PolyMesh box = MakeBox(2.0, 2.0, 2.0);
        byte[] stl = StlExporter.ExportBytes(box);

        var (voxBytes, exportReport) = UniversalConverter.ConvertBytes(
            stl, MeshFormat.Stl, MeshFormat.Vox, new ConvertOptions(VoxelRes: 8));
        Assert.Equal((byte)'V', voxBytes[0]);
        Assert.Equal((byte)'O', voxBytes[1]);
        Assert.Equal((byte)'X', voxBytes[2]);
        Assert.Equal((byte)' ', voxBytes[3]);
        Assert.Equal(MeshFormat.Vox, exportReport.OutputFormat);

        var (backObj, importReport) = UniversalConverter.ConvertBytes(voxBytes, MeshFormat.Vox, MeshFormat.Obj);
        Assert.True(importReport.TotalFaces >= 6);
        PolyMesh voxMesh = ObjImporter.ImportBytes(backObj);
        var inv = s_verifier.Compute(voxMesh);
        Assert.True(inv.Watertight);
        Assert.True(inv.Volume > 0.0);
    }

    [Fact]
    public void Export_Only_Formats_Step_Dxf_Png_Svg_Produce_Valid_Payloads()
    {
        PolyMesh box = MakeBox(2.0, 3.0, 4.0);
        byte[] stl = StlExporter.ExportBytes(box);

        var (step, _) = UniversalConverter.ConvertBytes(stl, MeshFormat.Stl, MeshFormat.Step);
        Assert.Contains("ISO-10303-21;", Encoding.ASCII.GetString(step), StringComparison.Ordinal);

        var (dxf, _) = UniversalConverter.ConvertBytes(stl, MeshFormat.Stl, MeshFormat.Dxf);
        Assert.Contains("3DFACE", Encoding.ASCII.GetString(dxf), StringComparison.Ordinal);

        var (png, _) = UniversalConverter.ConvertBytes(stl, MeshFormat.Stl, MeshFormat.Png, new ConvertOptions(RenderSize: 256, RenderView: "iso"));
        Assert.True(png.Length > 8);
        Assert.Equal((byte)0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);
        Assert.Equal((byte)'N', png[2]);
        Assert.Equal((byte)'G', png[3]);

        var (svg, _) = UniversalConverter.ConvertBytes(stl, MeshFormat.Stl, MeshFormat.Svg);
        Assert.Contains("<svg", Encoding.UTF8.GetString(svg), StringComparison.Ordinal);
    }

    [Fact]
    public void Dxf_And_Svg_2D_Profiles_Extrude_To_Watertight_3D()
    {
        const string dxf2d = """
            0
            SECTION
            2
            ENTITIES
            0
            LWPOLYLINE
            10
            0
            20
            0
            10
            4
            20
            0
            10
            4
            20
            3
            10
            0
            20
            3
            0
            ENDSEC
            0
            EOF
            """;

        var (dxfObj, _) = UniversalConverter.ConvertBytes(
            Encoding.ASCII.GetBytes(dxf2d),
            MeshFormat.Dxf,
            MeshFormat.Obj,
            new ConvertOptions(ExtrudeHeight: 2.0));
        var dxfInv = s_verifier.Compute(ObjImporter.ImportBytes(dxfObj));
        Assert.True(dxfInv.Watertight);
        Assert.InRange(dxfInv.Volume, 23.9, 24.1);

        const string svg2d = "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect x=\"0\" y=\"0\" width=\"5\" height=\"2\"/></svg>";
        var (svgObj, _) = UniversalConverter.ConvertBytes(
            Encoding.UTF8.GetBytes(svg2d),
            MeshFormat.Svg,
            MeshFormat.Obj,
            new ConvertOptions(ExtrudeHeight: 3.0));
        var svgInv = s_verifier.Compute(ObjImporter.ImportBytes(svgObj));
        Assert.True(svgInv.Watertight);
        Assert.InRange(svgInv.Volume, 29.9, 30.1);
    }

    [Fact]
    public void Unit_Scaling_And_Axis_Conversion_Work()
    {
        PolyMesh box = MakeBox(1.0, 2.0, 4.0); // 1 x 2 x 4 m
        byte[] obj = ObjExporter.ExportBytes(box);

        var (mmObj, report) = UniversalConverter.ConvertBytes(
            obj,
            MeshFormat.Obj,
            MeshFormat.Obj,
            new ConvertOptions(FromUnit: LengthUnit.Meter, ToUnit: LengthUnit.Millimeter));
        Assert.Equal(LengthUnit.Millimeter, report.EffectiveUnit);
        PolyMesh mmMesh = ObjImporter.ImportBytes(mmObj);
        Vec3 size = mmMesh.Bounds.Size;
        Assert.InRange(size.X, 999.0, 1001.0);
        Assert.InRange(size.Y, 1999.0, 2001.0);
        Assert.InRange(size.Z, 3999.0, 4001.0);

        var (yUpObj, _) = UniversalConverter.ConvertBytes(
            obj,
            MeshFormat.Obj,
            MeshFormat.Obj,
            new ConvertOptions(FromUp: UpAxis.ZUp, ToUp: UpAxis.YUp));
        Vec3 rotSize = ObjImporter.ImportBytes(yUpObj).Bounds.Size;
        Assert.InRange(rotSize.X, 0.99, 1.01);
        Assert.InRange(rotSize.Y, 3.99, 4.01);
        Assert.InRange(rotSize.Z, 1.99, 2.01);
    }

    [Fact]
    public void MultiPart_Preserve_Vs_Merge_Works_Through_Usda()
    {
        PolyMesh a = s_factory.CreateBox(1.0, 1.0, 1.0);
        PolyMesh b = s_factory.CreateBox(1.0, 1.0, 1.0);
        byte[] usda = UsdaUsdzFormat.ExportUsda([("left", a), ("right", b)], LengthUnit.Meter);

        var (_, preservedReport) = UniversalConverter.ConvertBytes(
            usda, MeshFormat.Usda, MeshFormat.Usda, new ConvertOptions(PartMode: ConvertPartMode.Preserve));
        Assert.Equal(2, preservedReport.PartCount);

        var (_, mergedReport) = UniversalConverter.ConvertBytes(
            usda, MeshFormat.Usda, MeshFormat.Usda, new ConvertOptions(PartMode: ConvertPartMode.Merge));
        Assert.Equal(1, mergedReport.PartCount);
    }

    [Fact]
    public void Repair_Flag_And_ThreeMf_Unit_Detection()
    {
        PolyMesh box = MakeBox(2.0, 2.0, 2.0);
        byte[] threeMf = ThreeMfExporter.ExportBytes(box, LengthUnit.Millimeter);

        var (repairedObj, report) = UniversalConverter.ConvertBytes(
            threeMf, MeshFormat.ThreeMf, MeshFormat.Obj, new ConvertOptions(Repair: true));
        Assert.True(report.Repaired);
        Assert.Equal(LengthUnit.Millimeter, report.EffectiveUnit);
        var inv = s_verifier.Compute(ObjImporter.ImportBytes(repairedObj));
        Assert.True(inv.Watertight);
    }
}
