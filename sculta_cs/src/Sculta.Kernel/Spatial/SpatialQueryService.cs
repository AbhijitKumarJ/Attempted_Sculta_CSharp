using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Spatial.Internal;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Spatial;

/// <summary>
/// Deterministic spatial queries over immutable meshes. BVHs are rebuilt per
/// request so callers never observe mutable caches.
/// </summary>
public sealed class SpatialQueryService : ISpatialQueryService
{
    private const double FlushTolerance = 1e-4;
    private const double NearGapTolerance = 5e-3;

    public ClearanceReport ComputeClearance(PolyMesh a, PolyMesh b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        if (a.IsEmpty || b.IsEmpty)
        {
            return new ClearanceReport(false, double.PositiveInfinity, Vec3.Zero, Vec3.Zero);
        }

        TriangleBvh firstBvh = TriangleBvh.Build(a);
        TriangleBvh secondBvh = TriangleBvh.Build(b);
        return ComputeClearance(a, firstBvh, b, secondBvh);
    }

    public SectionReport SliceSectionZ(PolyMesh mesh, double z)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return PlaneSlicer.SliceZ(mesh, z);
    }

    public ImmutableArray<PartContact> BuildAssemblyContactGraph(
        IReadOnlyList<(string Name, PolyMesh Mesh)> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        int partCount = parts.Count;
        if (partCount < 2)
        {
            return ImmutableArray<PartContact>.Empty;
        }

        var bvhs = new TriangleBvh[partCount];
        for (int i = 0; i < partCount; i++)
        {
            bvhs[i] = TriangleBvh.Build(parts[i].Mesh);
        }

        var contacts = ImmutableArray.CreateBuilder<PartContact>();
        for (int i = 0; i < partCount; i++)
        {
            for (int j = i + 1; j < partCount; j++)
            {
                double boundsDistanceSquared = TrianglePrimitives.AabbAabbDistanceSquared(
                    bvhs[i].RootBounds,
                    bvhs[j].RootBounds);
                if (boundsDistanceSquared > NearGapTolerance * NearGapTolerance)
                {
                    contacts.Add(new PartContact(
                        parts[i].Name,
                        parts[j].Name,
                        ContactKind.Disjoint,
                        System.Math.Sqrt(boundsDistanceSquared)));
                    continue;
                }

                ClearanceReport clearance = ComputeClearance(
                    parts[i].Mesh,
                    bvhs[i],
                    parts[j].Mesh,
                    bvhs[j]);
                ContactKind kind;
                if (clearance.Intersecting)
                {
                    // Surfaces that meet exactly have zero clearance but are a flush
                    // mating contact, not volumetric interpenetration. AABB overlap
                    // along one axis collapsing to zero identifies that case.
                    kind = HasTangentialBoundsOverlap(bvhs[i].RootBounds, bvhs[j].RootBounds)
                        ? ContactKind.FlushContact
                        : ContactKind.Intersecting;
                }
                else
                {
                    kind = clearance.MinDistance <= FlushTolerance
                        ? ContactKind.FlushContact
                        : clearance.MinDistance <= NearGapTolerance
                            ? ContactKind.NearGap
                            : ContactKind.Disjoint;
                }

                contacts.Add(new PartContact(
                    parts[i].Name,
                    parts[j].Name,
                    kind,
                    clearance.MinDistance));
            }
        }

        return contacts.ToImmutable();
    }

    private static bool HasTangentialBoundsOverlap(Aabb first, Aabb second)
    {
        if (!first.IsValid || !second.IsValid)
        {
            return false;
        }

        double overlapX = System.Math.Min(first.Max.X, second.Max.X) -
                          System.Math.Max(first.Min.X, second.Min.X);
        double overlapY = System.Math.Min(first.Max.Y, second.Max.Y) -
                          System.Math.Max(first.Min.Y, second.Min.Y);
        double overlapZ = System.Math.Min(first.Max.Z, second.Max.Z) -
                          System.Math.Max(first.Min.Z, second.Min.Z);
        return overlapX <= FlushTolerance ||
               overlapY <= FlushTolerance ||
               overlapZ <= FlushTolerance;
    }

    private static ClearanceReport ComputeClearance(
        PolyMesh first,
        TriangleBvh firstBvh,
        PolyMesh second,
        TriangleBvh secondBvh)
    {
        double distance = TriangleBvh.ComputeMinDistance(
            firstBvh,
            secondBvh,
            out Vec3 closestFirst,
            out Vec3 closestSecond);
        bool intersecting = distance <= 1e-12;

        // Complete containment has no surface intersection, so probe each solid
        // with a vertex from the other when their bounds overlap.
        if (!intersecting && firstBvh.RootBounds.Intersects(secondBvh.RootBounds))
        {
            if (secondBvh.ContainsPoint(first.Vertices[0]))
            {
                intersecting = true;
                distance = 0.0;
                closestFirst = first.Vertices[0];
                closestSecond = first.Vertices[0];
            }
            else if (firstBvh.ContainsPoint(second.Vertices[0]))
            {
                intersecting = true;
                distance = 0.0;
                closestFirst = second.Vertices[0];
                closestSecond = second.Vertices[0];
            }
        }

        return new ClearanceReport(intersecting, distance, closestFirst, closestSecond);
    }

    public SweepClearanceReport ComputeSwingClearance(
        PolyMesh moving,
        PolyMesh obstacle,
        Vec3 origin,
        Vec3 axis,
        double degrees,
        int steps = 24,
        double tolDeg = 0.0)
    {
        ArgumentNullException.ThrowIfNull(moving);
        ArgumentNullException.ThrowIfNull(obstacle);
        if (!double.IsFinite(degrees) || !double.IsFinite(tolDeg) || tolDeg < 0.0)
        {
            throw new ArgumentException("swing_clear: deg must be finite and tol >= 0.");
        }

        if (!axis.IsFinite || axis.LengthSquared <= 1e-18)
        {
            throw new ArgumentException("swing_clear: axis must be a non-zero finite vector.");
        }

        Vec3 ax = axis.Normalized();
        double[] samples = BuildSweepSamples(degrees, steps, tolDeg);
        TriangleBvh obstacleBvh = TriangleBvh.Build(obstacle);

        double bestClear = double.PositiveInfinity;
        double worstParam = 0.0;
        Vec3 hitPoint = Vec3.Zero;

        foreach (double ang in samples)
        {
            double rad = ang * (System.Math.PI / 180.0);
            PolyMesh posed = TransformCopy(moving, p => RotateAboutAxis(p, origin, ax, rad));
            TriangleBvh posedBvh = TriangleBvh.Build(posed);
            ClearanceReport rep = ComputeClearance(posed, posedBvh, obstacle, obstacleBvh);
            if (rep.Intersecting)
            {
                return new SweepClearanceReport(-1e-6, true, ang, rep.ClosestA, samples.Length);
            }

            double dist = rep.MinDistance <= FlushTolerance ? 0.0 : rep.MinDistance;
            if (dist < bestClear)
            {
                bestClear = dist;
                worstParam = ang;
                hitPoint = rep.ClosestA;
            }
        }

        return new SweepClearanceReport(
            double.IsFinite(bestClear) ? bestClear : 0.0,
            false,
            worstParam,
            hitPoint,
            samples.Length);
    }

    public SweepClearanceReport ComputeSlideClearance(
        PolyMesh moving,
        PolyMesh obstacle,
        Vec3 direction,
        double distance,
        int steps = 24,
        double tolDist = 0.0)
    {
        ArgumentNullException.ThrowIfNull(moving);
        ArgumentNullException.ThrowIfNull(obstacle);
        if (!double.IsFinite(distance) || !double.IsFinite(tolDist) || tolDist < 0.0)
        {
            throw new ArgumentException("slide_clear: dist must be finite and tol >= 0.");
        }

        if (!direction.IsFinite || direction.LengthSquared <= 1e-18)
        {
            throw new ArgumentException("slide_clear: dir must be a non-zero finite vector.");
        }

        Vec3 dir = direction.Normalized();
        double[] samples = BuildSweepSamples(distance, steps, tolDist);
        TriangleBvh obstacleBvh = TriangleBvh.Build(obstacle);

        double bestClear = double.PositiveInfinity;
        double worstParam = 0.0;
        Vec3 hitPoint = Vec3.Zero;

        foreach (double t in samples)
        {
            Vec3 delta = dir * t;
            PolyMesh posed = TransformCopy(moving, p => p + delta);
            TriangleBvh posedBvh = TriangleBvh.Build(posed);
            ClearanceReport rep = ComputeClearance(posed, posedBvh, obstacle, obstacleBvh);
            if (rep.Intersecting)
            {
                return new SweepClearanceReport(-1e-6, true, t, rep.ClosestA, samples.Length);
            }

            double dist = rep.MinDistance <= FlushTolerance ? 0.0 : rep.MinDistance;
            if (dist < bestClear)
            {
                bestClear = dist;
                worstParam = t;
                hitPoint = rep.ClosestA;
            }
        }

        return new SweepClearanceReport(
            double.IsFinite(bestClear) ? bestClear : 0.0,
            false,
            worstParam,
            hitPoint,
            samples.Length);
    }

    public (bool Connected, int ComponentCount) IsAssemblyConnected(
        IReadOnlyList<(string Name, PolyMesh Mesh)> parts,
        double? tolerance = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        int n = parts.Count;
        if (n <= 1)
        {
            return (true, n);
        }

        double flushTol = tolerance.HasValue && tolerance.Value >= 0.0 ? tolerance.Value : FlushTolerance;
        var dsu = new Sculta.Kernel.Invariants.Internal.PathHalvingDsu(n);
        var bvhs = new TriangleBvh[n];
        for (int i = 0; i < n; i++)
        {
            bvhs[i] = TriangleBvh.Build(parts[i].Mesh);
        }

        for (int i = 0; i < n; i++)
        {
            for (int j = i + 1; j < n; j++)
            {
                double boundsDistSq = TrianglePrimitives.AabbAabbDistanceSquared(bvhs[i].RootBounds, bvhs[j].RootBounds);
                if (boundsDistSq > flushTol * flushTol)
                {
                    continue;
                }

                ClearanceReport rep = ComputeClearance(parts[i].Mesh, bvhs[i], parts[j].Mesh, bvhs[j]);
                if (rep.Intersecting || rep.MinDistance <= flushTol)
                {
                    dsu.Union(i, j);
                }
            }
        }

        var roots = new SortedSet<int>();
        for (int i = 0; i < n; i++)
        {
            roots.Add(dsu.Find(i));
        }

        return (roots.Count == 1, roots.Count);
    }

    private static double[] BuildSweepSamples(double maxVal, int steps, double tol)
    {
        int n = System.Math.Clamp(steps, 2, 256);
        bool hasTol = double.IsFinite(tol) && tol > 0.0;
        double[] vals = new double[n + 1 + (hasTol ? 2 : 0)];
        for (int i = 0; i <= n; i++)
        {
            vals[i] = (maxVal * i) / n;
        }

        if (hasTol)
        {
            double sign = maxVal >= 0.0 ? 1.0 : -1.0;
            vals[n + 1] = -sign * tol;
            vals[n + 2] = maxVal + (sign * tol);
        }

        return vals;
    }

    private static Vec3 RotateAboutAxis(Vec3 p, Vec3 origin, Vec3 axisUnit, double rad)
    {
        Vec3 v = p - origin;
        double s = System.Math.Sin(rad);
        double c = System.Math.Cos(rad);
        double kDotV = axisUnit.Dot(v);
        Vec3 kCrossV = axisUnit.Cross(v);
        return origin + (v * c) + (kCrossV * s) + (axisUnit * (kDotV * (1.0 - c)));
    }

    private static PolyMesh TransformCopy(PolyMesh source, Func<Vec3, Vec3> map)
    {
        var builder = new PolyMeshBuilder(source.Vertices.Length, source.Faces.Length)
        {
            SmoothAngleDeg = source.SmoothAngleDeg,
            WeightedNormals = source.WeightedNormals,
        };
        foreach (Vec3 v in source.Vertices)
        {
            builder.AddVertex(map(v));
        }

        foreach (Face f in source.Faces)
        {
            builder.AddRawFace(f);
        }

        return builder.Build();
    }
}
