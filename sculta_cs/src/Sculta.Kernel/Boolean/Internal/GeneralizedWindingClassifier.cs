using System;
using System.Collections.Generic;
using Sculta.Kernel.Spatial.Internal;
using Sculta.Primitives.Math;

namespace Sculta.Kernel.Boolean.Internal;

internal enum PointRelation : byte
{
    Outside = 0,
    Inside = 1,
    CoplanarSame = 2,
    CoplanarOpposite = 3
}

/// <summary>
/// Classifies every CSG fragment against the opposing solid using exact
/// Van Oosterom–Strackee solid angles, with deterministic coplanar tie-breaking
/// so flush faces never create double walls or open gaps.
/// </summary>
internal static class GeneralizedWindingClassifier
{
    private const double CoplanarDistSq = 1e-10;
    private const double CoplanarNormalCos = 0.999;

    public static PointRelation ClassifyTriangle(
        in CsgTriangle triangle,
        TriangleBvh opposingBvh,
        ReadOnlySpan<CsgTriangle> opposingTriangles,
        List<int> scratchCandidates)
    {
        ArgumentNullException.ThrowIfNull(opposingBvh);
        ArgumentNullException.ThrowIfNull(scratchCandidates);

        Vec3 sample = triangle.Centroid;
        Aabb probeBox = new Aabb(sample, sample).Expand(1e-4);

        scratchCandidates.Clear();
        opposingBvh.QueryOverlappingTriangles(probeBox, scratchCandidates);

        // Exact coplanar overlap wins over the winding heuristic: it is what
        // distinguishes a flush mating face from an interior fragment.
        Vec3 normal = triangle.Normal;
        for (int i = 0; i < scratchCandidates.Count; i++)
        {
            ref readonly CsgTriangle opposing = ref opposingTriangles[scratchCandidates[i]];
            Vec3 closest = TrianglePrimitives.ClosestPointOnTriangle(
                sample,
                opposing.A,
                opposing.B,
                opposing.C);
            if ((sample - closest).LengthSquared <= CoplanarDistSq)
            {
                double dot = normal.Dot(opposing.Normal);
                if (dot >= CoplanarNormalCos)
                {
                    return PointRelation.CoplanarSame;
                }

                if (dot <= -CoplanarNormalCos)
                {
                    return PointRelation.CoplanarOpposite;
                }
            }
        }

        return opposingBvh.ContainsPoint(sample)
            ? PointRelation.Inside
            : PointRelation.Outside;
    }

    public static bool ShouldKeep(
        BoolOp operation,
        bool fromTool,
        PointRelation relation,
        out bool flipWinding)
    {
        flipWinding = false;

        if (!fromTool)
        {
            // Target (A) is classified against Tool (B).
            return operation switch
            {
                BoolOp.Union => relation is PointRelation.Outside or PointRelation.CoplanarSame,
                BoolOp.Difference => relation is PointRelation.Outside or PointRelation.CoplanarOpposite,
                BoolOp.Intersection => relation is PointRelation.Inside or PointRelation.CoplanarSame,
                _ => false
            };
        }

        // Tool (B) is classified against Target (A); coplanar duplicates belong
        // to A (or cancel).
        switch (operation)
        {
            case BoolOp.Union:
                return relation == PointRelation.Outside;

            case BoolOp.Difference:
                if (relation == PointRelation.Inside)
                {
                    flipWinding = true;
                    return true;
                }

                return false;

            case BoolOp.Intersection:
                return relation == PointRelation.Inside;

            default:
                return false;
        }
    }
}
