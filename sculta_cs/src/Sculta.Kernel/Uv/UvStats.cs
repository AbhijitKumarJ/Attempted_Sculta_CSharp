using System.Text.Json.Serialization;

namespace Sculta.Kernel.Uv;

/// <summary>
/// Result metrics for one LSCM unwrap and atlas packing pass. Field names are
/// the stable JSON wire contract.
/// </summary>
public sealed record UvStats(
    [property: JsonPropertyName("charts")] int Charts,
    [property: JsonPropertyName("utilization")] double Utilization,
    [property: JsonPropertyName("mean_stretch")] double MeanStretch,
    [property: JsonPropertyName("max_stretch")] double MaxStretch,
    [property: JsonPropertyName("inverted_tris")] int InvertedTris,
    [property: JsonPropertyName("texel_cv")] double TexelCv);
