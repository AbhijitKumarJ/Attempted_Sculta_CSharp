using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Convert;

/// <summary>Pure-C# VRML 2.0/97 (.wrl) IndexedFaceSet reader and writer.</summary>
internal static class WrlFormat
{
    public static byte[] Export(IReadOnlyList<(string Name, PolyMesh Mesh)> parts)
    {
        var sb = new StringBuilder();
        sb.Append("#VRML V2.0 utf8\n# Exported by sculta-io 0.6.0\n");
        foreach (var (name, mesh) in parts)
        {
            sb.Append(CultureInfo.InvariantCulture, $"Shape {{\n  # {name}\n  geometry IndexedFaceSet {{\n    coord Coordinate {{\n      point [\n");
            foreach (Vec3 v in mesh.Vertices)
            {
                sb.Append(CultureInfo.InvariantCulture, $"        {(float)v.X:G9} {(float)v.Y:G9} {(float)v.Z:G9},\n");
            }
            sb.Append("      ]\n    }\n    coordIndex [\n");
            foreach (Face f in mesh.Faces)
            {
                sb.Append("      ");
                foreach (int vi in f.VertexIndices) sb.Append(vi.ToString(CultureInfo.InvariantCulture)).Append(' ');
                sb.Append("-1,\n");
            }
            sb.Append("    ]\n  }\n}\n");
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static PolyMesh Import(ReadOnlySpan<byte> data)
    {
        string text = Encoding.UTF8.GetString(data);
        int ptPos = text.IndexOf("point", StringComparison.Ordinal);
        int ciPos = text.IndexOf("coordIndex", StringComparison.Ordinal);
        if (ptPos < 0 || ciPos < 0)
        {
            throw new FormatException("WRL: missing Coordinate point or coordIndex block.");
        }

        string ptBody = ExtractBracket(text, ptPos);
        string ciBody = ExtractBracket(text, ciPos);

        string[] ptToks = ptBody.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var builder = new PolyMeshBuilder(ptToks.Length / 3, 64);
        for (int i = 0; i + 2 < ptToks.Length; i += 3)
        {
            builder.AddVertex(new Vec3(
                double.Parse(ptToks[i], CultureInfo.InvariantCulture),
                double.Parse(ptToks[i + 1], CultureInfo.InvariantCulture),
                double.Parse(ptToks[i + 2], CultureInfo.InvariantCulture)));
        }

        string[] ciToks = ciBody.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var ring = new List<int>(8);
        foreach (string tok in ciToks)
        {
            int idx = int.Parse(tok, CultureInfo.InvariantCulture);
            if (idx < 0)
            {
                if (ring.Count >= 3) builder.AddFace([.. ring], 0);
                ring.Clear();
            }
            else
            {
                ring.Add(idx);
            }
        }

        if (ring.Count >= 3) builder.AddFace([.. ring], 0);
        return builder.Build();
    }

    private static string ExtractBracket(string text, int from)
    {
        int l = text.IndexOf('[', from);
        int r = l >= 0 ? text.IndexOf(']', l) : -1;
        return l >= 0 && r > l ? text[(l + 1)..r] : string.Empty;
    }
}
