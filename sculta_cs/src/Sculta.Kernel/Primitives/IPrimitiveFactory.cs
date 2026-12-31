using System;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives;

/// <summary>
/// Watertight parametric primitive generators. All solids are centered on the
/// origin, use right-handed Z-up coordinates, and carry outward winding with
/// semantic face tags.
/// </summary>
public interface IPrimitiveFactory
{
    PolyMesh CreateBox(double sx, double sy, double sz, uint opId = 0);

    PolyMesh CreateCylinder(double radius, double height, int segments = 32, uint opId = 0);

    PolyMesh CreateCone(double bottomRadius, double topRadius, double height, int segments = 32, uint opId = 0);

    PolyMesh CreateSphere(double radius, int segments = 24, int rings = 16, uint opId = 0);

    /// <summary>
    /// Uniform geodesic sphere with exactly 20 * 4^subdivisions triangular faces.
    /// <paramref name="subdivisions"/> must be in [0, 5].
    /// </summary>
    PolyMesh CreateIcosphere(double radius, int subdivisions = 1, uint opId = 0);

    PolyMesh CreateTorus(
        double majorRadius,
        double minorRadius,
        int majorSegments = 32,
        int minorSegments = 16,
        uint opId = 0);

    PolyMesh CreateRevolve(
        ReadOnlySpan<(double Radius, double Z)> profile,
        int segments = 32,
        uint opId = 0);

    PolyMesh CreateLoft(
        ReadOnlySpan<ReadOnlyMemory<Vec3>> rings,
        bool capEnds = true,
        uint opId = 0);

    /// <summary>
    /// Watertight thickened 3D surface sheet from a uniform rows x cols grid.
    /// <paramref name="wrapU"/> closes the U direction into a draped mantle.
    /// </summary>
    PolyMesh CreateSheet(
        ReadOnlySpan<ReadOnlyMemory<Vec3>> grid,
        double thickness = 0.02,
        bool wrapU = false,
        uint opId = 0);

    PolyMesh CreatePipe(
        double outerRadius,
        double innerRadius,
        double height,
        int segments = 32,
        uint opId = 0);

    PolyMesh CreateGear(
        int teeth,
        double module = 1.0,
        double height = 1.0,
        double pressureAngleDeg = 20.0,
        double boreRadius = 0.0,
        uint opId = 0);

    PolyMesh CreateThread(
        double minorRadius,
        double majorRadius,
        double pitch,
        double turns,
        int segmentsPerTurn = 32,
        uint opId = 0);

    PolyMesh CreateTube(
        ReadOnlySpan<Vec3> path,
        double radius,
        int ringSegments = 16,
        bool closed = false,
        uint opId = 0);

    PolyMesh CreateArcTube(
        Vec3 center,
        double radiusX,
        double radiusZ,
        double startDeg,
        double endDeg,
        double tubeRadius,
        int arcSegments = 24,
        int ringSegments = 12,
        uint opId = 0);

    PolyMesh CreateText3D(
        string text,
        double height = 0.3,
        double depth = 0.08,
        uint opId = 0);
}
