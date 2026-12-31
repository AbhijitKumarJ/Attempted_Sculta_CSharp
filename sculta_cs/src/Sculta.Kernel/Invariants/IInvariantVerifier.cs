using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Invariants;

/// <summary>Computes the topological and geometric health report for a mesh.</summary>
public interface IInvariantVerifier
{
    MeshInvariants Compute(PolyMesh mesh);

    /// <summary>Uses the mesh certificate when valid; otherwise identical to <see cref="Compute"/>.</summary>
    MeshInvariants ComputeCertified(PolyMesh mesh);
}
