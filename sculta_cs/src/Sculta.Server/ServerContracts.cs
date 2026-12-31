using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sculta.Application.Observations;
using Sculta.Primitives.Diagnostics;

namespace Sculta.Server;

internal sealed record HealthResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("workers")] int Workers);

internal sealed record ErrorResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] string Error);

internal sealed class EvalRequest
{
    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("strict")]
    public bool? Strict { get; set; }

    [JsonPropertyName("dialect")]
    public string? Dialect { get; set; }

    [JsonPropertyName("format")]
    public string? Format { get; set; }

    [JsonPropertyName("size")]
    public int? Size { get; set; }

    [JsonPropertyName("view")]
    public string? View { get; set; }

    [JsonPropertyName("part")]
    public string? Part { get; set; }

    [JsonPropertyName("scene")]
    public bool? Scene { get; set; }

    [JsonPropertyName("unit")]
    public string? Unit { get; set; }

    [JsonPropertyName("assets")]
    public Dictionary<string, string>? Assets { get; set; }
}

internal sealed class ProcessRequest
{
    [JsonPropertyName("asset_base64")]
    public string? AssetBase64 { get; set; }

    [JsonPropertyName("input_format")]
    public string? InputFormat { get; set; }

    [JsonPropertyName("output_format")]
    public string? OutputFormat { get; set; }

    [JsonPropertyName("size")]
    public int? Size { get; set; }

    [JsonPropertyName("yup")]
    public bool? Yup { get; set; }

    [JsonPropertyName("scale")]
    public JsonElement? Scale { get; set; }

    [JsonPropertyName("center_z0")]
    public bool? CenterZ0 { get; set; }

    [JsonPropertyName("decimate")]
    public double? Decimate { get; set; }

    [JsonPropertyName("target_faces")]
    public int? TargetFaces { get; set; }

    [JsonPropertyName("unit")]
    public string? Unit { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(EvalRequest))]
[JsonSerializable(typeof(ProcessRequest))]
[JsonSerializable(typeof(Observation))]
[JsonSerializable(typeof(MeshInvariants))]
internal sealed partial class ServerJsonContext : JsonSerializerContext;

