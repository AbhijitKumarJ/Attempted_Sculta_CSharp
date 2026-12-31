using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Linq;
using Sculta.IO.Exporters;
using Sculta.IO.Importers;
using Sculta.Kernel.Codecs;
using Sculta.Kernel.Sketch;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Convert;

/// <summary>Pure-C# glTF 2.0 (.gltf with embedded data: URI) wrapper over GlbExporter/GlbImporter.</summary>
internal static class GltfJsonFormat
{
    public static byte[] Export(IReadOnlyList<SceneExportNode> nodes, LengthUnit unit, GlbSceneOptions? options = null)
    {
        byte[] glb = GlbExporter.ExportSceneBytes(nodes, unit, options);
        uint jsonLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12, 4));
        string jsonText = Encoding.UTF8.GetString(glb, 20, (int)jsonLen).TrimEnd(' ', '\0');
        int binChunkStart = 20 + (int)jsonLen;
        if (binChunkStart + 8 > glb.Length)
        {
            return Encoding.UTF8.GetBytes(jsonText);
        }

        uint binLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(binChunkStart, 4));
        string b64 = BinaryCodecs.Base64Encode(glb.AsSpan(binChunkStart + 8, (int)binLen));
        string dataUri = $"data:application/octet-stream;base64,{b64}";
        string marker = $"\"byteLength\":{binLen}";
        string withUri = jsonText.Replace(
            marker,
            $"\"uri\":\"{dataUri}\",\"byteLength\":{binLen}",
            StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(withUri);
    }

    public static PolyMesh Import(ReadOnlySpan<byte> data)
    {
        string jsonText = Encoding.UTF8.GetString(data);
        using var doc = System.Text.Json.JsonDocument.Parse(jsonText);
        var buffers = doc.RootElement.GetProperty("buffers");
        string uri = buffers[0].GetProperty("uri").GetString()
            ?? throw new FormatException("glTF: external buffers are not supported; embed as data URI.");
        int comma = uri.IndexOf(',');
        if (!uri.StartsWith("data:", StringComparison.Ordinal) || comma < 0)
        {
            throw new FormatException("glTF: expected embedded base64 data URI buffer.");
        }

        byte[] binBytes = BinaryCodecs.Base64Decode(uri.AsSpan(comma + 1), ImportLimits.MaxImportBytes);
        string strippedJson = jsonText.Replace($"\"uri\":\"{uri}\",", string.Empty, StringComparison.Ordinal)
                                      .Replace($",\"uri\":\"{uri}\"", string.Empty, StringComparison.Ordinal);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(strippedJson);
        int jsonPad = (4 - (jsonBytes.Length % 4)) % 4;
        int binPad = (4 - (binBytes.Length % 4)) % 4;
        int total = 12 + 8 + jsonBytes.Length + jsonPad + 8 + binBytes.Length + binPad;

        using var ms = new MemoryStream(total);
        using var bw = new BinaryWriter(ms);
        bw.Write(0x46546C67u);
        bw.Write(2u);
        bw.Write((uint)total);
        bw.Write((uint)(jsonBytes.Length + jsonPad));
        bw.Write(0x4E4F534Au);
        bw.Write(jsonBytes);
        for (int i = 0; i < jsonPad; i++) bw.Write((byte)0x20);
        bw.Write((uint)(binBytes.Length + binPad));
        bw.Write(0x004E4942u);
        bw.Write(binBytes);
        for (int i = 0; i < binPad; i++) bw.Write((byte)0);
        return GlbImporter.ImportBytes(ms.ToArray());
    }
}

/// <summary>Pure-C# 2D SVG profile reader extruded into watertight 3D.</summary>
internal static class Svg2DFormat
{
    public static PolyMesh ImportExtruded(ReadOnlySpan<byte> data, double height)
    {
        XDocument doc = XDocument.Parse(Encoding.UTF8.GetString(data));
        var loops = new List<IReadOnlyList<Pt2>>();
        foreach (XElement el in doc.Descendants())
        {
            string tag = el.Name.LocalName;
            if (tag == "rect")
            {
                double x = AttrDouble(el, "x", 0.0);
                double y = AttrDouble(el, "y", 0.0);
                double w = AttrDouble(el, "width", 0.0);
                double h = AttrDouble(el, "height", 0.0);
                if (w > 1e-6 && h > 1e-6) loops.Add(Sketch2D.Rect(w, h, new Pt2(x + (w * 0.5), y + (h * 0.5))));
            }
            else if (tag == "circle")
            {
                double cx = AttrDouble(el, "cx", 0.0);
                double cy = AttrDouble(el, "cy", 0.0);
                double r = AttrDouble(el, "r", 0.0);
                if (r > 1e-6) loops.Add(Sketch2D.Circle(r, new Pt2(cx, cy), 32));
            }
            else if (tag is "polygon" or "polyline")
            {
                string? ptsAttr = (string?)el.Attribute("points");
                if (string.IsNullOrWhiteSpace(ptsAttr)) continue;
                string[] toks = ptsAttr.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                var pts = new List<Pt2>(toks.Length / 2);
                for (int i = 0; i + 1 < toks.Length; i += 2)
                {
                    pts.Add(new Pt2(
                        double.Parse(toks[i], CultureInfo.InvariantCulture),
                        double.Parse(toks[i + 1], CultureInfo.InvariantCulture)));
                }
                if (pts.Count >= 3) loops.Add(pts);
            }
        }

        if (loops.Count == 0)
        {
            throw new FormatException("SVG: no closed <rect>/<circle>/<polygon>/<polyline> profiles found.");
        }

        return Sketch2D.ExtrudeRegion(loops, 0.0, height);
    }

    private static double AttrDouble(XElement el, string name, double def)
    {
        string? s = (string?)el.Attribute(name);
        return !string.IsNullOrWhiteSpace(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            ? v
            : def;
    }
}
