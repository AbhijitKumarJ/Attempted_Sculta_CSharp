using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Exporters;

public static class ObjExporter
{
    public static byte[] ExportBytes(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw new InvalidOperationException("Cannot export empty mesh to OBJ.");
        }

        var sb = new StringBuilder(mesh.Vertices.Length * 32 + mesh.Faces.Length * 20);
        sb.Append("# Exported by sculta-io 0.6.0\n");

        for (int vi = 0; vi < mesh.Vertices.Length; vi++)
        {
            Vec3 v = mesh.Vertices[vi];
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $"v {v.X:F6} {v.Y:F6} {v.Z:F6}\n"));
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            var verts = mesh.Faces[fi].VertexIndices;
            sb.Append('f');
            for (int k = 0; k < verts.Length; k++)
            {
                sb.Append(' ');
                sb.Append((verts[k] + 1).ToString(CultureInfo.InvariantCulture));
            }

            sb.Append('\n');
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static byte[] ExportSceneBytes(IReadOnlyList<(string Name, PolyMesh Mesh)> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0)
        {
            throw new InvalidOperationException("Cannot export empty scene to OBJ.");
        }

        int totalV = 0;
        int totalF = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            totalV += parts[i].Mesh.Vertices.Length;
            totalF += parts[i].Mesh.Faces.Length;
        }

        if (totalV == 0 || totalF == 0)
        {
            throw new InvalidOperationException("Scene had no non-empty meshes to export to OBJ.");
        }

        var sb = new StringBuilder(totalV * 32 + totalF * 20 + parts.Count * 24);
        sb.Append("# Exported by sculta-io 0.6.0 (multi-object scene)\n");

        int vOffset = 0;
        for (int pi = 0; pi < parts.Count; pi++)
        {
            (string rawName, PolyMesh mesh) = parts[pi];
            if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
            {
                continue;
            }

            string cleanName = SanitizeObjectName(rawName);
            sb.Append("o ");
            sb.Append(cleanName);
            sb.Append('\n');

            for (int vi = 0; vi < mesh.Vertices.Length; vi++)
            {
                Vec3 v = mesh.Vertices[vi];
                sb.Append(string.Create(CultureInfo.InvariantCulture,
                    $"v {v.X:F6} {v.Y:F6} {v.Z:F6}\n"));
            }

            for (int fi = 0; fi < mesh.Faces.Length; fi++)
            {
                var verts = mesh.Faces[fi].VertexIndices;
                sb.Append('f');
                for (int k = 0; k < verts.Length; k++)
                {
                    sb.Append(' ');
                    sb.Append((vOffset + verts[k] + 1).ToString(CultureInfo.InvariantCulture));
                }

                sb.Append('\n');
            }

            vOffset += mesh.Vertices.Length;
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static string SanitizeObjectName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "part";
        }

        Span<char> buf = name.Length <= 128 ? stackalloc char[name.Length] : new char[name.Length];
        for (int i = 0; i < name.Length; i++)
        {
            buf[i] = char.IsWhiteSpace(name[i]) ? '_' : name[i];
        }

        return new string(buf);
    }
}

