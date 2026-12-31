using System;
using System.Text.Json.Serialization;

namespace Sculta.Primitives.Materials;

/// <summary>
/// Immutable PBR material. Colors are display sRGB; exporters convert to linear
/// via <see cref="ColorSpaceMath"/> where the target format requires it.
/// </summary>
public sealed record MaterialDescriptor
{
    public static MaterialDescriptor Default { get; } = new();

    public string Name
    {
        get;
        init => field = string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("Material name must be non-empty.", nameof(value))
            : value.Trim();
    } = "default";

    /// <summary>Display sRGB [R, G, B] plus linear alpha in [0, 1].</summary>
    public ColorRgba Color { get; init; } = ColorRgba.DefaultGray;

    public float Metallic
    {
        get;
        init => field = float.IsFinite(value) ? System.Math.Clamp(value, 0f, 1f) : 0f;
    }

    public float Roughness
    {
        get;
        init => field = float.IsFinite(value) ? System.Math.Clamp(value, 0f, 1f) : 0.55f;
    } = 0.55f;

    /// <summary>Display sRGB emissive color in [0, 1]; all-zero means non-emissive.</summary>
    public ColorRgb Emissive { get; init; } = ColorRgb.Black;

    public float EmissiveStrength
    {
        get;
        init => field = float.IsFinite(value) && value >= 0f ? value : 1.0f;
    } = 1.0f;

    public float Transmission
    {
        get;
        init => field = float.IsFinite(value) ? System.Math.Clamp(value, 0f, 1f) : 0f;
    }

    public float Ior
    {
        get;
        init => field = float.IsFinite(value) ? System.Math.Clamp(value, 1.0f, 3.0f) : 1.5f;
    } = 1.5f;

    public bool DoubleSided { get; init; }

    /// <summary>Optional glTF <c>baseColorTexture</c> sampled with <c>TEXCOORD_0</c>.</summary>
    [JsonIgnore]
    public TextureDescriptor? BaseColorTexture { get; init; }

    /// <summary>Optional glTF <c>emissiveTexture</c> sampled with <c>TEXCOORD_0</c>.</summary>
    [JsonIgnore]
    public TextureDescriptor? EmissiveTexture { get; init; }

    [JsonIgnore]
    public bool IsAlphaBlended => Color.IsAlphaBlended;

    [JsonIgnore]
    public bool HasEmissive => EmissiveStrength > 1e-4f && Emissive.IsNonZero;
}
