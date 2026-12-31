using System;
using System.Collections.Immutable;
using Sculta.Kernel.Selectors.Internal;
using Sculta.Primitives.Math;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Selectors;

/// <summary>
/// Deterministic resolver for semantic face and edge selectors. Allocates a
/// fresh adjacency per edge query and never iterates unordered hash sets.
/// </summary>
public sealed class SelectorResolver : ISelectorResolver
{
    private const double CardinalNormalCos = 0.7;      // ~45.5 degree cone for Top/Bottom/Sides
    private const double VerticalSlopeMin = 0.7;       // |dz| > 0.7 * edge length
    private const double VerticalSharpGuardDeg = 20.0; // excludes smooth cylinder wall seams
    private const double RimTolerance = 1e-3;

    public ImmutableArray<int> SelectFaces(PolyMesh mesh, FaceSelector selector)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(selector);

        if (mesh.IsEmpty)
        {
            return ImmutableArray<int>.Empty;
        }

        int faceCount = mesh.Faces.Length;
        var normals = new Vec3[faceCount];
        var centroids = new Vec3[faceCount];
        for (int i = 0; i < faceCount; i++)
        {
            normals[i] = mesh.ComputeFaceNormal(i);
            centroids[i] = mesh.ComputeFaceCentroid(i);
        }

        bool[] mask = EvaluateFaceMask(mesh, selector, normals, centroids, mesh.Bounds);

        var result = ImmutableArray.CreateBuilder<int>();
        for (int i = 0; i < faceCount; i++)
        {
            if (mask[i])
            {
                result.Add(i);
            }
        }

        return result.ToImmutable();
    }

    public ImmutableArray<ResolvedEdge> SelectEdges(PolyMesh mesh, EdgeSelector selector)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(selector);

        if (mesh.IsEmpty)
        {
            return ImmutableArray<ResolvedEdge>.Empty;
        }

        HalfEdgeAdjacency adjacency = HalfEdgeAdjacency.Build(mesh);
        bool[] mask = EvaluateEdgeMask(mesh, adjacency, selector, mesh.Bounds);

        var result = ImmutableArray.CreateBuilder<ResolvedEdge>();
        ReadOnlySpan<ResolvedEdge> edges = adjacency.Edges;
        for (int i = 0; i < edges.Length; i++)
        {
            if (mask[i])
            {
                result.Add(edges[i]);
            }
        }

        return result.ToImmutable();
    }

    private static bool[] EvaluateFaceMask(
        PolyMesh mesh,
        FaceSelector selector,
        ReadOnlySpan<Vec3> normals,
        ReadOnlySpan<Vec3> centroids,
        Aabb bounds)
    {
        int faceCount = mesh.Faces.Length;
        var mask = new bool[faceCount];

        switch (selector)
        {
            case FaceSelector.All:
                Array.Fill(mask, true);
                return mask;

            case FaceSelector.Top:
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = mesh.Faces[i].HasTag("top") || normals[i].Z > CardinalNormalCos;
                }

                return mask;

            case FaceSelector.Bottom:
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = mesh.Faces[i].HasTag("bottom") || normals[i].Z < -CardinalNormalCos;
                }

                return mask;

            case FaceSelector.Front:
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = mesh.Faces[i].HasTag("front") || normals[i].Y < -CardinalNormalCos;
                }

                return mask;

            case FaceSelector.Back:
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = mesh.Faces[i].HasTag("back") || normals[i].Y > CardinalNormalCos;
                }

                return mask;

            case FaceSelector.Left:
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = mesh.Faces[i].HasTag("left") || normals[i].X < -CardinalNormalCos;
                }

                return mask;

            case FaceSelector.Right:
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = mesh.Faces[i].HasTag("right") || normals[i].X > CardinalNormalCos;
                }

                return mask;

            case FaceSelector.Sides:
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = System.Math.Abs(normals[i].Z) <= CardinalNormalCos;
                }

                return mask;

            case FaceSelector.Normal(var direction, var toleranceDegrees):
                Vec3 target = direction.Normalized();
                double minCos = System.Math.Cos(
                    System.Math.Clamp(toleranceDegrees, 0.0, 180.0) * (System.Math.PI / 180.0));
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = normals[i].Dot(target) >= minCos;
                }

                return mask;

            case FaceSelector.Tag(var tagName):
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = mesh.Faces[i].HasTag(tagName);
                }

                return mask;

            case FaceSelector.Op(var opId):
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = mesh.Faces[i].OpId == opId;
                }

                return mask;

            case FaceSelector.MaxZ:
                return SelectExtremum(centroids, Axis.Z, bounds.Max.Z);
            case FaceSelector.MinZ:
                return SelectExtremum(centroids, Axis.Z, bounds.Min.Z);
            case FaceSelector.MaxX:
                return SelectExtremum(centroids, Axis.X, bounds.Max.X);
            case FaceSelector.MinX:
                return SelectExtremum(centroids, Axis.X, bounds.Min.X);
            case FaceSelector.MaxY:
                return SelectExtremum(centroids, Axis.Y, bounds.Max.Y);
            case FaceSelector.MinY:
                return SelectExtremum(centroids, Axis.Y, bounds.Min.Y);

            case FaceSelector.CoordGreaterThan(var axis, var value):
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = centroids[i].Component(axis) > value;
                }

                return mask;

            case FaceSelector.CoordLessThan(var axis, var value):
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = centroids[i].Component(axis) < value;
                }

                return mask;

            case FaceSelector.And(var left, var right):
                bool[] leftAnd = EvaluateFaceMask(mesh, left, normals, centroids, bounds);
                bool[] rightAnd = EvaluateFaceMask(mesh, right, normals, centroids, bounds);
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = leftAnd[i] && rightAnd[i];
                }

                return mask;

            case FaceSelector.Or(var left, var right):
                bool[] leftOr = EvaluateFaceMask(mesh, left, normals, centroids, bounds);
                bool[] rightOr = EvaluateFaceMask(mesh, right, normals, centroids, bounds);
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = leftOr[i] || rightOr[i];
                }

                return mask;

            case FaceSelector.Not(var inner):
                bool[] innerMask = EvaluateFaceMask(mesh, inner, normals, centroids, bounds);
                for (int i = 0; i < faceCount; i++)
                {
                    mask[i] = !innerMask[i];
                }

                return mask;

            default:
                throw new NotSupportedException($"Unsupported face selector '{selector.GetType().Name}'.");
        }
    }

    private static bool[] SelectExtremum(ReadOnlySpan<Vec3> centroids, Axis axis, double extremeValue)
    {
        var mask = new bool[centroids.Length];
        for (int i = 0; i < centroids.Length; i++)
        {
            mask[i] = System.Math.Abs(centroids[i].Component(axis) - extremeValue) <= RimTolerance;
        }

        return mask;
    }

    private static bool[] EvaluateEdgeMask(
        PolyMesh mesh,
        HalfEdgeAdjacency adjacency,
        EdgeSelector selector,
        Aabb bounds)
    {
        ReadOnlySpan<ResolvedEdge> edges = adjacency.Edges;
        int edgeCount = edges.Length;
        var mask = new bool[edgeCount];

        switch (selector)
        {
            case EdgeSelector.All:
                Array.Fill(mask, true);
                return mask;

            case EdgeSelector.Vertical:
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    Vec3 direction = mesh.Vertices[edge.VertexB] - mesh.Vertices[edge.VertexA];
                    double length = direction.Length;
                    bool isVertical = length > 1e-12 && System.Math.Abs(direction.Z) > VerticalSlopeMin * length;
                    bool isSharpEnough = edge.IsBoundary || edge.DihedralDegrees >= VerticalSharpGuardDeg;
                    mask[i] = isVertical && isSharpEnough;
                }

                return mask;

            case EdgeSelector.Horizontal:
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    Vec3 direction = mesh.Vertices[edge.VertexB] - mesh.Vertices[edge.VertexA];
                    double length = direction.Length;
                    mask[i] = length > 1e-12 && System.Math.Abs(direction.Z) <= 0.1 * length;
                }

                return mask;

            case EdgeSelector.TopRim:
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    mask[i] =
                        System.Math.Abs(mesh.Vertices[edge.VertexA].Z - bounds.Max.Z) <= RimTolerance &&
                        System.Math.Abs(mesh.Vertices[edge.VertexB].Z - bounds.Max.Z) <= RimTolerance;
                }

                return mask;

            case EdgeSelector.BottomRim:
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    mask[i] =
                        System.Math.Abs(mesh.Vertices[edge.VertexA].Z - bounds.Min.Z) <= RimTolerance &&
                        System.Math.Abs(mesh.Vertices[edge.VertexB].Z - bounds.Min.Z) <= RimTolerance;
                }

                return mask;

            case EdgeSelector.OuterRim:
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    double za = mesh.Vertices[edge.VertexA].Z;
                    double zb = mesh.Vertices[edge.VertexB].Z;
                    bool onTop = System.Math.Abs(za - bounds.Max.Z) <= RimTolerance &&
                                 System.Math.Abs(zb - bounds.Max.Z) <= RimTolerance;
                    bool onBottom = System.Math.Abs(za - bounds.Min.Z) <= RimTolerance &&
                                    System.Math.Abs(zb - bounds.Min.Z) <= RimTolerance;
                    mask[i] = onTop || onBottom;
                }

                return mask;

            case EdgeSelector.Sharp(var minimumDegrees):
                for (int i = 0; i < edgeCount; i++)
                {
                    mask[i] = !edges[i].IsBoundary && edges[i].DihedralDegrees >= minimumDegrees;
                }

                return mask;

            case EdgeSelector.Boundary:
                for (int i = 0; i < edgeCount; i++)
                {
                    mask[i] = edges[i].IsBoundary;
                }

                return mask;

            case EdgeSelector.Tag(var tagName):
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    bool firstHasTag = mesh.Faces[edge.FaceA].HasTag(tagName);
                    bool secondHasTag = edge.FaceB >= 0 && mesh.Faces[edge.FaceB].HasTag(tagName);
                    mask[i] = firstHasTag || secondHasTag;
                }

                return mask;

            case EdgeSelector.BetweenTags(var firstTag, var secondTag):
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    if (edge.FaceB < 0)
                    {
                        continue;
                    }

                    Face firstFace = mesh.Faces[edge.FaceA];
                    Face secondFace = mesh.Faces[edge.FaceB];
                    mask[i] = (firstFace.HasTag(firstTag) && secondFace.HasTag(secondTag)) ||
                              (firstFace.HasTag(secondTag) && secondFace.HasTag(firstTag));
                }

                return mask;

            case EdgeSelector.OnFaces(var inner):
                bool[] onFacesMask = EvaluateFaceMask(mesh, inner, adjacency.FaceNormals, adjacency.FaceCentroids, bounds);
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    mask[i] = onFacesMask[edge.FaceA] ||
                              (edge.FaceB >= 0 && onFacesMask[edge.FaceB]);
                }

                return mask;

            case EdgeSelector.Seam:
                uint seamOp = 0;
                for (int f = 0; f < mesh.Faces.Length; f++)
                {
                    if (mesh.Faces[f].OpId > seamOp)
                    {
                        seamOp = mesh.Faces[f].OpId;
                    }
                }

                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    if (edge.FaceB < 0)
                    {
                        continue;
                    }

                    bool firstIsSeam = mesh.Faces[edge.FaceA].OpId == seamOp;
                    bool secondIsSeam = mesh.Faces[edge.FaceB].OpId == seamOp;
                    mask[i] = firstIsSeam != secondIsSeam && edge.DihedralDegrees >= 2.0;
                }

                return mask;

            case EdgeSelector.Between(var first, var second):
                bool[] firstMask = EvaluateFaceMask(mesh, first, adjacency.FaceNormals, adjacency.FaceCentroids, bounds);
                bool[] secondMask = EvaluateFaceMask(mesh, second, adjacency.FaceNormals, adjacency.FaceCentroids, bounds);
                for (int i = 0; i < edgeCount; i++)
                {
                    ResolvedEdge edge = edges[i];
                    if (edge.FaceB < 0)
                    {
                        continue;
                    }

                    mask[i] = (firstMask[edge.FaceA] && secondMask[edge.FaceB]) ||
                              (secondMask[edge.FaceA] && firstMask[edge.FaceB]);
                }

                return mask;

            case EdgeSelector.And(var left, var right):
                bool[] leftAnd = EvaluateEdgeMask(mesh, adjacency, left, bounds);
                bool[] rightAnd = EvaluateEdgeMask(mesh, adjacency, right, bounds);
                for (int i = 0; i < edgeCount; i++)
                {
                    mask[i] = leftAnd[i] && rightAnd[i];
                }

                return mask;

            case EdgeSelector.Or(var left, var right):
                bool[] leftOr = EvaluateEdgeMask(mesh, adjacency, left, bounds);
                bool[] rightOr = EvaluateEdgeMask(mesh, adjacency, right, bounds);
                for (int i = 0; i < edgeCount; i++)
                {
                    mask[i] = leftOr[i] || rightOr[i];
                }

                return mask;

            case EdgeSelector.Not(var inner):
                bool[] innerMask = EvaluateEdgeMask(mesh, adjacency, inner, bounds);
                for (int i = 0; i < edgeCount; i++)
                {
                    mask[i] = !innerMask[i];
                }

                return mask;

            default:
                throw new NotSupportedException($"Unsupported edge selector '{selector.GetType().Name}'.");
        }
    }
}
