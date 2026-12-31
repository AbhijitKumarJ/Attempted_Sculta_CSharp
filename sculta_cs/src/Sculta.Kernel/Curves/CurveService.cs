using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Curves.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Curves;

/// <summary>Public facade over the spline and sweep workers.</summary>
public sealed class CurveService : ICurveService
{
    public ImmutableArray<Vec3> EvaluateBezier3D(ReadOnlySpan<Vec3> controlPoints, int segments = 24) =>
        CurveAndSweepWorker.EvaluateBezier3D(controlPoints, segments);

    public ImmutableArray<Vec3> EvaluateNurbs3D(
        ReadOnlySpan<Vec3> controlPoints,
        ReadOnlySpan<double> weights = default,
        int degree = 3,
        int segments = 24) =>
        CurveAndSweepWorker.EvaluateNurbs3D(controlPoints, weights, degree, segments);

    public PolyMesh Extrude2D(
        ReadOnlySpan<(double X, double Y)> outerLoop,
        double z0,
        double z1,
        IReadOnlyList<(double X, double Y)[]>? holes = null,
        uint opId = 0) =>
        CurveAndSweepWorker.Extrude2D(outerLoop, z0, z1, holes, opId);

    public PolyMesh Sweep(
        ReadOnlySpan<(double X, double Y)> profile2D,
        ReadOnlySpan<Vec3> path,
        double scaleEnd = 1.0,
        double twistDeg = 0.0,
        bool closed = false,
        uint opId = 0) =>
        CurveAndSweepWorker.Sweep(profile2D, path, scaleEnd, twistDeg, closed, opId);
}
