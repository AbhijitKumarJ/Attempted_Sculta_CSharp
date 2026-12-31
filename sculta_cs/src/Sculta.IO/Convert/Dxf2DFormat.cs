using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sculta.Kernel.Sketch;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Convert;

/// <summary>Pure-C# DXF 3DFACE writer and 2D profile reader (extruded into watertight 3D).</summary>
internal static class Dxf2DFormat
{
    public static byte[] Export3DFace(PolyMesh mesh)
    {
        var sb = new StringBuilder();
        sb.Append("0\nSECTION\n2\nENTITIES\n");
        foreach (Face f in mesh.Faces)
        {
            for (int i = 1; i + 1 < f.VertexCount; i++)
            {
                Vec3 a = mesh.Vertices[f.VertexIndices[0]];
                Vec3 b = mesh.Vertices[f.VertexIndices[i]];
                Vec3 c = mesh.Vertices[f.VertexIndices[i + 1]];
                sb.Append("0\n3DFACE\n8\n0\n");
                sb.Append(CultureInfo.InvariantCulture, $"10\n{a.X:G12}\n20\n{a.Y:G12}\n30\n{a.Z:G12}\n");
                sb.Append(CultureInfo.InvariantCulture, $"11\n{b.X:G12}\n21\n{b.Y:G12}\n31\n{b.Z:G12}\n");
                sb.Append(CultureInfo.InvariantCulture, $"12\n{c.X:G12}\n22\n{c.Y:G12}\n32\n{c.Z:G12}\n");
                sb.Append(CultureInfo.InvariantCulture, $"13\n{c.X:G12}\n23\n{c.Y:G12}\n33\n{c.Z:G12}\n");
            }
        }
        sb.Append("0\nENDSEC\n0\nEOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    public static PolyMesh ImportExtruded(ReadOnlySpan<byte> data, double height)
    {
        string[] lines = Encoding.UTF8.GetString(data).Split('\n', StringSplitOptions.TrimEntries);
        var loops = new List<IReadOnlyList<Pt2>>();
        int i = 0;

        while (i + 1 < lines.Length)
        {
            string code = lines[i];
            string val = lines[i + 1];
            i += 2;

            if (code == "0" && val == "LWPOLYLINE")
            {
                var pts = new List<Pt2>();
                double? curX = null;
                while (i + 1 < lines.Length && lines[i] != "0")
                {
                    string c = lines[i];
                    string v = lines[i + 1];
                    i += 2;
                    if (c == "10") curX = double.Parse(v, CultureInfo.InvariantCulture);
                    else if (c == "20" && curX.HasValue)
                    {
                        pts.Add(new Pt2(curX.Value, double.Parse(v, CultureInfo.InvariantCulture)));
                        curX = null;
                    }
                }

                if (pts.Count >= 3) loops.Add(pts);
            }
            else if (code == "0" && val == "CIRCLE")
            {
                double cx = 0.0, cy = 0.0, r = 0.0;
                while (i + 1 < lines.Length && lines[i] != "0")
                {
                    string c = lines[i];
                    string v = lines[i + 1];
                    i += 2;
                    if (c == "10") cx = double.Parse(v, CultureInfo.InvariantCulture);
                    else if (c == "20") cy = double.Parse(v, CultureInfo.InvariantCulture);
                    else if (c == "40") r = double.Parse(v, CultureInfo.InvariantCulture);
                }

                if (r > 1e-6) loops.Add(Sketch2D.Circle(r, new Pt2(cx, cy), 32));
            }
        }

        if (loops.Count == 0)
        {
            throw new FormatException("DXF: no supported closed 2D profiles (LWPOLYLINE/CIRCLE) found.");
        }

        return Sketch2D.ExtrudeRegion(loops, 0.0, height);
    }
}
