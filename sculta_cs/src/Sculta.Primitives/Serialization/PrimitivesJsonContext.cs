using System.Text.Json.Serialization;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;

namespace Sculta.Primitives.Serialization;

/// <summary>
/// Source-generated JSON metadata for every Layer 1 contract DTO. No reflection
/// serialization is used anywhere in product code.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(Vec3))]
[JsonSerializable(typeof(MeshInvariants))]
[JsonSerializable(typeof(LintReport))]
[JsonSerializable(typeof(LintFinding))]
[JsonSerializable(typeof(LintOptions))]
[JsonSerializable(typeof(PartContact))]
[JsonSerializable(typeof(ClearanceReport))]
[JsonSerializable(typeof(AnalyticClearanceReport))]
[JsonSerializable(typeof(SweepClearanceReport))]
[JsonSerializable(typeof(RepairOptions))]
[JsonSerializable(typeof(RepairReport))]
[JsonSerializable(typeof(SectionReport))]
[JsonSerializable(typeof(MeshFeatures))]
[JsonSerializable(typeof(PlanarRegion))]
[JsonSerializable(typeof(CylindricalFeature))]
[JsonSerializable(typeof(WallThicknessReport))]
public sealed partial class PrimitivesJsonContext : JsonSerializerContext;
