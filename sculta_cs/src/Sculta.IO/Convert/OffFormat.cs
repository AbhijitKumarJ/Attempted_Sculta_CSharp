using System;
using System.Globalization;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Convert;

/// <summary>Pure-C# OFF/COFF reader and writer.</summary>
internal static class OffFormat
{
    public static byte[] Export(PolyMesh mesh)
    {
        var sb = new StringBuilder();
        sb.Append("OFF\n");
        sb.Append(CultureInfo.InvariantCulture, $"{mesh.Vertices.Length} {mesh.Faces.Length} 0\n");
        foreach (Vec3 v in mesh.Vertices)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{v.X:G12} {v.Y:G12} {v.Z:G12}\n");
        }

        foreach (Face f in mesh.Faces)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{f.VertexCount}");
            foreach (int vi in f.VertexIndices)
            {
                sb.Append(' ').Append(vi.ToString(CultureInfo.InvariantCulture));
            }

            sb.Append('\n');
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static PolyMesh Import(ReadOnlySpan<byte> data)
    {
        string text = Encoding.UTF8.GetString(data);
        string[] rawLines = text.Split('\n');
        int idx = 0;

        string? NextLine()
        {
            while (idx < rawLines.Length)
            {
                string line = rawLines[idx++].Trim();
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line[..hash].Trim();
                if (line.Length > 0) return line;
            }

            return null;
        }

        string? header = NextLine() ?? throw new FormatException("OFF: empty file.");
        string countsLine;
        if (header.StartsWith("OFF", StringComparison.Ordinal) ||
            header.StartsWith("COFF", StringComparison.Ordinal) ||
            header.StartsWith("NOFF", StringComparison.Ordinal))
        {
            string[] hp = header.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            countsLine = hp.Length >= 4
                ? $"{hp[1]} {hp[2]} {hp[3]}"
                : (NextLine() ?? throw new FormatException("OFF: missing counts line."));
        }
        else
        {
            countsLine = header;
        }

        string[] cp = countsLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (cp.Length < 2) throw new FormatException("OFF: invalid counts line.");
        int nv = int.Parse(cp[0], CultureInfo.InvariantCulture);
        int nf = int.Parse(cp[1], CultureInfo.InvariantCulture);

        var builder = new PolyMeshBuilder(nv, nf);
        for (int i = 0; i < nv; i++)
        {
            string line = NextLine() ?? throw new FormatException("OFF: truncated vertex list.");
            string[] p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 3) throw new FormatException("OFF: invalid vertex line.");
            builder.AddVertex(new Vec3(
                double.Parse(p[0], CultureInfo.InvariantCulture),
                double.Parse(p[1], CultureInfo.InvariantCulture),
                double.Parse(p[2], CultureInfo.InvariantCulture)));
        }

        for (int i = 0; i < nf; i++)
        {
            string line = NextLine() ?? throw new FormatException("OFF: truncated face list.");
            string[] p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 4) continue;
            int n = int.Parse(p[0], CultureInfo.InvariantCulture);
            if (n < 3 || p.Length < n + 1) continue;
            int[] fv = new int[n];
            for (int k = 0; k < n; k++) fv[k] = int.Parse(p[k + 1], CultureInfo.InvariantCulture);
            builder.AddFace(fv, 0);
        }

        return builder.Build();
    }
}
