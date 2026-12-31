using Sculta.Kernel.Remesh.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Remesh;

/// <summary>Public facade over the remesh workers.</summary>
public sealed class RemeshService : IRemeshService
{
    public PolyMesh RemeshVoxel(PolyMesh mesh, double voxelSize = 0.0, uint opId = 0) =>
        SurfaceNetsVoxelizer.Remesh(mesh, voxelSize, opId);

    public PolyMesh Bisect(PolyMesh mesh, Vec3 normal, double offset = 0.0, bool clearInner = false, uint opId = 0) =>
        DirectPlaneBisector.Bisect(mesh, normal, offset, clearInner, opId);
}
