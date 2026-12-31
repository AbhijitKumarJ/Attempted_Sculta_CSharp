using System;
using System.Collections.Generic;
using System.IO;
using Sculta.Primitives.Units;

namespace Sculta.IO.Convert;

/// <summary>Supported 3D mesh, CAD, voxel, 2D vector, blueprint, and preview formats (upstream <c>convert::Format</c>).</summary>
public enum MeshFormat : byte
{
    Glb = 0,
    Gltf,
    Obj,
    Stl,
    ThreeMf,
    Ply,
    Off,
    Usda,
    Usdz,
    Dae,
    Amf,
    X3d,
    Wrl,
    Fbx,
    Vox,
    Dxf,
    Step,
    Svg,
    Png,
    Blend,
}

public enum UpAxis : byte
{
    ZUp = 0,
    YUp = 1,
}

public enum ConvertEncoding : byte
{
    Auto = 0,
    Binary = 1,
    Ascii = 2,
}

public enum ConvertPartMode : byte
{
    Preserve = 0,
    Merge = 1,
}

public sealed record ConvertOptions(
    LengthUnit? FromUnit = null,
    LengthUnit? ToUnit = null,
    UpAxis? FromUp = null,
    UpAxis? ToUp = null,
    ConvertEncoding Encoding = ConvertEncoding.Auto,
    ConvertPartMode PartMode = ConvertPartMode.Preserve,
    bool Repair = false,
    double ExtrudeHeight = 1.0,
    double? SectionZ = null,
    int VoxelRes = 32,
    int RenderSize = 512,
    string RenderView = "iso");

public sealed record ConvertReport(
    MeshFormat InputFormat,
    MeshFormat OutputFormat,
    int PartCount,
    int TotalVertices,
    int TotalFaces,
    int OutputBytes,
    bool Repaired,
    LengthUnit EffectiveUnit);

public static class MeshFormatExtensions
{
    public static readonly string[] ImportExtensions =
    [
        "glb", "gltf", "obj", "stl", "3mf", "ply", "off", "usda", "usdz",
        "dae", "amf", "x3d", "wrl", "fbx", "vox", "dxf", "svg", "blend",
    ];

    public static readonly string[] ExportExtensions =
    [
        "glb", "gltf", "obj", "stl", "3mf", "ply", "off", "usda", "usdz",
        "dae", "amf", "x3d", "wrl", "vox", "dxf", "step", "stp", "svg", "png",
        "blend", "fbx",
    ];

    public static MeshFormat FromExtension(string ext)
    {
        string clean = (ext ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        return clean switch
        {
            "glb" => MeshFormat.Glb,
            "gltf" => MeshFormat.Gltf,
            "obj" => MeshFormat.Obj,
            "stl" => MeshFormat.Stl,
            "3mf" => MeshFormat.ThreeMf,
            "ply" => MeshFormat.Ply,
            "off" => MeshFormat.Off,
            "usda" => MeshFormat.Usda,
            "usdz" => MeshFormat.Usdz,
            "dae" => MeshFormat.Dae,
            "amf" => MeshFormat.Amf,
            "x3d" => MeshFormat.X3d,
            "wrl" or "vrml" => MeshFormat.Wrl,
            "fbx" => MeshFormat.Fbx,
            "vox" => MeshFormat.Vox,
            "dxf" => MeshFormat.Dxf,
            "step" or "stp" => MeshFormat.Step,
            "svg" => MeshFormat.Svg,
            "png" => MeshFormat.Png,
            "blend" => MeshFormat.Blend,
            _ => throw new NotSupportedException(
                $"Unsupported format '.{clean}' (import: .{string.Join(", .", ImportExtensions)}; export: .{string.Join(", .", ExportExtensions)})."),
        };
    }

    public static MeshFormat FromPath(string path) =>
        FromExtension(Path.GetExtension(path));

    public static string Extension(this MeshFormat format) => format switch
    {
        MeshFormat.Glb => "glb",
        MeshFormat.Gltf => "gltf",
        MeshFormat.Obj => "obj",
        MeshFormat.Stl => "stl",
        MeshFormat.ThreeMf => "3mf",
        MeshFormat.Ply => "ply",
        MeshFormat.Off => "off",
        MeshFormat.Usda => "usda",
        MeshFormat.Usdz => "usdz",
        MeshFormat.Dae => "dae",
        MeshFormat.Amf => "amf",
        MeshFormat.X3d => "x3d",
        MeshFormat.Wrl => "wrl",
        MeshFormat.Fbx => "fbx",
        MeshFormat.Vox => "vox",
        MeshFormat.Dxf => "dxf",
        MeshFormat.Step => "step",
        MeshFormat.Svg => "svg",
        MeshFormat.Png => "png",
        MeshFormat.Blend => "blend",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };
}
