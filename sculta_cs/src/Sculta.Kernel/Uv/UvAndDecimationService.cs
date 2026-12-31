using Sculta.Kernel.Policies;
using Sculta.Kernel.Uv.Internal;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Uv;

/// <summary>Public facade over the LSCM unwrapper and QEM decimator workers.</summary>
public sealed class UvAndDecimationService : IUvAndDecimationService
{
    public UvUnwrapResult UnwrapLscm(PolyMesh mesh, double angleDeg = 45.0, float margin = 0.01f) =>
        LscmUvUnwrapper.Unwrap(mesh, angleDeg, margin, explicitPolicy: null);

    public UvUnwrapResult UnwrapLscmWithPolicy(PolyMesh mesh, double angleDeg, float margin, UvPolicy policy) =>
        LscmUvUnwrapper.Unwrap(mesh, angleDeg, margin, explicitPolicy: policy);

    public PolyMesh Decimate(PolyMesh mesh, double targetRatio = 0.5, int? targetFaces = null, uint opId = 0) =>
        QemDecimator.Decimate(mesh, targetRatio, targetFaces, opId);
}
