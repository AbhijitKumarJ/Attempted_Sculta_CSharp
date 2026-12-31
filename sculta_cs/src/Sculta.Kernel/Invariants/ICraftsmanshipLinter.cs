using System.Collections.Generic;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Invariants;

/// <summary>Deterministic Layer A craftsmanship checks and assembly contacts.</summary>
public interface ICraftsmanshipLinter
{
    LintReport Lint(
        IReadOnlyList<(string Name, PolyMesh Mesh, MeshInvariants Invariants)> parts,
        LintOptions? options = null);
}
