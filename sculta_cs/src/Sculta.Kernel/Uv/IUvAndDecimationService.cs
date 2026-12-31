using Sculta.Kernel.Policies;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Uv;

/// <summary>
/// LSCM UV unwrapping with atlas packing, and topology-preserving QEM
/// decimation.
/// </summary>
public interface IUvAndDecimationService
{
    UvUnwrapResult UnwrapLscm(PolyMesh mesh, double angleDeg = 45.0, float margin = 0.01f);

    UvUnwrapResult UnwrapLscmWithPolicy(PolyMesh mesh, double angleDeg, float margin, UvPolicy policy);

    /// <summary>
    /// Topology-preserving Garland-Heckbert QEM mesh decimation enforcing the exact
    /// Edelsbrunner Link-Condition (including 4-triangle tetrahedron preservation).
    /// </summary>
    PolyMesh Decimate(PolyMesh mesh, double targetRatio = 0.5, int? targetFaces = null, uint opId = 0);
}
