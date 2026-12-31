using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Remesh;

/// <summary>
/// Voxel remeshing and exact planar bisection.
/// </summary>
public interface IRemeshService
{
    /// <summary>
    /// Exact X-scanline Jordan-curve ray-triangle parity voxelizer plus Surface Nets
    /// dual contouring with flat-CSR Taubin smoothing. Produces a closed manifold.
    /// </summary>
    PolyMesh RemeshVoxel(PolyMesh mesh, double voxelSize = 0.0, uint opId = 0);

    /// <summary>
    /// Exact watertight plane bisect: cuts mesh along n . x = offset, keeping n . x &lt;= offset
    /// (or n . x &gt;= offset when clearInner == true) with a shared-vertex manifold planar cap.
    /// </summary>
    PolyMesh Bisect(PolyMesh mesh, Vec3 normal, double offset = 0.0, bool clearInner = false, uint opId = 0);
}
