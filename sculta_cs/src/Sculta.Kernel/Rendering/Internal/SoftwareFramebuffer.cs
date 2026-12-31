using System;
using System.Runtime.CompilerServices;

namespace Sculta.Kernel.Rendering.Internal;

/// <summary>
/// RGB24 + float depth framebuffer with Sculta's studio gradient, branchless
/// 8-neighbour SSAO-lite, silhouette darkening, and 5x7 label font.
/// </summary>
internal sealed class SoftwareFramebuffer
{
    public const float DepthSentinel = 2.0f;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public byte[] Rgb { get; private set; } = [];
    public float[] Depth { get; private set; } = [];

    public void Reset(int width, int height)
    {
        Width = width;
        Height = height;

        int rgbLen = width * height * 3;
        if (Rgb.Length != rgbLen)
        {
            Rgb = new byte[rgbLen];
        }

        int depthLen = width * height;
        if (Depth.Length != depthLen)
        {
            Depth = new float[depthLen];
        }

        // Subtle studio vertical gradient matching sculta-core/src/render.rs.
        float invH = 1.0f / System.Math.Max(1, height);
        Span<byte> pat = stackalloc byte[24];

        for (int y = 0; y < height; y++)
        {
            float t = y * invH;
            byte r = (byte)(246.0f - (12.0f * t));
            byte g = (byte)(248.0f - (11.0f * t));
            byte b = (byte)(252.0f - (8.0f * t));

            for (int k = 0; k < 8; k++)
            {
                int o = k * 3;
                pat[o] = r;
                pat[o + 1] = g;
                pat[o + 2] = b;
            }

            Span<byte> row = Rgb.AsSpan(y * width * 3, width * 3);
            int pos = 0;
            while (pos + 24 <= row.Length)
            {
                pat.CopyTo(row.Slice(pos, 24));
                pos += 24;
            }

            while (pos + 3 <= row.Length)
            {
                row[pos] = r;
                row[pos + 1] = g;
                row[pos + 2] = b;
                pos += 3;
            }
        }

        Array.Fill(Depth, DepthSentinel);
    }

    /// <summary>
    /// Branchless screen-space ambient occlusion (cavity darkening) plus the
    /// outer/step depth silhouette pass.
    /// </summary>
    public void ApplySsaoAndSilhouettes(int vpX0, int vpY0, int vpX1, int vpY1)
    {
        int x0 = System.Math.Max(vpX0 + 1, 1);
        int x1 = System.Math.Min(vpX1 - 1, Width - 1);
        int y0 = System.Math.Max(vpY0 + 1, 1);
        int y1 = System.Math.Min(vpY1 - 1, Height - 1);
        if (x0 >= x1 || y0 >= y1)
        {
            return;
        }

        int w = Width;
        float[] zbuf = Depth;
        byte[] rgb = Rgb;

        for (int y = y0; y < y1; y++)
        {
            int prevOff = (y - 1) * w;
            int curOff = y * w;
            int nextOff = (y + 1) * w;
            int rgbRow = curOff * 3;

            for (int x = x0; x < x1; x++)
            {
                float z = zbuf[curOff + x];
                if (z > 1.5f)
                {
                    continue;
                }

                float n0 = zbuf[curOff + x - 1];
                float n1 = zbuf[curOff + x + 1];
                float n2 = zbuf[prevOff + x];
                float n3 = zbuf[nextOff + x];
                float n4 = zbuf[prevOff + x - 1];
                float n5 = zbuf[prevOff + x + 1];
                float n6 = zbuf[nextOff + x - 1];
                float n7 = zbuf[nextOff + x + 1];

                float maxN = Max4(Max4(n0, n1, n2, n3), n4, n5, System.Math.Max(n6, n7));
                float minN = Min4(Min4(n0, n1, n2, n3), n4, n5, System.Math.Min(n6, n7));
                float maxDz = z - minN;

                if (maxN > 1.5f || maxDz > 0.045f)
                {
                    // Outer silhouette or sharp depth step: crisp slate-blue contour blend.
                    int ci = rgbRow + (x * 3);
                    rgb[ci] = (byte)(((rgb[ci] * 3) + 150) >> 3);
                    rgb[ci + 1] = (byte)(((rgb[ci + 1] * 3) + 190) >> 3);
                    rgb[ci + 2] = (byte)(((rgb[ci + 2] * 3) + 260) >> 3);
                }
                else if (maxDz > 0.0025f)
                {
                    float occl = 0.0f;
                    float d;
                    if ((d = z - n0) > 0.0025f)
                    {
                        occl += d;
                    }

                    if ((d = z - n1) > 0.0025f)
                    {
                        occl += d;
                    }

                    if ((d = z - n2) > 0.0025f)
                    {
                        occl += d;
                    }

                    if ((d = z - n3) > 0.0025f)
                    {
                        occl += d;
                    }

                    if ((d = z - n4) > 0.0025f)
                    {
                        occl += d;
                    }

                    if ((d = z - n5) > 0.0025f)
                    {
                        occl += d;
                    }

                    if ((d = z - n6) > 0.0025f)
                    {
                        occl += d;
                    }

                    if ((d = z - n7) > 0.0025f)
                    {
                        occl += d;
                    }

                    float factor = 1.0f - System.Math.Min(occl * 2.8f, 0.32f);
                    int ci = rgbRow + (x * 3);
                    rgb[ci] = (byte)(rgb[ci] * factor);
                    rgb[ci + 1] = (byte)(rgb[ci + 1] * factor);
                    rgb[ci + 2] = (byte)(rgb[ci + 2] * factor);
                }
            }
        }
    }

    public void DrawDepthTestedLine(
        float x0, float y0, float z0,
        float x1, float y1, float z1,
        int vpX0, int vpY0, int vpX1, int vpY1,
        byte cr, byte cg, byte cb, float alpha)
    {
        float dx = x1 - x0;
        float dy = y1 - y0;
        float steps = System.Math.Max(MathF.Abs(dx), MathF.Abs(dy));
        if (steps < 0.5f)
        {
            return;
        }

        int n = System.Math.Min((int)MathF.Ceiling(steps), 4096);
        float invN = 1.0f / n;
        float sx = dx * invN;
        float sy = dy * invN;
        float sz = (z1 - z0) * invN;
        float oma = 1.0f - alpha;

        const float DepthBias = 0.0035f;

        for (int i = 0; i <= n; i++)
        {
            int px = (int)MathF.Round(x0 + (sx * i));
            int py = (int)MathF.Round(y0 + (sy * i));
            if (px < vpX0 || px >= vpX1 || py < vpY0 || py >= vpY1)
            {
                continue;
            }

            float z = z0 + (sz * i);
            int pIdx = (py * Width) + px;
            if (z <= Depth[pIdx] + DepthBias)
            {
                int ci = pIdx * 3;
                Rgb[ci] = (byte)((Rgb[ci] * oma) + (cr * alpha));
                Rgb[ci + 1] = (byte)((Rgb[ci + 1] * oma) + (cg * alpha));
                Rgb[ci + 2] = (byte)((Rgb[ci + 2] * oma) + (cb * alpha));
            }
        }
    }

    public void DrawQuadCrosshairs()
    {
        int midX = Width / 2;
        int midY = Height / 2;
        const byte lr = 204, lg = 210, lb = 220;

        for (int x = 0; x < Width; x++)
        {
            SetPixelUnchecked(x, midY, lr, lg, lb);
        }

        for (int y = 0; y < Height; y++)
        {
            SetPixelUnchecked(midX, y, lr, lg, lb);
        }
    }

    public void DrawLabel(int x0, int y0, ReadOnlySpan<char> text, int scale = 1)
    {
        const byte tr = 58, tg = 68, tb = 84;
        int cursorX = x0;

        for (int ci = 0; ci < text.Length; ci++)
        {
            ReadOnlySpan<byte> glyph = GetLabelGlyph(text[ci]);
            if (!glyph.IsEmpty)
            {
                for (int row = 0; row < 7; row++)
                {
                    byte bits = glyph[row];
                    for (int col = 0; col < 5; col++)
                    {
                        if (((bits >> (4 - col)) & 1) == 0)
                        {
                            continue;
                        }

                        for (int sy = 0; sy < scale; sy++)
                        {
                            for (int sx = 0; sx < scale; sx++)
                            {
                                int px = cursorX + (col * scale) + sx;
                                int py = y0 + (row * scale) + sy;
                                if ((uint)px < (uint)Width && (uint)py < (uint)Height)
                                {
                                    SetPixelUnchecked(px, py, tr, tg, tb);
                                }
                            }
                        }
                    }
                }
            }

            cursorX += 6 * scale;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SetPixelUnchecked(int x, int y, byte r, byte g, byte b)
    {
        int ci = ((y * Width) + x) * 3;
        Rgb[ci] = r;
        Rgb[ci + 1] = g;
        Rgb[ci + 2] = b;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Max4(float a, float b, float c, float d) =>
        System.Math.Max(System.Math.Max(a, b), System.Math.Max(c, d));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Min4(float a, float b, float c, float d) =>
        System.Math.Min(System.Math.Min(a, b), System.Math.Min(c, d));

    private static ReadOnlySpan<byte> GetLabelGlyph(char ch) => char.ToUpperInvariant(ch) switch
    {
        'A' => [0b01110, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001],
        'B' => [0b11110, 0b10001, 0b10001, 0b11110, 0b10001, 0b10001, 0b11110],
        'C' => [0b01111, 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b01111],
        'E' => [0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b11111],
        'F' => [0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b10000],
        'G' => [0b01111, 0b10000, 0b10000, 0b10111, 0b10001, 0b10001, 0b01110],
        'H' => [0b10001, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001],
        'I' => [0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b11111],
        'K' => [0b10001, 0b10010, 0b10100, 0b11000, 0b10100, 0b10010, 0b10001],
        'L' => [0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b11111],
        'N' => [0b10001, 0b11001, 0b10101, 0b10011, 0b10001, 0b10001, 0b10001],
        'O' => [0b01110, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01110],
        'P' => [0b11110, 0b10001, 0b10001, 0b11110, 0b10000, 0b10000, 0b10000],
        'R' => [0b11110, 0b10001, 0b10001, 0b11110, 0b10100, 0b10010, 0b10001],
        'S' => [0b01111, 0b10000, 0b10000, 0b01110, 0b00001, 0b00001, 0b11110],
        'T' => [0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100],
        '(' => [0b00010, 0b00100, 0b01000, 0b01000, 0b01000, 0b00100, 0b00010],
        ')' => [0b01000, 0b00100, 0b00010, 0b00010, 0b00010, 0b00100, 0b01000],
        '+' => [0b00000, 0b00100, 0b00100, 0b11111, 0b00100, 0b00100, 0b00000],
        '-' => [0b00000, 0b00000, 0b00000, 0b11111, 0b00000, 0b00000, 0b00000],
        '/' => [0b00001, 0b00010, 0b00100, 0b00100, 0b01000, 0b10000, 0b00000],
        '3' => [0b11110, 0b00001, 0b00001, 0b01110, 0b00001, 0b00001, 0b11110],
        '4' => [0b10010, 0b10010, 0b10010, 0b11111, 0b00010, 0b00010, 0b00010],
        'X' => [0b10001, 0b10001, 0b01010, 0b00100, 0b01010, 0b10001, 0b10001],
        'Y' => [0b10001, 0b10001, 0b01010, 0b00100, 0b00100, 0b00100, 0b00100],
        'Z' => [0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b10000, 0b11111],
        _ => default
    };
}
