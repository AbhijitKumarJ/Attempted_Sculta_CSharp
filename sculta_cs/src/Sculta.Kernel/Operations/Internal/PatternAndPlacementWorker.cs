using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Kernel.Boolean;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations.Internal;

/// <summary>
/// Mirror, linear/radial patterns (disjoint-AABB fast path up to 256 instances,
/// overlapping CSG unions capped at 64), and relational placement.
/// </summary>
internal static class PatternAndPlacementWorker
{
    private const int MaxPatternInstances = 256;
    private const int MaxOverlappingCsgUnions = 64;
    private const double OverlapEpsilon = 1e-5;

    public static PolyMesh Mirror(
        PolyMesh mesh,
        Axis axis,
        bool unionWithOriginal,
        uint opId,
        IBooleanEngine booleanEngine)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            return mesh;
        }

        Transform3D scale = axis switch
        {
            Axis.X => Transform3D.FromScale(-1.0, 1.0, 1.0),
            Axis.Y => Transform3D.FromScale(1.0, -1.0, 1.0),
            Axis.Z => Transform3D.FromScale(1.0, 1.0, -1.0),
            _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "Invalid mirror axis.")
        };

        PolyMesh mirrored = mesh.Transform(scale);
        if (!unionWithOriginal)
        {
            return mirrored;
        }

        return mesh.Bounds.Intersects(mirrored.Bounds, OverlapEpsilon)
            ? booleanEngine.Apply(mesh, mirrored, BoolOp.Union, opId)
            : MeshBuilderHelpers.CombineMeshes(mesh, mirrored);
    }

    public static PolyMesh PatternLinear(
        PolyMesh mesh,
        int count,
        Vec3 step,
        bool unionOverlapping,
        int maxFaces,
        uint opId,
        IBooleanEngine booleanEngine)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "array count must be >= 1.");
        }

        if (count > MaxPatternInstances)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"array count {count} exceeds limit ({MaxPatternInstances})."));
        }

        if (!step.IsFinite)
        {
            throw new ArgumentException("array step must be finite.", nameof(step));
        }

        if (mesh.IsEmpty || count == 1)
        {
            return mesh;
        }

        PolyMesh acc = mesh;
        var instanceBounds = new List<Aabb>(count) { mesh.Bounds };
        int csgUnions = 0;

        for (int i = 1; i < count; i++)
        {
            PolyMesh inst = mesh.Translate(step * i);
            Aabb ibb = inst.Bounds;

            bool overlaps = unionOverlapping && OverlapsAny(instanceBounds, ibb);
            if (overlaps)
            {
                csgUnions++;
                if (csgUnions > MaxOverlappingCsgUnions)
                {
                    throw new InvalidOperationException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"overlapping array CSG unions exceed limit ({MaxOverlappingCsgUnions}); separate instances or reduce count."));
                }

                acc = booleanEngine.Apply(acc, inst, BoolOp.Union, opId);
            }
            else
            {
                acc = MeshBuilderHelpers.CombineMeshes(acc, inst);
            }

            if (maxFaces > 0 && acc.Faces.Length > maxFaces)
            {
                throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"array exceeded face limit ({acc.Faces.Length} > {maxFaces}); reduce count or simplify input."));
            }

            instanceBounds.Add(ibb);
        }

        return acc;
    }

    public static PolyMesh PatternRadial(
        PolyMesh mesh,
        int count,
        double radius,
        Axis axis,
        bool unionOverlapping,
        int maxFaces,
        uint opId,
        IBooleanEngine booleanEngine)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (count < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "radial array count must be >= 1.");
        }

        if (count > MaxPatternInstances)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"radial array count {count} exceeds limit ({MaxPatternInstances})."));
        }

        if (!double.IsFinite(radius))
        {
            throw new ArgumentOutOfRangeException(nameof(radius), "radial array radius must be finite.");
        }

        if (mesh.IsEmpty)
        {
            return mesh;
        }

        PolyMesh baseMesh = mesh;
        if (System.Math.Abs(radius) > 1e-12)
        {
            Vec3 offset = axis switch
            {
                Axis.X => new Vec3(0.0, radius, 0.0),
                Axis.Y => new Vec3(radius, 0.0, 0.0),
                Axis.Z => new Vec3(radius, 0.0, 0.0),
                _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "Invalid radial axis.")
            };
            baseMesh = mesh.Translate(offset);
        }

        if (count == 1)
        {
            return baseMesh;
        }

        PolyMesh acc = baseMesh;
        var instanceBounds = new List<Aabb>(count) { baseMesh.Bounds };
        int csgUnions = 0;

        for (int i = 1; i < count; i++)
        {
            double angleRad = (2.0 * System.Math.PI * i) / count;
            PolyMesh inst = baseMesh.Transform(Transform3D.FromAxisAngle(axis, angleRad));
            Aabb ibb = inst.Bounds;

            bool overlaps = unionOverlapping && OverlapsAny(instanceBounds, ibb);
            if (overlaps)
            {
                csgUnions++;
                if (csgUnions > MaxOverlappingCsgUnions)
                {
                    throw new InvalidOperationException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"overlapping radial array CSG unions exceed limit ({MaxOverlappingCsgUnions}); increase radius or reduce count."));
                }

                acc = booleanEngine.Apply(acc, inst, BoolOp.Union, opId);
            }
            else
            {
                acc = MeshBuilderHelpers.CombineMeshes(acc, inst);
            }

            if (maxFaces > 0 && acc.Faces.Length > maxFaces)
            {
                throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"radial array exceeded face limit ({acc.Faces.Length} > {maxFaces}); reduce count or simplify input."));
            }

            instanceBounds.Add(ibb);
        }

        return acc;
    }

    public static PolyMesh Align(PolyMesh mesh, Axis axis, AlignMode mode, double targetValue)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!double.IsFinite(targetValue))
        {
            throw new ArgumentOutOfRangeException(nameof(targetValue), "align target value must be finite.");
        }

        if (mesh.IsEmpty)
        {
            return mesh;
        }

        Aabb bb = mesh.Bounds;
        double current = mode switch
        {
            AlignMode.Min => ComponentOf(bb.Min, axis),
            AlignMode.Center => ComponentOf(bb.Center, axis),
            AlignMode.Max => ComponentOf(bb.Max, axis),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown align mode.")
        };

        double delta = targetValue - current;
        if (System.Math.Abs(delta) <= 1e-15)
        {
            return mesh;
        }

        return mesh.Translate(Vec3.Zero.WithComponent(axis, delta));
    }

    public static PolyMesh PlaceOn(PolyMesh mesh, PolyMesh baseMesh, double gap)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(baseMesh);
        if (!double.IsFinite(gap))
        {
            throw new ArgumentOutOfRangeException(nameof(gap), "place_on gap must be finite.");
        }

        if (mesh.IsEmpty || baseMesh.IsEmpty)
        {
            return mesh;
        }

        double targetMinZ = baseMesh.Bounds.Max.Z + gap;
        return Align(mesh, Axis.Z, AlignMode.Min, targetMinZ);
    }

    private static double ComponentOf(Vec3 v, Axis axis) => axis switch
    {
        Axis.X => v.X,
        Axis.Y => v.Y,
        Axis.Z => v.Z,
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "Unknown axis.")
    };

    private static bool OverlapsAny(List<Aabb> boxes, Aabb candidate)
    {
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i].Intersects(candidate, OverlapEpsilon))
            {
                return true;
            }
        }

        return false;
    }
}
