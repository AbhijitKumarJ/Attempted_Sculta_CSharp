using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Boolean.Internal;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Spatial.Internal;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Boolean;

/// <summary>
/// Tolerance-guided, BVH-localized CSG pipeline with deterministic
/// perturbation retry and batch tool chunking.
/// </summary>
public sealed class CsgBooleanEngine : IBooleanEngine
{
    private const int MaxBatchTools = 8;

    // Deterministic irrational-ratio micro-perturbations used only when the
    // unperturbed attempt does not produce a strict-gate mesh.
    private static readonly Vec3[] Perturbations =
    [
        Vec3.Zero,
        new(1.37e-6, -2.11e-6, 1.73e-6),
        new(-2.83e-6, 1.59e-6, -1.97e-6),
        new(3.41e-6, 2.71e-6, -3.13e-6)
    ];

    private readonly IInvariantVerifier _invariants;

    public CsgBooleanEngine(IInvariantVerifier invariants)
    {
        _invariants = invariants ?? throw new ArgumentNullException(nameof(invariants));
    }

    public PolyMesh Apply(PolyMesh target, PolyMesh tool, BoolOp operation, uint opId = 0)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(tool);

        if (target.IsEmpty)
        {
            return operation == BoolOp.Union ? tool : PolyMesh.Empty;
        }

        if (tool.IsEmpty)
        {
            return operation == BoolOp.Intersection ? PolyMesh.Empty : target;
        }

        if (!target.Bounds.Intersects(tool.Bounds, tolerance: 1e-9))
        {
            return operation switch
            {
                BoolOp.Union => MergeDisjoint(target, tool),
                BoolOp.Difference => target,
                BoolOp.Intersection => PolyMesh.Empty,
                _ => target
            };
        }

        PolyMesh? bestFallback = null;
        bool bestFallbackNudged = false;
        int bestDefects = int.MaxValue;

        for (int attempt = 0; attempt < Perturbations.Length; attempt++)
        {
            PolyMesh candidate = ExecuteAttempt(target, tool, operation, opId, Perturbations[attempt]);
            if (candidate.IsEmpty)
            {
                if (operation is BoolOp.Intersection or BoolOp.Difference)
                {
                    return attempt > 0 ? MarkApproximate(candidate) : candidate;
                }

                continue;
            }

            MeshInvariants invariants = _invariants.Compute(candidate);
            if (invariants.Watertight &&
                invariants.NonManifoldEdges == 0 &&
                invariants.NonManifoldVerts == 0 &&
                invariants.BoundaryEdges == 0 &&
                invariants.ConsistentWinding)
            {
                PolyMesh simplified = LinkConditionSimplifier.SimplifyCoplanar(candidate);
                MeshInvariants simplifiedInvariants = _invariants.Compute(simplified);
                PolyMesh accepted = simplifiedInvariants.PassesStrictGate ? simplified : candidate;
                // A shifted tool was required: carry the scene-history flag on the
                // result so strict sessions can reject and permissive ones report it.
                return attempt > 0 ? MarkApproximate(accepted) : accepted;
            }

            int defects = invariants.BoundaryEdges + (invariants.NonManifoldEdges * 4);
            if (defects < bestDefects)
            {
                bestDefects = defects;
                bestFallback = candidate;
                bestFallbackNudged = attempt > 0;
            }
        }

        return bestFallback is null
            ? target
            : bestFallbackNudged ? MarkApproximate(bestFallback) : bestFallback;
    }

    public PolyMesh ApplyBatch(
        PolyMesh target,
        IReadOnlyList<PolyMesh> tools,
        BoolOp operation,
        uint opId = 0)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(tools);

        if (tools.Count == 0)
        {
            return target;
        }

        if (tools.Count == 1 || operation == BoolOp.Intersection)
        {
            PolyMesh accumulated = target;
            for (int i = 0; i < tools.Count; i++)
            {
                accumulated = Apply(accumulated, tools[i], operation, opId);
            }

            return accumulated;
        }

        PolyMesh current = target;
        var chunk = new List<PolyMesh>(MaxBatchTools);

        for (int i = 0; i < tools.Count; i++)
        {
            PolyMesh tool = tools[i];
            if (tool.IsEmpty)
            {
                continue;
            }

            bool overlapsChunk = false;
            for (int j = 0; j < chunk.Count; j++)
            {
                if (chunk[j].Bounds.Intersects(tool.Bounds, tolerance: 1e-6))
                {
                    overlapsChunk = true;
                    break;
                }
            }

            if (chunk.Count >= MaxBatchTools || overlapsChunk)
            {
                current = ApplyDisjointChunkWithFallback(current, chunk, operation, opId);
                chunk.Clear();
            }

            chunk.Add(tool);
        }

        if (chunk.Count > 0)
        {
            current = ApplyDisjointChunkWithFallback(current, chunk, operation, opId);
        }

        return current;
    }

    private PolyMesh ApplyDisjointChunkWithFallback(
        PolyMesh current,
        List<PolyMesh> disjointTools,
        BoolOp operation,
        uint opId)
    {
        if (disjointTools.Count == 1)
        {
            return Apply(current, disjointTools[0], operation, opId);
        }

        PolyMesh combinedTool = disjointTools[0];
        for (int i = 1; i < disjointTools.Count; i++)
        {
            combinedTool = MergeDisjoint(combinedTool, disjointTools[i]);
        }

        PolyMesh batched = Apply(current, combinedTool, operation, opId);
        MeshInvariants invariants = _invariants.Compute(batched);
        bool batchedApprox = BooleanApproximation.IsApproximate(batched);
        if ((invariants.PassesStrictGate && !batchedApprox) || batched.IsEmpty)
        {
            return batched;
        }

        PolyMesh sequential = current;
        for (int i = 0; i < disjointTools.Count; i++)
        {
            sequential = Apply(sequential, disjointTools[i], operation, opId);
        }

        // Prefer an unperturbed strict sequential result over a nudged batch result.
        MeshInvariants seqInvariants = _invariants.Compute(sequential);
        if (seqInvariants.PassesStrictGate && !BooleanApproximation.IsApproximate(sequential))
        {
            return sequential;
        }

        return batchedApprox && invariants.PassesStrictGate && !seqInvariants.PassesStrictGate
            ? batched
            : sequential;
    }

    private static PolyMesh ExecuteAttempt(
        PolyMesh target,
        PolyMesh tool,
        BoolOp operation,
        uint opId,
        Vec3 unitPerturbation)
    {
        var mergedMaterials = ImmutableArray.CreateBuilder<MaterialDescriptor>(
            target.Materials.Length + tool.Materials.Length);
        mergedMaterials.AddRange(target.Materials);
        ushort toolMaterialOffset = (ushort)target.Materials.Length;
        mergedMaterials.AddRange(tool.Materials);

        var mergedSurfaces = ImmutableArray.CreateBuilder<AnalyticSurface>(
            target.Surfaces.Length + tool.Surfaces.Length);
        if (!target.Surfaces.IsDefaultOrEmpty)
        {
            mergedSurfaces.AddRange(target.Surfaces);
        }

        uint toolSurfaceOffset = (uint)mergedSurfaces.Count;
        if (!tool.Surfaces.IsDefaultOrEmpty)
        {
            mergedSurfaces.AddRange(tool.Surfaces);
        }

        Aabb combinedBounds = target.Bounds.Union(tool.Bounds);
        var normalizer = UnitCubeNormalizer.FromBounds(combinedBounds);

        CsgTriangle[] targetTriangles = TriangulateNormalized(
            target,
            normalizer,
            Vec3.Zero,
            fromTool: false,
            materialOffset: 0,
            surfaceOffset: 0,
            opId);
        CsgTriangle[] toolTriangles = TriangulateNormalized(
            tool,
            normalizer,
            unitPerturbation,
            fromTool: true,
            materialOffset: toolMaterialOffset,
            surfaceOffset: toolSurfaceOffset,
            opId);

        TriangleBvh targetBvh = TriangleBvh.BuildFromTriangles(ToTriData(targetTriangles));
        TriangleBvh toolBvh = TriangleBvh.BuildFromTriangles(ToTriData(toolTriangles));

        Aabb targetOverlapBox = targetBvh.RootBounds.Expand(1e-5);
        Aabb toolOverlapBox = toolBvh.RootBounds.Expand(1e-5);

        // Grade target triangles near the tool to a few tool extents (middle
        // axis of the tool AABB), matching upstream ARR_GRADE.
        Vec3 toolSize = toolBvh.RootBounds.Size;
        double e0 = toolSize.X;
        double e1 = toolSize.Y;
        double e2 = toolSize.Z;
        if (e0 > e1)
        {
            (e0, e1) = (e1, e0);
        }

        if (e1 > e2)
        {
            (e1, e2) = (e2, e1);
        }

        if (e0 > e1)
        {
            (e0, e1) = (e1, e0);
        }

        double targetSplitLen = ExactTriangleSplitter.ArrGrade * e1;

        var surviving = new List<CsgTriangle>(targetTriangles.Length + toolTriangles.Length + 64);
        var fallbackTarget = new List<CsgTriangle>(32);
        var fallbackTool = new List<CsgTriangle>(32);
        var candidates = new List<int>(32);
        var segs = new List<(Vec3 P, Vec3 Q)>(32);
        var coplanarCandidates = new List<int>(8);
        var steiner = new List<Vec3>(16);
        var cdtScratch = new CdtScratch(64, 128);

        // Localized splitting: try exact CDT arrangement first (bit-identical
        // edge points, no T-junctions across untouched neighbors), falling back
        // to GuardedPlaneSplitter only for cases outside what CDT proves exact.
        for (int i = 0; i < targetTriangles.Length; i++)
        {
            ref readonly CsgTriangle triangle = ref targetTriangles[i];
            if (!triangle.Bounds.Intersects(toolOverlapBox))
            {
                if (GeneralizedWindingClassifier.ShouldKeep(
                        operation,
                        fromTool: false,
                        PointRelation.Outside,
                        out bool flip))
                {
                    surviving.Add(flip ? triangle.Flipped() : triangle);
                }

                continue;
            }

            candidates.Clear();
            toolBvh.QueryOverlappingTriangles(triangle.Bounds.Expand(1e-5), candidates);
            if (candidates.Count == 0)
            {
                ExactTriangleSplitter.ComputeLongEdgePoints(triangle, targetSplitLen, toolBvh.RootBounds, steiner);
                PointRelation relation = toolBvh.ContainsPoint(triangle.Centroid)
                    ? PointRelation.Inside
                    : PointRelation.Outside;
                if (GeneralizedWindingClassifier.ShouldKeep(operation, fromTool: false, relation, out bool flip))
                {
                    ExactTriangleSplitter.EmitWholeTriangle(triangle, steiner, flip, fromTool: false, operation, surviving, cdtScratch);
                }

                continue;
            }

            ReadOnlySpan<int> candSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(candidates);
            if (ExactTriangleSplitter.TrySplitTriangle(
                    triangle,
                    candSpan,
                    toolTriangles,
                    toolBvh,
                    operation,
                    fromTool: false,
                    targetSplitLen,
                    toolBvh.RootBounds,
                    surviving,
                    segs,
                    coplanarCandidates,
                    steiner,
                    cdtScratch))
            {
                continue;
            }

            fallbackTarget.Clear();
            GuardedPlaneSplitter.SplitAgainstCutters(
                triangle,
                toolTriangles,
                candSpan,
                fallbackTarget);
            for (int f = 0; f < fallbackTarget.Count; f++)
            {
                CsgTriangle fragment = fallbackTarget[f];
                PointRelation relation = GeneralizedWindingClassifier.ClassifyTriangle(
                    fragment,
                    toolBvh,
                    toolTriangles,
                    candidates);
                if (GeneralizedWindingClassifier.ShouldKeep(operation, fromTool: false, relation, out bool flip))
                {
                    surviving.Add(flip ? fragment.Flipped() : fragment);
                }
            }
        }

        for (int i = 0; i < toolTriangles.Length; i++)
        {
            ref readonly CsgTriangle triangle = ref toolTriangles[i];
            if (!triangle.Bounds.Intersects(targetOverlapBox))
            {
                if (GeneralizedWindingClassifier.ShouldKeep(
                        operation,
                        fromTool: true,
                        PointRelation.Outside,
                        out bool flip))
                {
                    CsgTriangle kept = flip ? triangle.Flipped() : triangle;
                    if (operation == BoolOp.Difference && !kept.Tags.Contains("hole"))
                    {
                        kept = kept with { Tags = kept.Tags.Add("hole") };
                    }

                    surviving.Add(kept);
                }

                continue;
            }

            candidates.Clear();
            targetBvh.QueryOverlappingTriangles(triangle.Bounds.Expand(1e-5), candidates);
            if (candidates.Count == 0)
            {
                PointRelation relation = targetBvh.ContainsPoint(triangle.Centroid)
                    ? PointRelation.Inside
                    : PointRelation.Outside;
                if (GeneralizedWindingClassifier.ShouldKeep(operation, fromTool: true, relation, out bool flip))
                {
                    steiner.Clear();
                    ExactTriangleSplitter.EmitWholeTriangle(triangle, steiner, flip, fromTool: true, operation, surviving, cdtScratch);
                }

                continue;
            }

            ReadOnlySpan<int> candSpan = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(candidates);
            if (ExactTriangleSplitter.TrySplitTriangle(
                    triangle,
                    candSpan,
                    targetTriangles,
                    targetBvh,
                    operation,
                    fromTool: true,
                    double.PositiveInfinity,
                    targetBvh.RootBounds,
                    surviving,
                    segs,
                    coplanarCandidates,
                    steiner,
                    cdtScratch))
            {
                continue;
            }

            fallbackTool.Clear();
            GuardedPlaneSplitter.SplitAgainstCutters(
                triangle,
                targetTriangles,
                candSpan,
                fallbackTool);
            for (int f = 0; f < fallbackTool.Count; f++)
            {
                CsgTriangle fragment = fallbackTool[f];
                PointRelation relation = GeneralizedWindingClassifier.ClassifyTriangle(
                    fragment,
                    targetBvh,
                    targetTriangles,
                    candidates);
                if (GeneralizedWindingClassifier.ShouldKeep(operation, fromTool: true, relation, out bool flip))
                {
                    CsgTriangle kept = flip ? fragment.Flipped() : fragment;
                    if (operation == BoolOp.Difference && !kept.Tags.Contains("hole"))
                    {
                        kept = kept with { Tags = kept.Tags.Add("hole") };
                    }

                    surviving.Add(kept);
                }
            }
        }

        return TopologicalRepairPipeline.AssembleAndRepair(
            surviving,
            normalizer,
            mergedMaterials.ToImmutable(),
            mergedSurfaces.ToImmutable(),
            target.SmoothAngleDeg,
            target.WeightedNormals);
    }

    private static CsgTriangle[] TriangulateNormalized(
        PolyMesh mesh,
        UnitCubeNormalizer normalizer,
        Vec3 unitOffset,
        bool fromTool,
        ushort materialOffset,
        uint surfaceOffset,
        uint opId)
    {
        int estimatedTriangles = 0;
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            int vertexCount = mesh.Faces[f].VertexCount;
            if (vertexCount >= 3)
            {
                estimatedTriangles += vertexCount - 2;
            }
        }

        var triangles = new List<CsgTriangle>(estimatedTriangles);
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            Face face = mesh.Faces[f];
            var indices = face.VertexIndices;
            if (indices.Length < 3)
            {
                continue;
            }

            ushort materialId = (ushort)(face.MaterialId + materialOffset);
            uint effectiveOpId = opId != 0 ? opId : face.OpId;
            SurfaceRef? surfaceRef = face.Surface is SurfaceRef sr
                ? new SurfaceRef(sr.Id + surfaceOffset, sr.SameSense)
                : null;
            Vec3 p0 = normalizer.ToUnit(mesh.Vertices[indices[0]]) + unitOffset;

            for (int i = 1; i < indices.Length - 1; i++)
            {
                Vec3 p1 = normalizer.ToUnit(mesh.Vertices[indices[i]]) + unitOffset;
                Vec3 p2 = normalizer.ToUnit(mesh.Vertices[indices[i + 1]]) + unitOffset;
                if (0.5 * (p1 - p0).Cross(p2 - p0).Length > 1e-14)
                {
                    triangles.Add(new CsgTriangle(
                        p0,
                        p1,
                        p2,
                        face.Lineage,
                        effectiveOpId,
                        materialId,
                        face.Tags,
                        fromTool,
                        surfaceRef));
                }
            }
        }

        return [.. triangles];
    }

    private static TriData[] ToTriData(ReadOnlySpan<CsgTriangle> triangles)
    {
        var result = new TriData[triangles.Length];
        for (int i = 0; i < triangles.Length; i++)
        {
            result[i] = TriData.Create(triangles[i].A, triangles[i].B, triangles[i].C);
        }

        return result;
    }

    private static PolyMesh MarkApproximate(PolyMesh mesh)
    {
        if (mesh.IsEmpty || BooleanApproximation.IsApproximate(mesh))
        {
            return mesh;
        }

        return mesh.WithBooleanApproximate();
    }

    private static PolyMesh MergeDisjoint(PolyMesh first, PolyMesh second)
    {
        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(first);
        int vertexOffset = first.Vertices.Length;
        ushort materialOffset = (ushort)first.Materials.Length;

        for (int m = 0; m < second.Materials.Length; m++)
        {
            builder.AddMaterial(second.Materials[m]);
        }

        for (int v = 0; v < second.Vertices.Length; v++)
        {
            builder.AddVertex(second.Vertices[v]);
        }

        for (int f = 0; f < second.Faces.Length; f++)
        {
            Face face = second.Faces[f];
            var remapped = ImmutableArray.CreateBuilder<int>(face.VertexCount);
            for (int i = 0; i < face.VertexCount; i++)
            {
                remapped.Add(face.VertexIndices[i] + vertexOffset);
            }

            builder.AddFaceWithTags(
                remapped.MoveToImmutable(),
                face.OpId,
                face.Tags,
                (ushort)(face.MaterialId + materialOffset),
                face.Lineage);
        }

        return builder.Build();
    }
}
