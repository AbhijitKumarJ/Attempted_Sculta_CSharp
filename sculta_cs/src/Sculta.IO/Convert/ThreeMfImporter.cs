using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Sculta.Kernel.Codecs;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Convert;

/// <summary>Pure-C# OPC ZIP 3MF importer reading model/@unit and object meshes.</summary>
internal static class ThreeMfImporter
{
    public static (List<(string Name, PolyMesh Mesh)> Parts, LengthUnit Unit) Import(byte[] zipBytes)
    {
        var entries = BinaryCodecs.ReadZipEntries(zipBytes);
        byte[]? modelBytes = entries
            .FirstOrDefault(kv => kv.Key.EndsWith(".model", StringComparison.OrdinalIgnoreCase))
            .Value;
        if (modelBytes is null)
        {
            throw new InvalidOperationException("3MF: archive does not contain a .model file.");
        }

        XDocument doc = XDocument.Parse(Encoding.UTF8.GetString(modelBytes));
        XElement? root = doc.Root;
        LengthUnit unit = LengthUnit.Millimeter;
        string? unitAttr = (string?)root?.Attribute("unit");
        if (!string.IsNullOrWhiteSpace(unitAttr) && LengthUnitExtensions.TryParse(unitAttr, out LengthUnit parsed))
        {
            unit = parsed;
        }

        var parts = new List<(string Name, PolyMesh Mesh)>();
        foreach (XElement obj in doc.Descendants().Where(e => e.Name.LocalName == "object"))
        {
            XElement? meshEl = obj.Elements().FirstOrDefault(e => e.Name.LocalName == "mesh");
            if (meshEl is null) continue;
            string name = (string?)obj.Attribute("name") ?? $"part_{(string?)obj.Attribute("id") ?? parts.Count.ToString(CultureInfo.InvariantCulture)}";

            var builder = new PolyMeshBuilder();
            foreach (XElement vEl in meshEl.Descendants().Where(e => e.Name.LocalName == "vertex"))
            {
                double x = double.Parse((string)vEl.Attribute("x")!, CultureInfo.InvariantCulture);
                double y = double.Parse((string)vEl.Attribute("y")!, CultureInfo.InvariantCulture);
                double z = double.Parse((string)vEl.Attribute("z")!, CultureInfo.InvariantCulture);
                builder.AddVertex(new Vec3(x, y, z));
            }

            foreach (XElement tEl in meshEl.Descendants().Where(e => e.Name.LocalName == "triangle"))
            {
                int v1 = int.Parse((string)tEl.Attribute("v1")!, CultureInfo.InvariantCulture);
                int v2 = int.Parse((string)tEl.Attribute("v2")!, CultureInfo.InvariantCulture);
                int v3 = int.Parse((string)tEl.Attribute("v3")!, CultureInfo.InvariantCulture);
                builder.AddFace([v1, v2, v3], 0);
            }

            if (builder.FaceCount > 0) parts.Add((name, builder.Build()));
        }

        return (parts, unit);
    }
}
