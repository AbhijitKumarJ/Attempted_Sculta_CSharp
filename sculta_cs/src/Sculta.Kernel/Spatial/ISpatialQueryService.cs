using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Spatial;

/// <summary>Clearance, cross-section, kinematic sweep, and assembly-contact queries.</summary>
public interface ISpatialQueryService
{
    ClearanceReport ComputeClearance(PolyMesh a, PolyMesh b);

    SectionReport SliceSectionZ(PolyMesh mesh, double z);

    ImmutableArray<PartContact> BuildAssemblyContactGraph(
        IReadOnlyList<(string Name, PolyMesh Mesh)> parts);

    SweepClearanceReport ComputeSwingClearance(
        PolyMesh moving,
        PolyMesh obstacle,
        Vec3 origin,
        Vec3 axis,
        double degrees,
        int steps = 24,
        double tolDeg = 0.0);

    SweepClearanceReport ComputeSlideClearance(
        PolyMesh moving,
        PolyMesh obstacle,
        Vec3 direction,
        double distance,
        int steps = 24,
        double tolDist = 0.0);

    (bool Connected, int ComponentCount) IsAssemblyConnected(
        IReadOnlyList<(string Name, PolyMesh Mesh)> parts,
        double? tolerance = null);
}
