using System;
using Sculta.Kernel.Deform.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Deform;

/// <summary>Public facade over the non-linear deformation workers.</summary>
public sealed class MeshDeformationService : IMeshDeformationService
{
    public PolyMesh DeformSimple(
        PolyMesh mesh,
        SimpleDeformMode mode,
        Axis axis = Axis.Z,
        double angleDeg = 0.0,
        double factor = 0.0,
        int subdivisions = 0,
        uint opId = 0) =>
        MeshDeformWorker.DeformSimple(mesh, mode, axis, angleDeg, factor, subdivisions, opId);

    public PolyMesh DeformCurve(
        PolyMesh mesh,
        ReadOnlySpan<Vec3> path,
        Axis axis = Axis.X,
        uint opId = 0) =>
        MeshDeformWorker.DeformCurve(mesh, path, axis, opId);

    public PolyMesh DeformLattice(
        PolyMesh mesh,
        ReadOnlySpan<Vec3> corners8,
        uint opId = 0) =>
        MeshDeformWorker.DeformLattice(mesh, corners8, opId);
}
