using System;
using Sculta.Kernel.Primitives.Builders;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives;

public sealed class PrimitiveFactory : IPrimitiveFactory
{
    public PolyMesh CreateBox(double sx, double sy, double sz, uint opId = 0) =>
        BoxBuilder.Build(sx, sy, sz, opId);

    public PolyMesh CreateCylinder(double radius, double height, int segments = 32, uint opId = 0) =>
        CylinderAndConeBuilder.BuildCone(radius, radius, height, segments, opId);

    public PolyMesh CreateCone(
        double bottomRadius,
        double topRadius,
        double height,
        int segments = 32,
        uint opId = 0) =>
        CylinderAndConeBuilder.BuildCone(bottomRadius, topRadius, height, segments, opId);

    public PolyMesh CreateSphere(double radius, int segments = 24, int rings = 16, uint opId = 0) =>
        SphereAndTorusBuilder.BuildSphere(radius, segments, rings, opId);

    public PolyMesh CreateIcosphere(double radius, int subdivisions = 1, uint opId = 0) =>
        IcosphereBuilder.Build(radius, subdivisions, opId);

    public PolyMesh CreateTorus(
        double majorRadius,
        double minorRadius,
        int majorSegments = 32,
        int minorSegments = 16,
        uint opId = 0) =>
        MeshWinding.EnsureOutward(
            SphereAndTorusBuilder.BuildTorus(majorRadius, minorRadius, majorSegments, minorSegments, opId));

    public PolyMesh CreateRevolve(
        ReadOnlySpan<(double Radius, double Z)> profile,
        int segments = 32,
        uint opId = 0) =>
        MeshWinding.EnsureOutward(RevolveAndLoftBuilder.BuildRevolve(profile, segments, opId));

    public PolyMesh CreateLoft(
        ReadOnlySpan<ReadOnlyMemory<Vec3>> rings,
        bool capEnds = true,
        uint opId = 0) =>
        MeshWinding.EnsureOutward(RevolveAndLoftBuilder.BuildLoft(rings, capEnds, opId));

    public PolyMesh CreateSheet(
        ReadOnlySpan<ReadOnlyMemory<Vec3>> grid,
        double thickness = 0.02,
        bool wrapU = false,
        uint opId = 0) =>
        SheetBuilder.Build(grid, thickness, wrapU, opId);

    public PolyMesh CreatePipe(
        double outerRadius,
        double innerRadius,
        double height,
        int segments = 32,
        uint opId = 0) =>
        PipeAndThreadBuilder.BuildPipe(outerRadius, innerRadius, height, segments, opId);

    public PolyMesh CreateGear(
        int teeth,
        double module = 1.0,
        double height = 1.0,
        double pressureAngleDeg = 20.0,
        double boreRadius = 0.0,
        uint opId = 0) =>
        GearBuilder.Build(teeth, module, height, pressureAngleDeg, boreRadius, opId);

    public PolyMesh CreateThread(
        double minorRadius,
        double majorRadius,
        double pitch,
        double turns,
        int segmentsPerTurn = 32,
        uint opId = 0) =>
        PipeAndThreadBuilder.BuildThread(minorRadius, majorRadius, pitch, turns, segmentsPerTurn, opId);

    public PolyMesh CreateTube(
        ReadOnlySpan<Vec3> path,
        double radius,
        int ringSegments = 16,
        bool closed = false,
        uint opId = 0) =>
        TubeAndArcBuilder.BuildTube(path, radius, ringSegments, closed, opId);

    public PolyMesh CreateArcTube(
        Vec3 center,
        double radiusX,
        double radiusZ,
        double startDeg,
        double endDeg,
        double tubeRadius,
        int arcSegments = 24,
        int ringSegments = 12,
        uint opId = 0) =>
        TubeAndArcBuilder.BuildArcTube(
            center, radiusX, radiusZ, startDeg, endDeg, tubeRadius, arcSegments, ringSegments, opId);

    public PolyMesh CreateText3D(
        string text,
        double height = 0.3,
        double depth = 0.08,
        uint opId = 0) =>
        Text3DBuilder.Build(text, height, depth, opId);
}
