using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Exporters;

public static class StlExporter
{
    public static byte[] ExportBytes(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return ExportSceneBytes([mesh]);
    }

    public static byte[] ExportSceneBytes(IReadOnlyList<PolyMesh> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var tris = new List<(Vec3 N, Vec3 A, Vec3 B, Vec3 C)>();

        for (int pi = 0; pi < parts.Count; pi++)
        {
            PolyMesh mesh = parts[pi];
            for (int fi = 0; fi < mesh.Faces.Length; fi++)
            {
                Vec3 n = mesh.ComputeFaceNormal(fi);
                var faceTris = mesh.TriangulateFace(fi);
                for (int ti = 0; ti < faceTris.Length; ti++)
                {
                    (int a, int b, int c) = faceTris[ti];
                    tris.Add((n, mesh.Vertices[a], mesh.Vertices[b], mesh.Vertices[c]));
                }
            }
        }

        if (tris.Count == 0)
        {
            throw new InvalidOperationException("Cannot export empty geometry to binary STL.");
        }

        byte[] output = new byte[84 + tris.Count * 50];
        Span<byte> span = output;

        byte[] headerMsg = Encoding.ASCII.GetBytes("sculta-io 0.6.0 binary STL");
        headerMsg.CopyTo(span[..headerMsg.Length]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[80..84], (uint)tris.Count);

        int offset = 84;
        for (int i = 0; i < tris.Count; i++)
        {
            (Vec3 n, Vec3 a, Vec3 b, Vec3 c) = tris[i];
            WriteVec3(span.Slice(offset, 12), n);
            WriteVec3(span.Slice(offset + 12, 12), a);
            WriteVec3(span.Slice(offset + 24, 12), b);
            WriteVec3(span.Slice(offset + 36, 12), c);
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(offset + 48, 2), 0);
            offset += 50;
        }

        return output;
    }

    private static void WriteVec3(Span<byte> dst, Vec3 v)
    {
        BinaryPrimitives.WriteSingleLittleEndian(dst[0..4], (float)v.X);
        BinaryPrimitives.WriteSingleLittleEndian(dst[4..8], (float)v.Y);
        BinaryPrimitives.WriteSingleLittleEndian(dst[8..12], (float)v.Z);
    }
}

