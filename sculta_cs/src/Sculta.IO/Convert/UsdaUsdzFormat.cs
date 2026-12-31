using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Convert;

/// <summary>Pure-C# OpenUSD ASCII (.usda) and 64-byte-aligned uncompressed (.usdz) writer/reader.</summary>
internal static class UsdaUsdzFormat
{
    public static byte[] ExportUsda(IReadOnlyList<(string Name, PolyMesh Mesh)> parts, LengthUnit unit)
    {
        var sb = new StringBuilder();
        sb.Append("#usda 1.0\n(\n");
        sb.Append(CultureInfo.InvariantCulture, $"    metersPerUnit = {unit.MetersPerUnit:G12}\n");
        sb.Append("    upAxis = \"Z\"\n)\n\n");
        sb.Append("def Xform \"Scene\"\n{\n");

        foreach (var (name, mesh) in parts)
        {
            string safeName = SanitizeIdent(name);
            sb.Append(CultureInfo.InvariantCulture, $"    def Mesh \"{safeName}\"\n    {{\n");
            sb.Append("        int[] faceVertexCounts = [");
            for (int fi = 0; fi < mesh.Faces.Length; fi++)
            {
                if (fi > 0) sb.Append(", ");
                sb.Append(mesh.Faces[fi].VertexCount.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append("]\n");

            sb.Append("        int[] faceVertexIndices = [");
            bool firstIdx = true;
            foreach (Face f in mesh.Faces)
            {
                foreach (int vi in f.VertexIndices)
                {
                    if (!firstIdx) sb.Append(", ");
                    firstIdx = false;
                    sb.Append(vi.ToString(CultureInfo.InvariantCulture));
                }
            }
            sb.Append("]\n");

            sb.Append("        point3f[] points = [");
            for (int vi = 0; vi < mesh.Vertices.Length; vi++)
            {
                if (vi > 0) sb.Append(", ");
                Vec3 v = mesh.Vertices[vi];
                sb.Append(CultureInfo.InvariantCulture, $"({(float)v.X:G9}, {(float)v.Y:G9}, {(float)v.Z:G9})");
            }
            sb.Append("]\n    }\n");
        }

        sb.Append("}\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static byte[] ExportUsdz(IReadOnlyList<(string Name, PolyMesh Mesh)> parts, LengthUnit unit)
    {
        byte[] usda = ExportUsda(parts, unit);
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = archive.CreateEntry("scene.usda", CompressionLevel.NoCompression);
            using Stream s = entry.Open();
            s.Write(usda, 0, usda.Length);
        }

        return ms.ToArray();
    }

    public static List<(string Name, PolyMesh Mesh)> ImportUsda(ReadOnlySpan<byte> data)
    {
        string text = Encoding.UTF8.GetString(data);
        var parts = new List<(string Name, PolyMesh Mesh)>();
        int search = 0;
        while (true)
        {
            int meshPos = text.IndexOf("def Mesh", search, StringComparison.Ordinal);
            if (meshPos < 0) break;
            int openBrace = text.IndexOf('{', meshPos);
            if (openBrace < 0) break;
            int closeBrace = FindMatchingBrace(text, openBrace);
            if (closeBrace < 0) break;

            string header = text[meshPos..openBrace];
            int q1 = header.IndexOf('"');
            int q2 = q1 >= 0 ? header.IndexOf('"', q1 + 1) : -1;
            string name = (q1 >= 0 && q2 > q1) ? header[(q1 + 1)..q2] : $"mesh_{parts.Count}";
            string block = text[(openBrace + 1)..closeBrace];

            int[] counts = ParseIntArray(block, "faceVertexCounts");
            int[] indices = ParseIntArray(block, "faceVertexIndices");
            Vec3[] points = ParsePointArray(block, "points");

            if (points.Length > 0 && counts.Length > 0)
            {
                var builder = new PolyMeshBuilder(points.Length, counts.Length);
                foreach (Vec3 p in points) builder.AddVertex(p);
                int cursor = 0;
                foreach (int c in counts)
                {
                    if (c >= 3 && cursor + c <= indices.Length)
                    {
                        builder.AddFace(indices.AsSpan(cursor, c), 0);
                    }

                    cursor += c;
                }

                parts.Add((name, builder.Build()));
            }

            search = closeBrace + 1;
        }

        return parts;
    }

    public static List<(string Name, PolyMesh Mesh)> ImportUsdz(byte[] zipBytes)
    {
        var entries = Sculta.Kernel.Codecs.BinaryCodecs.ReadZipEntries(zipBytes);
        foreach (var (name, bytes) in entries)
        {
            if (name.EndsWith(".usda", StringComparison.OrdinalIgnoreCase))
            {
                return ImportUsda(bytes);
            }
        }

        throw new InvalidDataException("USDZ: no .usda entry found inside archive.");
    }

    private static int FindMatchingBrace(string text, int openIdx)
    {
        int depth = 0;
        for (int i = openIdx; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }

        return -1;
    }

    private static string ExtractBracketBody(string block, string fieldName)
    {
        int idx = block.IndexOf(fieldName, StringComparison.Ordinal);
        if (idx < 0) return string.Empty;
        int l = block.IndexOf('[', idx);
        int r = l >= 0 ? block.IndexOf(']', l) : -1;
        return l >= 0 && r > l ? block[(l + 1)..r] : string.Empty;
    }

    private static int[] ParseIntArray(string block, string fieldName)
    {
        string body = ExtractBracketBody(block, fieldName);
        if (body.Length == 0) return [];
        string[] tokens = body.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int[] vals = new int[tokens.Length];
        for (int i = 0; i < tokens.Length; i++) vals[i] = int.Parse(tokens[i], CultureInfo.InvariantCulture);
        return vals;
    }

    private static Vec3[] ParsePointArray(string block, string fieldName)
    {
        string body = ExtractBracketBody(block, fieldName);
        if (body.Length == 0) return [];
        var list = new List<Vec3>();
        int p = 0;
        while (p < body.Length)
        {
            int l = body.IndexOf('(', p);
            int r = l >= 0 ? body.IndexOf(')', l) : -1;
            if (l < 0 || r < 0) break;
            string[] comps = body[(l + 1)..r].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (comps.Length >= 3)
            {
                list.Add(new Vec3(
                    double.Parse(comps[0], CultureInfo.InvariantCulture),
                    double.Parse(comps[1], CultureInfo.InvariantCulture),
                    double.Parse(comps[2], CultureInfo.InvariantCulture)));
            }

            p = r + 1;
        }

        return [.. list];
    }

    private static string SanitizeIdent(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }

        if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }
}
