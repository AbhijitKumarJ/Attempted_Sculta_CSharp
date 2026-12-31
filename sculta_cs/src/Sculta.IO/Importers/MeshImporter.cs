using System;
using System.IO;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Importers;

public static class MeshImporter
{
    public static PolyMesh ImportBytes(
        ReadOnlySpan<byte> data,
        string format,
        MeshImportOptions? options = null)
    {
        string ext = (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "glb" => GlbImporter.ImportBytes(data, options),
            "obj" => ObjImporter.ImportBytes(data, options),
            "stl" => StlImporter.ImportBytes(data, options),
            _ => throw new NotSupportedException(
                $"Unsupported mesh import format '.{ext}' (supported: .glb, .obj, .stl)."),
        };
    }

    public static PolyMesh ImportFromFile(string path, MeshImportOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Import file path must not be empty.", nameof(path));
        }

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"Mesh file not found: '{path}'.", path);
        }

        string ext = Path.GetExtension(path);
        ImportLimits.ValidateByteLength(info.Length, ext.ToUpperInvariant());

        byte[] bytes = File.ReadAllBytes(path);
        return ImportBytes(bytes, ext, options);
    }
}

