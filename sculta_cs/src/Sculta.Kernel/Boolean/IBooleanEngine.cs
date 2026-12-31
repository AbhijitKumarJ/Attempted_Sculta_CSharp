using System.Collections.Generic;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Boolean;

/// <summary>Deterministic polygon-level constructive solid geometry.</summary>
public interface IBooleanEngine
{
    PolyMesh Apply(PolyMesh target, PolyMesh tool, BoolOp operation, uint opId = 0);

    /// <summary>
    /// Batch-accelerated union or difference against multiple tools (e.g. hole
    /// patterns), chunking disjoint tools and automatically falling back to
    /// sequential booleans if needed.
    /// </summary>
    PolyMesh ApplyBatch(
        PolyMesh target,
        IReadOnlyList<PolyMesh> tools,
        BoolOp operation,
        uint opId = 0);
}
