using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Kernel.Operations.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives.Builders;

/// <summary>
/// Watertight 5x7 block-stroke extruded typography. Contiguous horizontal pixel
/// runs merge into disjoint bars with a small inter-row gap, so adjacent rows
/// never create non-manifold edges.
/// </summary>
internal static class Text3DBuilder
{
    public static PolyMesh Build(string text, double height, double depth, uint opId)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("text3d requires non-empty text.", nameof(text));
        }

        if (text.Length > 64)
        {
            throw new ArgumentException("text3d exceeds maximum of 64 characters.", nameof(text));
        }

        if (!double.IsFinite(height) || !double.IsFinite(depth) || height <= 1e-5 || depth <= 1e-5)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "text3d height and depth must be positive.");
        }

        var unsupported = new List<char>();
        foreach (char ch in text)
        {
            if (ch != ' ' && !TryGetGlyph(ch, out _) && !unsupported.Contains(ch))
            {
                unsupported.Add(ch);
            }
        }

        if (unsupported.Count > 0)
        {
            var names = new string[unsupported.Count];
            for (int i = 0; i < unsupported.Count; i++)
            {
                names[i] = string.Create(CultureInfo.InvariantCulture, $"'{unsupported[i]}'");
            }

            throw new ArgumentException(
                $"text3d: unsupported character(s) {string.Join(" ", names)} " +
                "(built-in font supports A-Z, 0-9, space, and - . _ : only).",
                nameof(text));
        }

        double cell = height / 7.0;
        double pitchX = cell * 6.0;
        double totalW = (text.Length * pitchX) - cell;
        double xOff = -0.5 * totalW;
        double yOff = -0.5 * height;
        double gap = cell * 0.04;

        var builder = new PolyMeshBuilder(vertexCapacity: text.Length * 48, faceCapacity: text.Length * 36);
        int barCount = 0;

        for (int ci = 0; ci < text.Length; ci++)
        {
            char ch = text[ci];
            if (ch == ' ' || !TryGetGlyph(ch, out ReadOnlySpan<byte> rows))
            {
                continue;
            }

            double gx = xOff + (ci * pitchX);
            for (int ry = 0; ry < 7; ry++)
            {
                byte bits = rows[ry];
                int col = 0;
                while (col < 5)
                {
                    if (((bits >> (4 - col)) & 1) == 0)
                    {
                        col++;
                        continue;
                    }

                    int start = col;
                    while (col < 5 && (((bits >> (4 - col)) & 1) != 0))
                    {
                        col++;
                    }

                    double runW = ((col - start) * cell) - gap;
                    double barH = cell - gap;
                    double cx = gx + ((start + (0.5 * (col - start))) * cell);
                    double cy = yOff + (((6 - ry) + 0.5) * cell);

                    PolyMesh bar = BoxBuilder.Build(runW, barH, depth, opId)
                        .Translate(new Vec3(cx, cy, depth * 0.5));
                    MeshBuilderHelpers.AppendMeshWithExtraTag(builder, bar, "text");
                    barCount++;
                }
            }
        }

        if (barCount == 0)
        {
            throw new InvalidOperationException("text3d produced no visible glyphs.");
        }

        return builder.Build();
    }

    private static bool TryGetGlyph(char ch, out ReadOnlySpan<byte> rows)
    {
        rows = char.ToUpperInvariant(ch) switch
        {
            'A' => [0b01110, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001],
            'B' => [0b11110, 0b10001, 0b10001, 0b11110, 0b10001, 0b10001, 0b11110],
            'C' => [0b01111, 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b01111],
            'D' => [0b11110, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b11110],
            'E' => [0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b11111],
            'F' => [0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b10000],
            'G' => [0b01111, 0b10000, 0b10000, 0b10111, 0b10001, 0b10001, 0b01110],
            'H' => [0b10001, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001],
            'I' => [0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b11111],
            'J' => [0b00111, 0b00010, 0b00010, 0b00010, 0b10010, 0b10010, 0b01100],
            'K' => [0b10001, 0b10010, 0b10100, 0b11000, 0b10100, 0b10010, 0b10001],
            'L' => [0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b11111],
            'M' => [0b10001, 0b11011, 0b10101, 0b10101, 0b10001, 0b10001, 0b10001],
            'N' => [0b10001, 0b11001, 0b10101, 0b10011, 0b10001, 0b10001, 0b10001],
            'O' => [0b01110, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01110],
            'P' => [0b11110, 0b10001, 0b10001, 0b11110, 0b10000, 0b10000, 0b10000],
            'Q' => [0b01110, 0b10001, 0b10001, 0b10001, 0b10101, 0b10010, 0b01101],
            'R' => [0b11110, 0b10001, 0b10001, 0b11110, 0b10100, 0b10010, 0b10001],
            'S' => [0b01111, 0b10000, 0b10000, 0b01110, 0b00001, 0b00001, 0b11110],
            'T' => [0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100],
            'U' => [0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01110],
            'V' => [0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01010, 0b00100],
            'W' => [0b10001, 0b10001, 0b10001, 0b10101, 0b10101, 0b11011, 0b10001],
            'X' => [0b10001, 0b10001, 0b01010, 0b00100, 0b01010, 0b10001, 0b10001],
            'Y' => [0b10001, 0b10001, 0b01010, 0b00100, 0b00100, 0b00100, 0b00100],
            'Z' => [0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b10000, 0b11111],
            '0' => [0b01110, 0b10001, 0b10011, 0b10101, 0b11001, 0b10001, 0b01110],
            '1' => [0b00100, 0b01100, 0b00100, 0b00100, 0b00100, 0b00100, 0b01110],
            '2' => [0b01110, 0b10001, 0b00001, 0b00110, 0b01000, 0b10000, 0b11111],
            '3' => [0b11110, 0b00001, 0b00001, 0b01110, 0b00001, 0b00001, 0b11110],
            '4' => [0b10010, 0b10010, 0b10010, 0b11111, 0b00010, 0b00010, 0b00010],
            '5' => [0b11111, 0b10000, 0b11110, 0b00001, 0b00001, 0b10001, 0b01110],
            '6' => [0b01110, 0b10000, 0b11110, 0b10001, 0b10001, 0b10001, 0b01110],
            '7' => [0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b01000, 0b01000],
            '8' => [0b01110, 0b10001, 0b10001, 0b01110, 0b10001, 0b10001, 0b01110],
            '9' => [0b01110, 0b10001, 0b10001, 0b01111, 0b00001, 0b00001, 0b01110],
            '-' => [0b00000, 0b00000, 0b00000, 0b11111, 0b00000, 0b00000, 0b00000],
            '.' => [0b00000, 0b00000, 0b00000, 0b00000, 0b00000, 0b01100, 0b01100],
            '_' => [0b00000, 0b00000, 0b00000, 0b00000, 0b00000, 0b00000, 0b11111],
            ':' => [0b00000, 0b00100, 0b00100, 0b00000, 0b00100, 0b00100, 0b00000],
            _ => default
        };
        return !rows.IsEmpty;
    }
}
