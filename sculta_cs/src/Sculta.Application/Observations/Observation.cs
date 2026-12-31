using System.Collections.Generic;
using System.Text.Json.Serialization;
using Sculta.Primitives.Diagnostics;

namespace Sculta.Application.Observations;

public sealed record Observation(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("elapsed_ms")] double ElapsedMs,
    [property: JsonPropertyName("revision")] ulong Revision,
    [property: JsonPropertyName("parts")] SortedDictionary<string, MeshInvariants> Parts,
    [property: JsonPropertyName("diff")] string Diff,
    [property: JsonPropertyName("warnings")] List<string> Warnings,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("boolean_approximate")] bool BooleanApproximate = false);
