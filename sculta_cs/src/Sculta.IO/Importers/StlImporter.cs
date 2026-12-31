using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Importers;

public static class StlImporter
{
    public static PolyMesh ImportBytes(ReadOnlySpan<byte> data, MeshImportOptions? options = null)
    {
        MeshImportOptions opts = options ?? MeshImportOptions.Default;
        ImportLimits.ValidateByteLength(data.Length, "STL");

        bool yup = opts.Yup ?? false;

        if (IsBinaryStl(data))
        {
            return ParseBinary(data, yup, opts);
        }

        return ParseAscii(data, yup, opts);
    }

    private static bool IsBinaryStl(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 84)
        {
            uint triCount = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[80..84]);
            long expectedSize = 84L + (long)triCount * 50L;
            if (expectedSize == data.Length)
            {
                // Even if header starts with "solid", exact 84 + 50*N byte match identifies binary STL
                return true;
            }
        }

        // Check for ASCII "solid" prefix (ignoring leading whitespace/UTF-8 BOM)
        int i = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        {
            i = 3;
        }

        while (i < data.Length && (data[i] == ' ' || data[i] == '\t' || data[i] == '\r' || data[i] == '\n'))
        {
            i++;
        }

        if (i + 5 <= data.Length &&
            data[i] == 's' && data[i + 1] == 'o' && data[i + 2] == 'l' && data[i + 3] == 'i' && data[i + 4] == 'd')
        {
            return false;
        }

        return data.Length >= 84;
    }

    private static PolyMesh ParseBinary(ReadOnlySpan<byte> data, bool yup, MeshImportOptions opts)
    {
        uint triCount = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[80..84]);
        ImportLimits.ValidateFaceCount(triCount, "STL");

        long expectedLen = 84L + (long)triCount * 50L;
        if (expectedLen > data.Length)
        {
            throw new InvalidDataException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Binary STL declares {triCount:N0} triangles ({expectedLen:N0} bytes), but buffer is only {data.Length:N0} bytes."));
        }

        var vertices = new List<Vec3>((int)triCount * 3);
        var faces = new List<ImportedFace>((int)triCount);

        int offset = 84;
        for (int t = 0; t < (int)triCount; t++)
        {
            // Skip 12-byte facet normal; read 3 float32 vertices
            Vec3 a = ReadVec3(data.Slice(offset + 12, 12), yup);
            Vec3 b = ReadVec3(data.Slice(offset + 24, 12), yup);
            Vec3 c = ReadVec3(data.Slice(offset + 36, 12), yup);

            int baseIdx = vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
            faces.Add(new ImportedFace([baseIdx, baseIdx + 1, baseIdx + 2], MaterialId: 0, SmoothGroup: 0, Uvs: null));

            offset += 50;
        }

        // STL is always a disconnected triangle soup: force vertex welding so topology is watertight
        MeshImportOptions stlOpts = opts with { WeldVertices = true };
        return ImportRepairHelper.FinalizeImportedMesh(vertices, faces, materials: null, stlOpts, "STL");
    }

    private static PolyMesh ParseAscii(ReadOnlySpan<byte> data, bool yup, MeshImportOptions opts)
    {
        string text = Encoding.UTF8.GetString(data);
        var vertices = new List<Vec3>();
        var faces = new List<ImportedFace>();
        var triBuf = new List<Vec3>(3);

        using var reader = new StringReader(text);
        string? rawLine;
        int lineNum = 0;
        bool inFacet = false;

        while ((rawLine = reader.ReadLine()) is not null)
        {
            lineNum++;
            ReadOnlySpan<char> line = rawLine.AsSpan().Trim();
            if (line.IsEmpty)
            {
                continue;
            }

            if (line.StartsWith("facet", StringComparison.OrdinalIgnoreCase))
            {
                if (inFacet)
                {
                    throw new InvalidDataException($"Nested ASCII STL facet on line {lineNum}.");
                }

                inFacet = true;
                triBuf.Clear();
            }
            else if (line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase))
            {
                if (!inFacet)
                {
                    throw new InvalidDataException($"Unexpected ASCII STL vertex outside facet on line {lineNum}.");
                }

                if (triBuf.Count >= 3)
                {
                    throw new InvalidDataException("ASCII STL facet must contain three vertices");
                }

                string[] parts = rawLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 4 ||
                    !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                    !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                    !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
                {
                    throw new InvalidDataException($"Invalid ASCII STL vertex on line {lineNum}.");
                }

                Vec3 v = new(x, y, z);
                if (yup)
                {
                    v = ImportRepairHelper.ConvertFromYup(v);
                }

                triBuf.Add(v);
            }
            else if (line.StartsWith("endfacet", StringComparison.OrdinalIgnoreCase))
            {
                if (!inFacet)
                {
                    throw new InvalidDataException($"Unexpected ASCII STL endfacet without facet on line {lineNum}.");
                }

                if (triBuf.Count != 3)
                {
                    throw new InvalidDataException("ASCII STL facet must contain three vertices");
                }

                inFacet = false;
                if (triBuf[0] != triBuf[1] && triBuf[1] != triBuf[2] && triBuf[2] != triBuf[0])
                {
                    ImportLimits.ValidateFaceCount(faces.Count + 1, "STL");
                    int baseIdx = vertices.Count;
                    vertices.Add(triBuf[0]);
                    vertices.Add(triBuf[1]);
                    vertices.Add(triBuf[2]);
                    faces.Add(new ImportedFace([baseIdx, baseIdx + 1, baseIdx + 2], MaterialId: 0, SmoothGroup: 0, Uvs: null));
                }

                triBuf.Clear();
            }
            else if (line.StartsWith("endsolid", StringComparison.OrdinalIgnoreCase) && inFacet)
            {
                throw new InvalidDataException($"Unclosed ASCII STL facet before endsolid on line {lineNum}.");
            }
        }

        if (inFacet)
        {
            throw new InvalidDataException("Unclosed ASCII STL facet at end of file.");
        }

        MeshImportOptions stlOpts = opts with { WeldVertices = true };
        return ImportRepairHelper.FinalizeImportedMesh(vertices, faces, materials: null, stlOpts, "STL");
    }

    private static Vec3 ReadVec3(ReadOnlySpan<byte> slice, bool yup)
    {
        float x = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(slice[0..4]);
        float y = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(slice[4..8]);
        float z = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(slice[8..12]);
        Vec3 v = new(x, y, z);
        return yup ? ImportRepairHelper.ConvertFromYup(v) : v;
    }
}

