using System;
using System.Text.Json.Serialization;

namespace Sculta.Primitives.Materials;

/// <summary>Display-space sRGB color in [0, 1].</summary>
public readonly record struct ColorRgb(float R, float G, float B)
{
    public static ColorRgb Black => new(0f, 0f, 0f);
    public static ColorRgb White => new(1f, 1f, 1f);

    [JsonIgnore]
    public bool IsNonZero => R > 0f || G > 0f || B > 0f;

    public ColorRgb ToLinear() => new(
        ColorSpaceMath.SrgbToLinear(R),
        ColorSpaceMath.SrgbToLinear(G),
        ColorSpaceMath.SrgbToLinear(B));

    public float[] ToArray() => [R, G, B];
}

/// <summary>Display-space sRGB color plus linear alpha in [0, 1].</summary>
public readonly record struct ColorRgba(float R, float G, float B, float A = 1.0f)
{
    public static ColorRgba DefaultGray => new(0.78f, 0.80f, 0.84f, 1.0f);

    [JsonIgnore]
    public bool IsAlphaBlended => A < 1.0f - 1e-4f;

    public ColorRgba ToLinearRgb() => new(
        ColorSpaceMath.SrgbToLinear(R),
        ColorSpaceMath.SrgbToLinear(G),
        ColorSpaceMath.SrgbToLinear(B),
        System.Math.Clamp(A, 0f, 1f));

    public float[] ToArray() => [R, G, B, A];
}

public static class ColorSpaceMath
{
    /// <summary>IEC 61966-2-1 exact sRGB to linear transfer function.</summary>
    public static float SrgbToLinear(float c)
    {
        float clamped = System.Math.Clamp(c, 0f, 1f);
        return clamped <= 0.04045f
            ? clamped / 12.92f
            : MathF.Pow((clamped + 0.055f) / 1.055f, 2.4f);
    }

    /// <summary>IEC 61966-2-1 exact linear to sRGB transfer function.</summary>
    public static float LinearToSrgb(float c)
    {
        float clamped = System.Math.Clamp(c, 0f, 1f);
        return clamped <= 0.0031308f
            ? clamped * 12.92f
            : (1.055f * MathF.Pow(clamped, 1f / 2.4f)) - 0.055f;
    }
}
