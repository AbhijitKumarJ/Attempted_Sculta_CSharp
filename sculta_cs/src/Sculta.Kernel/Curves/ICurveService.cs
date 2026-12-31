using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Curves;

/// <summary>
/// Spline evaluation and profile/rail sweeping.
/// </summary>
public interface ICurveService
{
    ImmutableArray<Vec3> EvaluateBezier3D(ReadOnlySpan<Vec3> controlPoints, int segments = 24);

    ImmutableArray<Vec3> EvaluateNurbs3D(
        ReadOnlySpan<Vec3> controlPoints,
        ReadOnlySpan<double> weights = default,
        int degree = 3,
        int segments = 24);

    PolyMesh Extrude2D(
        ReadOnlySpan<(double X, double Y)> outerLoop,
        double z0,
        double z1,
        IReadOnlyList<(double X, double Y)[]>? holes = null,
        uint opId = 0);

    PolyMesh Sweep(
        ReadOnlySpan<(double X, double Y)> profile2D,
        ReadOnlySpan<Vec3> path,
        double scaleEnd = 1.0,
        double twistDeg = 0.0,
        bool closed = false,
        uint opId = 0);
}
