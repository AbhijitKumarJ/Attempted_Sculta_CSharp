using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations;

/// <summary>
/// Result of a bevel operation: the beveled mesh plus an optional diagnostic
/// warning (for clamped widths or fallback paths).
/// </summary>
public readonly record struct BevelResult(PolyMesh Mesh, string? Warning);
