using System;

namespace Sculta.IO.Internal;

internal static class ColorSpace
{
    public static float SrgbToLinear(float c)
    {
        float clamped = Math.Clamp(c, 0.0f, 1.0f);
        return clamped <= 0.04045f
            ? clamped / 12.92f
            : MathF.Pow((clamped + 0.055f) / 1.055f, 2.4f);
    }

    public static float LinearToSrgb(float c)
    {
        float clamped = Math.Clamp(c, 0.0f, 1.0f);
        return clamped <= 0.0031308f
            ? clamped * 12.92f
            : 1.055f * MathF.Pow(clamped, 1.0f / 2.4f) - 0.055f;
    }

    public static (float R, float G, float B, float A) SrgbRgbaToLinear(float r, float g, float b, float a) =>
        (SrgbToLinear(r), SrgbToLinear(g), SrgbToLinear(b), Math.Clamp(a, 0.0f, 1.0f));

    public static (float R, float G, float B, float A) LinearRgbaToSrgb(float r, float g, float b, float a) =>
        (LinearToSrgb(r), LinearToSrgb(g), LinearToSrgb(b), Math.Clamp(a, 0.0f, 1.0f));
}

