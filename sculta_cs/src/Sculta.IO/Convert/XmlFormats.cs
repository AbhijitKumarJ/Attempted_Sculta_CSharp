using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Sculta.Kernel.Codecs;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Convert;

/// <summary>Pure-C# XML 3D format readers/writers: Collada (.dae), AMF (.amf), and X3D (.x3d).</summary>
internal static class XmlFormats
{
    public static byte[] ExportAmf(IReadOnlyList<(string Name, PolyMesh Mesh)> parts, LengthUnit unit)
    {
        string unitName = unit switch
        {
            LengthUnit.Millimeter => "millimeter",
            LengthUnit.Centimeter => "centimeter",
            LengthUnit.Micrometer => "micron",
            LengthUnit.Inch => "inch",
            LengthUnit.Foot => "feet",
            _ => "meter",
        };

        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<amf unit=\"{unitName}\" version=\"1.1\">\n");
        for (int idx = 0; idx < parts.Count; idx++)
        {
            var (name, mesh) = parts[idx];
            sb.Append(CultureInfo.InvariantCulture, $"  <object id=\"{idx + 1}\">\n    <metadata type=\"name\">{XmlEscape(name)}</metadata>\n    <mesh>\n      <vertices>\n");
            foreach (Vec3 v in mesh.Vertices)
            {
                sb.Append(CultureInfo.InvariantCulture, $"        <vertex><coordinates><x>{v.X:G12}</x><y>{v.Y:G12}</y><z>{v.Z:G12}</z></coordinates></vertex>\n");
            }
            sb.Append("      </vertices>\n      <volume>\n");
            foreach (Face f in mesh.Faces)
            {
                for (int i = 1; i + 1 < f.VertexCount; i++)
                {
                    sb.Append(CultureInfo.InvariantCulture, $"        <triangle><v1>{f.VertexIndices[0]}</v1><v2>{f.VertexIndices[i]}</v2><v3>{f.VertexIndices[i + 1]}</v3></triangle>\n");
                }
            }
            sb.Append("      </volume>\n    </mesh>\n  </object>\n");
        }
        sb.Append("</amf>\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static List<(string Name, PolyMesh Mesh)> ImportAmf(byte[] data)
    {
        string xml;
        if (data.Length >= 2 && data[0] == 0x50 && data[1] == 0x4B)
        {
            var entries = BinaryCodecs.ReadZipEntries(data);
            byte[]? amfEntry = entries.FirstOrDefault(kv => kv.Key.EndsWith(".amf", StringComparison.OrdinalIgnoreCase)).Value
                ?? entries.Values.FirstOrDefault()
                ?? throw new InvalidDataException("AMF ZIP archive is empty.");
            xml = Encoding.UTF8.GetString(amfEntry);
        }
        else
        {
            xml = Encoding.UTF8.GetString(data);
        }

        XDocument doc = XDocument.Parse(xml);
        var parts = new List<(string Name, PolyMesh Mesh)>();
        foreach (XElement obj in doc.Descendants().Where(e => e.Name.LocalName == "object"))
        {
            string name = obj.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata" && (string?)e.Attribute("type") == "name")?.Value
                ?? $"object_{parts.Count + 1}";
            XElement? meshEl = obj.Elements().FirstOrDefault(e => e.Name.LocalName == "mesh");
            if (meshEl is null) continue;
            var builder = new PolyMeshBuilder();
            foreach (XElement vEl in meshEl.Descendants().Where(e => e.Name.LocalName == "coordinates"))
            {
                double x = ParseDouble(vEl, "x");
                double y = ParseDouble(vEl, "y");
                double z = ParseDouble(vEl, "z");
                builder.AddVertex(new Vec3(x, y, z));
            }
            foreach (XElement tEl in meshEl.Descendants().Where(e => e.Name.LocalName == "triangle"))
            {
                int v1 = ParseInt(tEl, "v1");
                int v2 = ParseInt(tEl, "v2");
                int v3 = ParseInt(tEl, "v3");
                builder.AddFace([v1, v2, v3], 0);
            }
            parts.Add((name, builder.Build()));
        }

        return parts;
    }

    public static byte[] ExportX3d(IReadOnlyList<(string Name, PolyMesh Mesh)> parts)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        sb.Append("<X3D profile=\"Interchange\" version=\"3.3\">\n  <Scene>\n");
        foreach (var (name, mesh) in parts)
        {
            var coordIdx = new StringBuilder();
            foreach (Face f in mesh.Faces)
            {
                foreach (int vi in f.VertexIndices) coordIdx.Append(vi.ToString(CultureInfo.InvariantCulture)).Append(' ');
                coordIdx.Append("-1 ");
            }
            var pts = new StringBuilder();
            for (int i = 0; i < mesh.Vertices.Length; i++)
            {
                if (i > 0) pts.Append(' ');
                Vec3 v = mesh.Vertices[i];
                pts.Append(CultureInfo.InvariantCulture, $"{(float)v.X:G9} {(float)v.Y:G9} {(float)v.Z:G9}");
            }
            sb.Append(CultureInfo.InvariantCulture, $"    <Shape DEF=\"{XmlEscape(name)}\">\n      <IndexedFaceSet coordIndex=\"{coordIdx.ToString().TrimEnd()}\">\n        <Coordinate point=\"{pts}\"/>\n      </IndexedFaceSet>\n    </Shape>\n");
        }
        sb.Append("  </Scene>\n</X3D>\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static List<(string Name, PolyMesh Mesh)> ImportX3d(ReadOnlySpan<byte> data)
    {
        XDocument doc = XDocument.Parse(Encoding.UTF8.GetString(data));
        var parts = new List<(string Name, PolyMesh Mesh)>();
        foreach (XElement ifs in doc.Descendants().Where(e => e.Name.LocalName == "IndexedFaceSet"))
        {
            XElement? coord = ifs.Descendants().FirstOrDefault(e => e.Name.LocalName == "Coordinate");
            string? ptsAttr = (string?)coord?.Attribute("point");
            string? ciAttr = (string?)ifs.Attribute("coordIndex");
            if (string.IsNullOrWhiteSpace(ptsAttr) || string.IsNullOrWhiteSpace(ciAttr)) continue;

            string[] ptToks = ptsAttr.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var builder = new PolyMeshBuilder(ptToks.Length / 3, 64);
            for (int i = 0; i + 2 < ptToks.Length; i += 3)
            {
                builder.AddVertex(new Vec3(
                    double.Parse(ptToks[i], CultureInfo.InvariantCulture),
                    double.Parse(ptToks[i + 1], CultureInfo.InvariantCulture),
                    double.Parse(ptToks[i + 2], CultureInfo.InvariantCulture)));
            }

            string[] ciToks = ciAttr.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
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
            string name = (string?)ifs.Parent?.Attribute("DEF") ?? $"shape_{parts.Count}";
            parts.Add((name, builder.Build()));
        }

        return parts;
    }

    public static byte[] ExportDae(IReadOnlyList<(string Name, PolyMesh Mesh)> parts, LengthUnit unit)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
        sb.Append("<COLLADA xmlns=\"http://www.collada.org/2005/11/COLLADASchema\" version=\"1.4.1\">\n");
        sb.Append(CultureInfo.InvariantCulture, $"  <asset><unit name=\"{unit.ThreeMfName}\" meter=\"{unit.MetersPerUnit:G12}\"/><up_axis>Z_UP</up_axis></asset>\n");
        sb.Append("  <library_geometries>\n");
        for (int idx = 0; idx < parts.Count; idx++)
        {
            var (name, mesh) = parts[idx];
            string gid = $"geom_{idx}";
            var posStr = new StringBuilder();
            for (int i = 0; i < mesh.Vertices.Length; i++)
            {
                if (i > 0) posStr.Append(' ');
                Vec3 v = mesh.Vertices[i];
                posStr.Append(CultureInfo.InvariantCulture, $"{(float)v.X:G9} {(float)v.Y:G9} {(float)v.Z:G9}");
            }
            var triStr = new StringBuilder();
            int triCount = 0;
            foreach (Face f in mesh.Faces)
            {
                for (int i = 1; i + 1 < f.VertexCount; i++)
                {
                    if (triCount > 0) triStr.Append(' ');
                    triStr.Append(CultureInfo.InvariantCulture, $"{f.VertexIndices[0]} {f.VertexIndices[i]} {f.VertexIndices[i + 1]}");
                    triCount++;
                }
            }
            sb.Append(CultureInfo.InvariantCulture,
                $"    <geometry id=\"{gid}\" name=\"{XmlEscape(name)}\">\n      <mesh>\n        <source id=\"{gid}_pos\"><float_array id=\"{gid}_pos_arr\" count=\"{mesh.Vertices.Length * 3}\">{posStr}</float_array></source>\n        <vertices id=\"{gid}_verts\"><input semantic=\"POSITION\" source=\"#{gid}_pos\"/></vertices>\n        <triangles count=\"{triCount}\"><input semantic=\"VERTEX\" source=\"#{gid}_verts\" offset=\"0\"/><p>{triStr}</p></triangles>\n      </mesh>\n    </geometry>\n");
        }
        sb.Append("  </library_geometries>\n  <library_visual_scenes><visual_scene id=\"Scene\">\n");
        for (int idx = 0; idx < parts.Count; idx++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"    <node id=\"node_{idx}\" name=\"{XmlEscape(parts[idx].Name)}\"><instance_geometry url=\"#geom_{idx}\"/></node>\n");
        }
        sb.Append("  </visual_scene></library_visual_scenes>\n  <scene><instance_visual_scene url=\"#Scene\"/></scene>\n</COLLADA>\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static List<(string Name, PolyMesh Mesh)> ImportDae(ReadOnlySpan<byte> data)
    {
        XDocument doc = XDocument.Parse(Encoding.UTF8.GetString(data));
        var parts = new List<(string Name, PolyMesh Mesh)>();
        foreach (XElement geom in doc.Descendants().Where(e => e.Name.LocalName == "geometry"))
        {
            string name = (string?)geom.Attribute("name") ?? (string?)geom.Attribute("id") ?? $"geom_{parts.Count}";
            XElement? meshEl = geom.Elements().FirstOrDefault(e => e.Name.LocalName == "mesh");
            if (meshEl is null) continue;
            XElement? posArr = meshEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "float_array");
            if (posArr is null || string.IsNullOrWhiteSpace(posArr.Value)) continue;
            string[] ptToks = posArr.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var builder = new PolyMeshBuilder(ptToks.Length / 3, 64);
            for (int i = 0; i + 2 < ptToks.Length; i += 3)
            {
                builder.AddVertex(new Vec3(
                    double.Parse(ptToks[i], CultureInfo.InvariantCulture),
                    double.Parse(ptToks[i + 1], CultureInfo.InvariantCulture),
                    double.Parse(ptToks[i + 2], CultureInfo.InvariantCulture)));
            }

            foreach (XElement triEl in meshEl.Elements().Where(e => e.Name.LocalName == "triangles"))
            {
                int stride = triEl.Elements().Count(e => e.Name.LocalName == "input");
                if (stride < 1) stride = 1;
                XElement? pEl = triEl.Elements().FirstOrDefault(e => e.Name.LocalName == "p");
                if (pEl is null || string.IsNullOrWhiteSpace(pEl.Value)) continue;
                string[] toks = pEl.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i + (3 * stride) <= toks.Length; i += 3 * stride)
                {
                    int a = int.Parse(toks[i], CultureInfo.InvariantCulture);
                    int b = int.Parse(toks[i + stride], CultureInfo.InvariantCulture);
                    int c = int.Parse(toks[i + (2 * stride)], CultureInfo.InvariantCulture);
                    builder.AddFace([a, b, c], 0);
                }
            }

            if (builder.FaceCount > 0) parts.Add((name, builder.Build()));
        }

        return parts;
    }

    private static double ParseDouble(XElement parent, string name) =>
        double.Parse(parent.Elements().First(e => e.Name.LocalName == name).Value, CultureInfo.InvariantCulture);

    private static int ParseInt(XElement parent, string name) =>
        int.Parse(parent.Elements().First(e => e.Name.LocalName == name).Value, CultureInfo.InvariantCulture);

    private static string XmlEscape(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal)
         .Replace("<", "&lt;", StringComparison.Ordinal)
         .Replace(">", "&gt;", StringComparison.Ordinal)
         .Replace("\"", "&quot;", StringComparison.Ordinal);
}
