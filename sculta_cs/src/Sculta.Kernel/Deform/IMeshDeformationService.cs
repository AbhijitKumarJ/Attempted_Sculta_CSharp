using System;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Deform;

/// <summary>
/// Non-linear mesh deformation: simple bend/twist/taper, path warps, and
/// trilinear free-form lattice mapping.
/// </summary>
public interface IMeshDeformationService
{
    PolyMesh DeformSimple(
        PolyMesh mesh,
        SimpleDeformMode mode,
        Axis axis = Axis.Z,
        double angleDeg = 0.0,
        double factor = 0.0,
        int subdivisions = 0,
        uint opId = 0);

    PolyMesh DeformCurve(
        PolyMesh mesh,
        ReadOnlySpan<Vec3> path,
        Axis axis = Axis.X,
        uint opId = 0);

    /// <summary>
    /// Trilinear 3D Free-Form Deformation (FFD) mapping the mesh AABB into 8 corner control points
    /// in (x, y, z) bit order: [000, 100, 010, 110, 001, 101, 011, 111].
    /// </summary>
    PolyMesh DeformLattice(
        PolyMesh mesh,
        ReadOnlySpan<Vec3> corners8,
        uint opId = 0);
}
