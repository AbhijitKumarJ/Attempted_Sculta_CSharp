using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Convert;

/// <summary>Pure-C# PLY reader (ASCII, binary LE/BE) and writer (ASCII or binary LE).</summary>
internal static class PlyFormat
{
    public static byte[] Export(PolyMesh mesh, bool ascii = false)
    {
        int nv = mesh.Vertices.Length;
        var tris = new List<(int A, int B, int C)>(mesh.Faces.Length * 2);
        foreach (Face f in mesh.Faces)
        {
            for (int i = 1; i + 1 < f.VertexCount; i++)
            {
                tris.Add((f.VertexIndices[0], f.VertexIndices[i], f.VertexIndices[i + 1]));
            }
        }

        string fmt = ascii ? "ascii" : "binary_little_endian";
        var header = new StringBuilder();
        header.Append("ply\n");
        header.Append(CultureInfo.InvariantCulture, $"format {fmt} 1.0\n");
        header.Append("comment Exported by sculta-io 0.6.0\n");
        header.Append(CultureInfo.InvariantCulture, $"element vertex {nv}\n");
        header.Append("property float x\nproperty float y\nproperty float z\n");
        header.Append(CultureInfo.InvariantCulture, $"element face {tris.Count}\n");
        header.Append("property list uchar int vertex_indices\n");
        header.Append("end_header\n");

        using var ms = new MemoryStream();
        byte[] hdrBytes = Encoding.ASCII.GetBytes(header.ToString());
        ms.Write(hdrBytes, 0, hdrBytes.Length);

        if (ascii)
        {
            var sb = new StringBuilder();
            foreach (Vec3 v in mesh.Vertices)
            {
                sb.Append(CultureInfo.InvariantCulture, $"{(float)v.X:G9} {(float)v.Y:G9} {(float)v.Z:G9}\n");
            }

            foreach (var (a, b, c) in tris)
            {
                sb.Append(CultureInfo.InvariantCulture, $"3 {a} {b} {c}\n");
            }

            byte[] body = Encoding.ASCII.GetBytes(sb.ToString());
            ms.Write(body, 0, body.Length);
        }
        else
        {
            using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
            foreach (Vec3 v in mesh.Vertices)
            {
                bw.Write((float)v.X);
                bw.Write((float)v.Y);
                bw.Write((float)v.Z);
            }

            foreach (var (a, b, c) in tris)
            {
                bw.Write((byte)3);
                bw.Write(a);
                bw.Write(b);
                bw.Write(c);
            }
        }

        return ms.ToArray();
    }

    public static PolyMesh Import(ReadOnlySpan<byte> data)
    {
        int headerEnd = FindHeaderEnd(data);
        if (headerEnd < 0)
        {
            throw new FormatException("PLY: missing end_header.");
        }

        string headerText = Encoding.ASCII.GetString(data[..headerEnd]);
        string[] lines = headerText.Split('\n');
        bool isBinary = false;
        bool bigEndian = false;
        int vertexCount = 0;
        int faceCount = 0;
        int vertexStrideBytes = 0;
        int currentElement = 0; // 1=vertex, 2=face
        var vertexProps = new List<(string Name, string Type, int Size)>();

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("comment", StringComparison.Ordinal)) continue;
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts[0] == "format" && parts.Length >= 2)
            {
                isBinary = parts[1].StartsWith("binary_", StringComparison.Ordinal);
                bigEndian = parts[1] == "binary_big_endian";
            }
            else if (parts[0] == "element" && parts.Length >= 3)
            {
                if (parts[1] == "vertex")
                {
                    currentElement = 1;
                    vertexCount = int.Parse(parts[2], CultureInfo.InvariantCulture);
                }
                else if (parts[1] == "face")
                {
                    currentElement = 2;
                    faceCount = int.Parse(parts[2], CultureInfo.InvariantCulture);
                }
                else
                {
                    currentElement = 0;
                }
            }
            else if (parts[0] == "property" && currentElement == 1 && parts.Length >= 3 && parts[1] != "list")
            {
                int sz = TypeSize(parts[1]);
                vertexProps.Add((parts[2], parts[1], sz));
                vertexStrideBytes += sz;
            }
        }

        var builder = new PolyMeshBuilder(vertexCount, faceCount);
        ReadOnlySpan<byte> body = data[headerEnd..];

        if (!isBinary)
        {
            string[] bodyLines = Encoding.UTF8.GetString(body).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int idx = 0;
            for (int v = 0; v < vertexCount && idx < bodyLines.Length; v++, idx++)
            {
                string[] p = bodyLines[idx].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 3) throw new FormatException("PLY: truncated vertex line.");
                builder.AddVertex(new Vec3(
                    double.Parse(p[0], CultureInfo.InvariantCulture),
                    double.Parse(p[1], CultureInfo.InvariantCulture),
                    double.Parse(p[2], CultureInfo.InvariantCulture)));
            }

            for (int f = 0; f < faceCount && idx < bodyLines.Length; f++, idx++)
            {
                string[] p = bodyLines[idx].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 4) continue;
                int n = int.Parse(p[0], CultureInfo.InvariantCulture);
                if (n < 3 || p.Length < n + 1) continue;
                int[] fv = new int[n];
                for (int k = 0; k < n; k++) fv[k] = int.Parse(p[k + 1], CultureInfo.InvariantCulture);
                builder.AddFace(fv, 0);
            }
        }
        else
        {
            int pos = 0;
            int xOff = -1, yOff = -1, zOff = -1;
            string xType = "float", yType = "float", zType = "float";
            int off = 0;
            foreach (var (name, type, sz) in vertexProps)
            {
                if (name == "x") { xOff = off; xType = type; }
                else if (name == "y") { yOff = off; yType = type; }
                else if (name == "z") { zOff = off; zType = type; }
                off += sz;
            }

            for (int v = 0; v < vertexCount; v++)
            {
                double x = ReadScalar(body.Slice(pos + xOff), xType, bigEndian);
                double y = ReadScalar(body.Slice(pos + yOff), yType, bigEndian);
                double z = ReadScalar(body.Slice(pos + zOff), zType, bigEndian);
                builder.AddVertex(new Vec3(x, y, z));
                pos += vertexStrideBytes;
            }

            for (int f = 0; f < faceCount && pos < body.Length; f++)
            {
                int n = body[pos++];
                int[] fv = new int[n];
                for (int k = 0; k < n; k++)
                {
                    fv[k] = ReadInt32(body.Slice(pos, 4), bigEndian);
                    pos += 4;
                }

                if (n >= 3) builder.AddFace(fv, 0);
            }
        }

        return builder.Build();
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> marker = "end_header"u8;
        int idx = data.IndexOf(marker);
        if (idx < 0) return -1;
        int p = idx + marker.Length;
        while (p < data.Length && data[p] is (byte)'\r' or (byte)' ') p++;
        if (p < data.Length && data[p] == (byte)'\n') p++;
        return p;
    }

    private static int TypeSize(string t) => t switch
    {
        "char" or "int8" or "uchar" or "uint8" => 1,
        "short" or "int16" or "ushort" or "uint16" => 2,
        "int" or "int32" or "uint" or "uint32" or "float" or "float32" => 4,
        "double" or "float64" => 8,
        _ => throw new NotSupportedException($"PLY: unsupported property type '{t}'."),
    };

    private static double ReadScalar(ReadOnlySpan<byte> s, string type, bool be) => type switch
    {
        "double" or "float64" => be
            ? System.Buffers.Binary.BinaryPrimitives.ReadDoubleBigEndian(s)
            : System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(s),
        _ => be
            ? System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(s)
            : System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(s),
    };

    private static int ReadInt32(ReadOnlySpan<byte> s, bool be) => be
        ? System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(s)
        : System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(s);
}
