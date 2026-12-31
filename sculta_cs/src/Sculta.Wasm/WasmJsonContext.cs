using System.Collections.Generic;
using System.Text.Json.Serialization;
using Sculta.Application.Observations;
using Sculta.Application.State;
using Sculta.Primitives.Diagnostics;

namespace Sculta.Wasm;

internal sealed record WasmLintResponse(
    [property: JsonPropertyName("clean")] bool Clean,
    [property: JsonPropertyName("findings")] IReadOnlyList<LintFinding> Findings,
    [property: JsonPropertyName("contacts")] IReadOnlyList<PartContact> Contacts,
    [property: JsonPropertyName("text")] string Text);

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(Observation))]
[JsonSerializable(typeof(SceneSyncStatus))]
[JsonSerializable(typeof(MeshInvariants))]
[JsonSerializable(typeof(WasmLintResponse))]
internal sealed partial class WasmJsonContext : JsonSerializerContext;

