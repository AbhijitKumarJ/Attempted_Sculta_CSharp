using System;
using Sculta.IO.Convert;
using Sculta.Primitives.Units;

namespace Sculta.Application.Sessions;

/// <summary>Result summary returned by <see cref="SceneConverter"/> without leaking IO types to surface layers.</summary>
public sealed record ConversionReport(
    string InputFormat,
    string OutputFormat,
    int PartCount,
    int TotalVertices,
    int TotalFaces,
    int OutputBytes,
    bool Repaired,
    string EffectiveUnit);

/// <summary>
/// Application-layer facade over <c>Sculta.IO.Convert.UniversalConverter</c> so surface assemblies
/// (CLI, MCP, Server, WASM) never acquire a direct dependency on <c>Sculta.IO</c>.
/// </summary>
public static class SceneConverter
{
    public static string[] ImportExtensions => MeshFormatExtensions.ImportExtensions;

    public static string[] ExportExtensions => MeshFormatExtensions.ExportExtensions;

    public static ConversionReport ConvertFile(
        string inputPath,
        string outputPath,
        string? fromUnit = null,
        string? toUnit = null,
        string? fromUp = null,
        string? toUp = null,
        bool ascii = false,
        bool binary = false,
        bool merge = false,
        bool repair = false,
        double extrudeHeight = 1.0,
        double? sectionZ = null,
        int voxelRes = 32,
        int renderSize = 512,
        string renderView = "iso")
    {
        var opts = BuildOptions(fromUnit, toUnit, fromUp, toUp, ascii, binary, merge, repair, extrudeHeight, sectionZ, voxelRes, renderSize, renderView);
        ConvertReport r = UniversalConverter.ConvertFile(inputPath, outputPath, opts);
        return ToAppReport(r);
    }

    public static (byte[] Bytes, ConversionReport Report) ConvertBytes(
        byte[] input,
        string inputFormat,
        string outputFormat,
        string? fromUnit = null,
        string? toUnit = null,
        string? fromUp = null,
        string? toUp = null,
        bool ascii = false,
        bool binary = false,
        bool merge = false,
        bool repair = false,
        double extrudeHeight = 1.0,
        double? sectionZ = null,
        int voxelRes = 32,
        int renderSize = 512,
        string renderView = "iso")
    {
        MeshFormat inFmt = MeshFormatExtensions.FromExtension(inputFormat);
        MeshFormat outFmt = MeshFormatExtensions.FromExtension(outputFormat);
        var opts = BuildOptions(fromUnit, toUnit, fromUp, toUp, ascii, binary, merge, repair, extrudeHeight, sectionZ, voxelRes, renderSize, renderView);
        var (bytes, r) = UniversalConverter.ConvertBytes(input, inFmt, outFmt, opts);
        return (bytes, ToAppReport(r));
    }

    private static ConvertOptions BuildOptions(
        string? fromUnit,
        string? toUnit,
        string? fromUp,
        string? toUp,
        bool ascii,
        bool binary,
        bool merge,
        bool repair,
        double extrudeHeight,
        double? sectionZ,
        int voxelRes,
        int renderSize,
        string renderView)
    {
        LengthUnit? parsedFromUnit = string.IsNullOrWhiteSpace(fromUnit) ? null : LengthUnitExtensions.Parse(fromUnit);
        LengthUnit? parsedToUnit = string.IsNullOrWhiteSpace(toUnit) ? null : LengthUnitExtensions.Parse(toUnit);
        UpAxis? parsedFromUp = ParseUpAxis(fromUp);
        UpAxis? parsedToUp = ParseUpAxis(toUp);
        ConvertEncoding enc = ascii ? ConvertEncoding.Ascii : binary ? ConvertEncoding.Binary : ConvertEncoding.Auto;
        ConvertPartMode partMode = merge ? ConvertPartMode.Merge : ConvertPartMode.Preserve;

        return new ConvertOptions(
            FromUnit: parsedFromUnit,
            ToUnit: parsedToUnit,
            FromUp: parsedFromUp,
            ToUp: parsedToUp,
            Encoding: enc,
            PartMode: partMode,
            Repair: repair,
            ExtrudeHeight: extrudeHeight,
            SectionZ: sectionZ,
            VoxelRes: voxelRes,
            RenderSize: renderSize,
            RenderView: string.IsNullOrWhiteSpace(renderView) ? "iso" : renderView);
    }

    private static UpAxis? ParseUpAxis(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (raw.Equals("y", StringComparison.OrdinalIgnoreCase) || raw.Equals("yup", StringComparison.OrdinalIgnoreCase))
        {
            return UpAxis.YUp;
        }

        if (raw.Equals("z", StringComparison.OrdinalIgnoreCase) || raw.Equals("zup", StringComparison.OrdinalIgnoreCase))
        {
            return UpAxis.ZUp;
        }

        throw new FormatException($"Unknown up axis '{raw}' (expected auto|y|z).");
    }

    private static ConversionReport ToAppReport(ConvertReport r) =>
        new(
            r.InputFormat.Extension(),
            r.OutputFormat.Extension(),
            r.PartCount,
            r.TotalVertices,
            r.TotalFaces,
            r.OutputBytes,
            r.Repaired,
            r.EffectiveUnit.ShortCode);
}
