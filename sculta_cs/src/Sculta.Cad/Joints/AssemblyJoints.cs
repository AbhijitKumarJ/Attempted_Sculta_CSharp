using System;
using System.Collections.Generic;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Cad.Joints;

public sealed record JointFrame(
    string Name,
    string Part,
    Vec3 Origin,
    Vec3 Axis,
    Vec3? RefDir = null)
{
    internal (Vec3 O, Vec3 X, Vec3 Y, Vec3 Z) OrthonormalBasis()
    {
        if (Axis.LengthSquared < 1e-18)
        {
            throw CadException.InvalidOption($"Joint frame '{Name}' has zero axis.");
        }

        Vec3 z = Axis.Normalized();
        Vec3 x = AnalyticSurface.OrthoRefDir(z, RefDir ?? Vec3.UnitX);
        Vec3 y = z.Cross(x).Normalized();
        return (Origin, x, y, z);
    }
}

public enum JointKindTag : byte
{
    Rigid = 0,
    Revolute = 1,
    Slider = 2,
}

public sealed record JointKind(
    JointKindTag Tag,
    double Min = 0.0,
    double Max = 0.0)
{
    public static JointKind Rigid() => new(JointKindTag.Rigid);
    public static JointKind Revolute(double minDeg, double maxDeg) => new(JointKindTag.Revolute, minDeg, maxDeg);
    public static JointKind Slider(double minDist, double maxDist) => new(JointKindTag.Slider, minDist, maxDist);
}

public sealed record JointSpec(
    string Name,
    JointFrame Host,
    JointFrame Child,
    JointKind Kind);

public sealed record JointMotionReport(
    string Joint,
    bool Clear,
    bool LimitExceeded,
    string? LimitViolation,
    int StepsEvaluated,
    double MinClearance,
    double WorstValue,
    double? FirstFailingValue,
    string? CollidingObstacle,
    IReadOnlyList<string> BearingContactsIgnored,
    string Summary);

/// <summary>
/// Assembly joints (rigid, revolute, slider) and kinematic motion-envelope clearance sweeps
/// driven from named local frames (upstream <c>sculta-cad/src/joints.rs</c>).
/// </summary>
public static class AssemblyJointService
{
    private static readonly SpatialQueryService s_spatial = new();

    public static PolyMesh PlaceByJoint(
        PolyMesh moving,
        JointFrame host,
        JointFrame child,
        JointKind kind,
        double dofValue = 0.0)
    {
        ArgumentNullException.ThrowIfNull(moving);
        if (!double.IsFinite(dofValue))
        {
            throw CadException.InvalidOption("Joint DOF value must be finite.");
        }

        var (ho, hx, hy, hz) = host.OrthonormalBasis();
        var (co, cx, cy, cz) = child.OrthonormalBasis();

        double deg = kind.Tag == JointKindTag.Revolute ? dofValue : 0.0;
        double slide = kind.Tag == JointKindTag.Slider ? dofValue : 0.0;
        double rad = deg * (Math.PI / 180.0);

        Vec3 MapPt(Vec3 p)
        {
            Vec3 rel = p - co;
            Vec3 aligned = (hx * rel.Dot(cx)) + (hy * rel.Dot(cy)) + (hz * rel.Dot(cz));
            Vec3 rotated = Math.Abs(rad) > 1e-12 ? RotateAroundUnitAxis(aligned, hz, rad) : aligned;
            return ho + rotated + (hz * slide);
        }

        Vec3 MapDir(Vec3 d)
        {
            Vec3 aligned = (hx * d.Dot(cx)) + (hy * d.Dot(cy)) + (hz * d.Dot(cz));
            Vec3 rotated = Math.Abs(rad) > 1e-12 ? RotateAroundUnitAxis(aligned, hz, rad) : aligned;
            return rotated.Normalized();
        }

        var builder = new PolyMeshBuilder(moving.Vertices.Length, moving.Faces.Length)
        {
            SmoothAngleDeg = moving.SmoothAngleDeg,
            WeightedNormals = moving.WeightedNormals,
        };
        foreach (var m in moving.Materials) builder.AddMaterial(m);
        foreach (Vec3 v in moving.Vertices) builder.AddVertex(MapPt(v));
        foreach (Face f in moving.Faces)
        {
            builder.AddFace(f.VertexIndices.AsSpan(), f.OpId, materialId: f.MaterialId, uvs: f.Uvs, colors: f.Colors);
        }

        foreach (AnalyticSurface s in moving.Surfaces)
        {
            builder.AddSurface(s with { Origin = MapPt(s.Origin), Axis = MapDir(s.Axis), RefDir = MapDir(s.RefDir) });
        }

        return builder.Build();
    }

    public static JointMotionReport EvaluateJointMotion(
        PolyMesh moving,
        JointSpec joint,
        IReadOnlyList<(string Name, PolyMesh Mesh)> obstacles,
        double start,
        double end,
        int steps = 12,
        double clearanceTol = 0.0,
        IReadOnlyList<string>? bearingParts = null)
    {
        if (!double.IsFinite(start) || !double.IsFinite(end) || !double.IsFinite(clearanceTol))
        {
            throw CadException.InvalidOption("Joint sweep start, end, and clearanceTol must be finite.");
        }

        int clampedSteps = Math.Clamp(steps, 1, 360);
        double lo = Math.Min(start, end);
        double hi = Math.Max(start, end);
        string? violation = joint.Kind.Tag switch
        {
            JointKindTag.Rigid when Math.Abs(lo) > 1e-9 || Math.Abs(hi) > 1e-9 =>
                $"Rigid joint '{joint.Name}' cannot travel across [{lo:F2}, {hi:F2}].",
            JointKindTag.Revolute when lo < joint.Kind.Min - 1e-9 || hi > joint.Kind.Max + 1e-9 =>
                $"Revolute joint '{joint.Name}' sweep [{lo:F2}, {hi:F2}] exceeds limit [{joint.Kind.Min:F2}, {joint.Kind.Max:F2}] deg.",
            JointKindTag.Slider when lo < joint.Kind.Min - 1e-9 || hi > joint.Kind.Max + 1e-9 =>
                $"Slider joint '{joint.Name}' sweep [{lo:F2}, {hi:F2}] exceeds limit [{joint.Kind.Min:F2}, {joint.Kind.Max:F2}].",
            _ => null,
        };

        var ignored = new HashSet<string>(bearingParts ?? [], StringComparer.Ordinal);
        var ignoredList = new List<string>();
        double minClear = double.PositiveInfinity;
        double worstVal = start;
        double? firstFail = null;
        string? colliding = null;

        for (int i = 0; i <= clampedSteps; i++)
        {
            double t = (double)i / clampedSteps;
            double v = start + ((end - start) * t);
            PolyMesh posed = PlaceByJoint(moving, joint.Host, joint.Child, joint.Kind, v);

            foreach (var (obsName, obsMesh) in obstacles)
            {
                if (ignored.Contains(obsName))
                {
                    if (!ignoredList.Contains(obsName)) ignoredList.Add(obsName);
                    continue;
                }

                ClearanceReport cr = s_spatial.ComputeClearance(posed, obsMesh);
                double d = cr.Intersecting ? 0.0 : cr.MinDistance;
                if (d < minClear)
                {
                    minClear = d;
                    worstVal = v;
                }

                if ((cr.Intersecting || d < clearanceTol) && firstFail is null)
                {
                    firstFail = v;
                    colliding = obsName;
                }
            }
        }

        if (double.IsPositiveInfinity(minClear)) minClear = 0.0;
        bool limitExceeded = violation is not null;
        bool clear = !limitExceeded && firstFail is null;
        string summary = clear
            ? $"Joint '{joint.Name}' clear across [{start:F2}, {end:F2}] ({clampedSteps + 1} poses, min_clearance={minClear:F4})."
            : violation ?? $"Joint '{joint.Name}' collides with '{colliding}' at value={firstFail:F2} (min_clearance={minClear:F4}).";

        return new JointMotionReport(
            joint.Name, clear, limitExceeded, violation, clampedSteps + 1,
            minClear, worstVal, firstFail, colliding, ignoredList, summary);
    }

    private static Vec3 RotateAroundUnitAxis(Vec3 v, Vec3 axis, double rad)
    {
        (double s, double c) = Math.SinCos(rad);
        return (v * c) + (axis.Cross(v) * s) + (axis * (axis.Dot(v) * (1.0 - c)));
    }
}
