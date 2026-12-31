using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security;
using System.Text;
using Sculta.IO.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.IO.Exporters;

public static class ThreeMfExporter
{
    private const string ContentTypesXml =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
          <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
          <Default Extension="model" ContentType="application/vnd.ms-package.3dmanufacturing-3dmodel+xml"/>
        </Types>
        """;

    private const string RelsXml =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Target="/3D/3dmodel.model" Id="rel0" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel"/>
        </Relationships>
        """;

    public static byte[] ExportBytes(PolyMesh mesh, LengthUnit unit = LengthUnit.Meter)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw new InvalidOperationException("Cannot export empty mesh to 3MF.");
        }

        return ExportSceneBytes([("sculta_part", mesh)], unit);
    }

    public static byte[] ExportSceneBytes(
        IReadOnlyList<(string Name, PolyMesh Mesh)> parts,
        LengthUnit unit = LengthUnit.Meter)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0)
        {
            throw new InvalidOperationException("Cannot export empty scene to 3MF.");
        }

        string unitAttr = unit switch
        {
            LengthUnit.Micrometer => "micron",
            LengthUnit.Millimeter => "millimeter",
            LengthUnit.Centimeter => "centimeter",
            LengthUnit.Meter => "meter",
            LengthUnit.Inch => "inch",
            LengthUnit.Foot => "foot",
            _ => "meter",
        };

        var sb = new StringBuilder(4096);
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append(CultureInfo.InvariantCulture, $"<model unit=\"{unitAttr}\" xml:lang=\"en-US\" xmlns=\"http://schemas.microsoft.com/3dmanufacturing/core/2015/02\">\n");
        sb.Append("  <resources>\n");

        var objectIds = new List<int>(parts.Count);
        int nextObjId = 1;

        for (int pi = 0; pi < parts.Count; pi++)
        {
            (string rawName, PolyMesh mesh) = parts[pi];
            if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
            {
                continue;
            }

            int objId = nextObjId++;
            objectIds.Add(objId);
            string escapedName = SecurityElement.Escape(string.IsNullOrWhiteSpace(rawName) ? $"part_{objId}" : rawName) ?? $"part_{objId}";

            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"    <object id=\"{objId}\" name=\"{escapedName}\" type=\"model\">\n"));
            sb.Append("      <mesh>\n");
            sb.Append("        <vertices>\n");
            for (int vi = 0; vi < mesh.Vertices.Length; vi++)
            {
                Vec3 v = mesh.Vertices[vi];
                sb.Append(string.Create(CultureInfo.InvariantCulture,
                    $"          <vertex x=\"{v.X:G17}\" y=\"{v.Y:G17}\" z=\"{v.Z:G17}\"/>\n"));
            }

            sb.Append("        </vertices>\n");
            sb.Append("        <triangles>\n");
            for (int fi = 0; fi < mesh.Faces.Length; fi++)
            {
                var tris = mesh.TriangulateFace(fi);
                for (int ti = 0; ti < tris.Length; ti++)
                {
                    (int a, int b, int c) = tris[ti];
                    sb.Append(string.Create(CultureInfo.InvariantCulture,
                        $"          <triangle v1=\"{a}\" v2=\"{b}\" v3=\"{c}\"/>\n"));
                }
            }

            sb.Append("        </triangles>\n");
            sb.Append("      </mesh>\n");
            sb.Append("    </object>\n");
        }

        if (objectIds.Count == 0)
        {
            throw new InvalidOperationException("Scene had no non-empty meshes to export to 3MF.");
        }

        sb.Append("  </resources>\n");
        sb.Append("  <build>\n");
        for (int i = 0; i < objectIds.Count; i++)
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"    <item objectid=\"{objectIds[i]}\"/>\n"));
        }

        sb.Append("  </build>\n");
        sb.Append("</model>\n");

        var zip = new DeterministicZipWriter();
        zip.AddEntry("[Content_Types].xml", ContentTypesXml);
        zip.AddEntry("_rels/.rels", RelsXml);
        zip.AddEntry("3D/3dmodel.model", sb.ToString());
        return zip.ToArray();
    }
}

