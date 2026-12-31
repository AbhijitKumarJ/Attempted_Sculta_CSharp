using System.Collections.Generic;
using System.Text.Json.Serialization;
using Sculta.Application.State;
using Sculta.Primitives.Diagnostics;

namespace Sculta.Application.Observations;

[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(Observation))]
[JsonSerializable(typeof(SceneSyncStatus))]
[JsonSerializable(typeof(MeshInvariants))]
[JsonSerializable(typeof(LintReport))]
[JsonSerializable(typeof(SortedDictionary<string, MeshInvariants>))]
[JsonSerializable(typeof(MeshFeatures))]
public sealed partial class ApplicationJsonContext : JsonSerializerContext;
