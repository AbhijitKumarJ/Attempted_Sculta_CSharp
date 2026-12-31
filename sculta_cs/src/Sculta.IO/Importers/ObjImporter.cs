using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Importers;

public static class ObjImporter
{
    public static PolyMesh ImportBytes(ReadOnlySpan<byte> data, MeshImportOptions? options = null)
    {
        MeshImportOptions opts = options ?? MeshImportOptions.Default;
        ImportLimits.ValidateByteLength(data.Length, "OBJ");

        string text = Encoding.UTF8.GetString(data);
        bool yup = opts.Yup ?? false; // OBJ has no standard axis flag; default preserves native coordinates

        var vertices = new List<Vec3>();
        var uvs = new List<(double U, double V)>();
        var faces = new List<ImportedFace>();

        using var reader = new StringReader(text);
        string? rawLine;
        int lineNum = 0;
        var logical = new StringBuilder();
        bool continuing = false;
        int logicalStartLine = 0;

        while ((rawLine = reader.ReadLine()) is not null)
        {
            lineNum++;

            // Strip inline comments before checking for line continuation so a
            // trailing backslash inside a comment does not swallow the next record.
            int hashIdx = rawLine.IndexOf('#', StringComparison.Ordinal);
            ReadOnlySpan<char> noComment = hashIdx >= 0
                ? rawLine.AsSpan(0, hashIdx)
                : rawLine.AsSpan();

            if (!continuing)
            {
                logicalStartLine = lineNum;
            }

            ReadOnlySpan<char> trimmedEnd = noComment.TrimEnd();
            if (trimmedEnd.EndsWith('\\'))
            {
                if (logical.Length > 0)
                {
                    logical.Append(' ');
                }

                logical.Append(trimmedEnd[..^1]);
                continuing = true;
                continue;
            }

            if (continuing)
            {
                if (logical.Length > 0)
                {
                    logical.Append(' ');
                }

                logical.Append(noComment);
                continuing = false;
            }
            else
            {
                logical.Clear();
                logical.Append(noComment);
            }

            string record = logical.ToString();
            logical.Clear();
            ReadOnlySpan<char> line = record.AsSpan().Trim();
            if (line.IsEmpty)
            {
                continue;
            }

            if (line.Length >= 2 && line[0] == 'v' && char.IsWhiteSpace(line[1]))
            {
                string[] parts = record.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 4 ||
                    !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                    !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                    !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
                {
                    throw new InvalidDataException($"Invalid OBJ vertex on line {logicalStartLine}.");
                }

                Vec3 v = new(x, y, z);
                if (yup)
                {
                    v = ImportRepairHelper.ConvertFromYup(v);
                }

                vertices.Add(v);
            }
            else if (line.Length >= 3 && line[0] == 'v' && line[1] == 't' && char.IsWhiteSpace(line[2]))
            {
                string[] parts = record.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double u) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                {
                    uvs.Add((u, v));
                }
            }
            else if (line.Length >= 2 && line[0] == 'f' && char.IsWhiteSpace(line[1]))
            {
                string[] parts = record.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 4)
                {
                    continue;
                }

                ImportLimits.ValidateFaceCount(faces.Count + 1, "OBJ");

                int n = parts.Length - 1;
                var faceVerts = new int[n];
                (double U, double V)[]? faceUvs = null;
                bool allHaveUvs = true;

                for (int k = 0; k < n; k++)
                {
                    string token = parts[k + 1];
                    int slash1 = token.IndexOf('/');
                    ReadOnlySpan<char> vSpan = slash1 >= 0 ? token.AsSpan(0, slash1) : token.AsSpan();

                    if (!int.TryParse(vSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out int vIdx) || vIdx == 0)
                    {
                        throw new InvalidDataException($"Invalid OBJ face vertex index '{token}' on line {logicalStartLine}.");
                    }

                    int resolvedV = vIdx > 0 ? vIdx - 1 : vertices.Count + vIdx;
                    if ((uint)resolvedV >= (uint)vertices.Count)
                    {
                        throw new InvalidDataException($"OBJ face vertex index {vIdx} out of range on line {logicalStartLine}.");
                    }

                    faceVerts[k] = resolvedV;

                    if (slash1 >= 0)
                    {
                        int slash2 = token.IndexOf('/', slash1 + 1);
                        ReadOnlySpan<char> vtSpan = slash2 >= 0
                            ? token.AsSpan(slash1 + 1, slash2 - slash1 - 1)
                            : token.AsSpan(slash1 + 1);

                        if (!vtSpan.IsEmpty &&
                            int.TryParse(vtSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out int vtIdx) &&
                            vtIdx != 0)
                        {
                            int resolvedVt = vtIdx > 0 ? vtIdx - 1 : uvs.Count + vtIdx;
                            if ((uint)resolvedVt < (uint)uvs.Count)
                            {
                                faceUvs ??= new (double U, double V)[n];
                                faceUvs[k] = uvs[resolvedVt];
                            }
                            else
                            {
                                allHaveUvs = false;
                            }
                        }
                        else
                        {
                            allHaveUvs = false;
                        }
                    }
                    else
                    {
                        allHaveUvs = false;
                    }
                }

                faces.Add(new ImportedFace(faceVerts, MaterialId: 0, SmoothGroup: 0, allHaveUvs ? faceUvs : null));
            }
        }

        if (continuing)
        {
            throw new InvalidDataException($"Unfinished OBJ line continuation at line {logicalStartLine}.");
        }

        return ImportRepairHelper.FinalizeImportedMesh(vertices, faces, materials: null, opts, "OBJ");
    }
}

