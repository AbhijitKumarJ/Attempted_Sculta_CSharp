using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Spatial.Internal;

/// <summary>
/// Flat contiguous BVH over fan-triangulated mesh faces. Supports generalized
/// winding containment, box overlap queries, and dual-tree minimum distance.
/// </summary>
internal sealed class TriangleBvh
{
    private const int LeafThreshold = 8;

    private readonly struct Node(Aabb bounds, int leftOrStart, int rightOrCount, bool isLeaf)
    {
        public Aabb Bounds { get; } = bounds;
        public int LeftOrStart { get; } = leftOrStart;
        public int RightOrCount { get; } = rightOrCount;
        public bool IsLeaf { get; } = isLeaf;
    }

    private readonly TriData[] _triangles;
    private readonly int[] _originalTriangleIndices;
    private readonly Node[] _nodes;

    private TriangleBvh(TriData[] triangles, int[] originalTriangleIndices, Node[] nodes)
    {
        _triangles = triangles;
        _originalTriangleIndices = originalTriangleIndices;
        _nodes = nodes;
    }

    public bool IsEmpty => _triangles.Length == 0;

    public Aabb RootBounds => _nodes.Length > 0 ? _nodes[0].Bounds : Aabb.Empty;

    public ReadOnlySpan<TriData> Triangles => _triangles;

    public static TriangleBvh Build(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        int estimatedTriangles = 0;
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            int vertexCount = mesh.Faces[f].VertexCount;
            if (vertexCount >= 3)
            {
                estimatedTriangles += vertexCount - 2;
            }
        }

        var triangles = new List<TriData>(estimatedTriangles);
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            var vertices = mesh.Faces[f].VertexIndices;
            if (vertices.Length < 3)
            {
                continue;
            }

            Vec3 first = mesh.Vertices[vertices[0]];
            for (int i = 1; i < vertices.Length - 1; i++)
            {
                triangles.Add(TriData.Create(first, mesh.Vertices[vertices[i]], mesh.Vertices[vertices[i + 1]]));
            }
        }

        return BuildFromTriangles([.. triangles]);
    }

    public static TriangleBvh BuildFromTriangles(TriData[] triangles)
    {
        ArgumentNullException.ThrowIfNull(triangles);

        int count = triangles.Length;
        if (count == 0)
        {
            return new TriangleBvh([], [], []);
        }

        var originalIndices = new int[count];
        for (int i = 0; i < count; i++)
        {
            originalIndices[i] = i;
        }

        var nodes = new List<Node>(((2 * count) / LeafThreshold) + 4);
        BuildRecursive(triangles, originalIndices, nodes, 0, count);
        return new TriangleBvh(triangles, originalIndices, [.. nodes]);
    }

    public void QueryOverlappingTriangles(Aabb queryBox, List<int> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        if (_nodes.Length == 0 || !queryBox.IsValid)
        {
            return;
        }

        Span<int> stack = stackalloc int[64];
        int top = 0;
        stack[top++] = 0;

        while (top > 0)
        {
            Node node = _nodes[stack[--top]];
            if (!node.Bounds.Intersects(queryBox))
            {
                continue;
            }

            if (node.IsLeaf)
            {
                int end = node.LeftOrStart + node.RightOrCount;
                for (int i = node.LeftOrStart; i < end; i++)
                {
                    if (_triangles[i].Bounds.Intersects(queryBox))
                    {
                        results.Add(_originalTriangleIndices[i]);
                    }
                }
            }
            else
            {
                stack[top++] = node.RightOrCount;
                stack[top++] = node.LeftOrStart;
            }
        }
    }

    /// <summary>
    /// Generalized winding number W(p) from Van Oosterom–Strackee solid angles.
    /// A closed, outward-wound solid contains p when |W(p)| is at least 0.5.
    /// </summary>
    public bool ContainsPoint(Vec3 p)
    {
        if (IsEmpty || !RootBounds.Intersects(new Aabb(p, p), tolerance: 1e-12))
        {
            return false;
        }

        double solidAngleSum = 0.0;
        for (int i = 0; i < _triangles.Length; i++)
        {
            ref readonly TriData triangle = ref _triangles[i];
            solidAngleSum += TrianglePrimitives.SolidAngle(p, triangle.A, triangle.B, triangle.C);
        }

        double winding = solidAngleSum / (4.0 * System.Math.PI);
        return System.Math.Abs(winding) >= 0.5;
    }

    /// <summary>Dual-tree branch-and-bound minimum surface distance between two meshes.</summary>
    public static double ComputeMinDistance(
        TriangleBvh first,
        TriangleBvh second,
        out Vec3 closestFirst,
        out Vec3 closestSecond)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        closestFirst = Vec3.Zero;
        closestSecond = Vec3.Zero;
        if (first.IsEmpty || second.IsEmpty)
        {
            return double.PositiveInfinity;
        }

        double bestDistanceSquared = double.PositiveInfinity;
        SearchDual(first, second, 0, 0, ref bestDistanceSquared, ref closestFirst, ref closestSecond);
        return System.Math.Sqrt(System.Math.Max(0.0, bestDistanceSquared));
    }

    private static int BuildRecursive(
        TriData[] triangles,
        int[] originalIndices,
        List<Node> nodes,
        int start,
        int end)
    {
        Aabb bounds = Aabb.Empty;
        Aabb centroidBounds = Aabb.Empty;
        for (int i = start; i < end; i++)
        {
            bounds = bounds.Union(triangles[i].Bounds);
            centroidBounds = centroidBounds.Include(triangles[i].Centroid);
        }

        int count = end - start;
        int nodeIndex = nodes.Count;
        nodes.Add(default);

        if (count <= LeafThreshold)
        {
            nodes[nodeIndex] = new Node(bounds, start, count, isLeaf: true);
            return nodeIndex;
        }

        Vec3 extent = centroidBounds.Size;
        Axis splitAxis = extent.X >= extent.Y && extent.X >= extent.Z
            ? Axis.X
            : (extent.Y >= extent.Z ? Axis.Y : Axis.Z);

        double splitCoordinate = centroidBounds.Center.Component(splitAxis);
        int middle = Partition(triangles, originalIndices, start, end, splitAxis, splitCoordinate);
        if (middle == start || middle == end)
        {
            middle = start + (count / 2);
        }

        int left = BuildRecursive(triangles, originalIndices, nodes, start, middle);
        int right = BuildRecursive(triangles, originalIndices, nodes, middle, end);
        nodes[nodeIndex] = new Node(bounds, left, right, isLeaf: false);
        return nodeIndex;
    }

    private static int Partition(
        TriData[] triangles,
        int[] originalIndices,
        int start,
        int end,
        Axis axis,
        double pivot)
    {
        int i = start;
        int j = end - 1;
        while (i <= j)
        {
            while (i <= j && triangles[i].Centroid.Component(axis) < pivot)
            {
                i++;
            }

            while (i <= j && triangles[j].Centroid.Component(axis) >= pivot)
            {
                j--;
            }

            if (i < j)
            {
                (triangles[i], triangles[j]) = (triangles[j], triangles[i]);
                (originalIndices[i], originalIndices[j]) = (originalIndices[j], originalIndices[i]);
                i++;
                j--;
            }
        }

        return i;
    }

    private static void SearchDual(
        TriangleBvh first,
        TriangleBvh second,
        int firstNodeIndex,
        int secondNodeIndex,
        ref double bestDistanceSquared,
        ref Vec3 bestFirst,
        ref Vec3 bestSecond)
    {
        Node firstNode = first._nodes[firstNodeIndex];
        Node secondNode = second._nodes[secondNodeIndex];

        if (TrianglePrimitives.AabbAabbDistanceSquared(firstNode.Bounds, secondNode.Bounds) >= bestDistanceSquared)
        {
            return;
        }

        if (firstNode.IsLeaf && secondNode.IsLeaf)
        {
            int firstEnd = firstNode.LeftOrStart + firstNode.RightOrCount;
            int secondEnd = secondNode.LeftOrStart + secondNode.RightOrCount;
            for (int i = firstNode.LeftOrStart; i < firstEnd; i++)
            {
                for (int j = secondNode.LeftOrStart; j < secondEnd; j++)
                {
                    if (TrianglePrimitives.AabbAabbDistanceSquared(
                            first._triangles[i].Bounds,
                            second._triangles[j].Bounds) >= bestDistanceSquared)
                    {
                        continue;
                    }

                    double distanceSquared = TrianglePrimitives.TriangleTriangleDistanceSquared(
                        first._triangles[i],
                        second._triangles[j],
                        out Vec3 closestFirst,
                        out Vec3 closestSecond);
                    if (distanceSquared < bestDistanceSquared)
                    {
                        bestDistanceSquared = distanceSquared;
                        bestFirst = closestFirst;
                        bestSecond = closestSecond;
                        if (bestDistanceSquared == 0.0)
                        {
                            return;
                        }
                    }
                }
            }

            return;
        }

        bool splitFirst = !firstNode.IsLeaf &&
                          (secondNode.IsLeaf ||
                           firstNode.Bounds.Diagonal >= secondNode.Bounds.Diagonal);
        if (splitFirst)
        {
            double leftDistance = TrianglePrimitives.AabbAabbDistanceSquared(
                first._nodes[firstNode.LeftOrStart].Bounds,
                secondNode.Bounds);
            double rightDistance = TrianglePrimitives.AabbAabbDistanceSquared(
                first._nodes[firstNode.RightOrCount].Bounds,
                secondNode.Bounds);
            if (leftDistance <= rightDistance)
            {
                SearchDual(first, second, firstNode.LeftOrStart, secondNodeIndex, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
                if (bestDistanceSquared > 0.0)
                {
                    SearchDual(first, second, firstNode.RightOrCount, secondNodeIndex, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
                }
            }
            else
            {
                SearchDual(first, second, firstNode.RightOrCount, secondNodeIndex, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
                if (bestDistanceSquared > 0.0)
                {
                    SearchDual(first, second, firstNode.LeftOrStart, secondNodeIndex, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
                }
            }
        }
        else
        {
            double leftDistance = TrianglePrimitives.AabbAabbDistanceSquared(
                firstNode.Bounds,
                second._nodes[secondNode.LeftOrStart].Bounds);
            double rightDistance = TrianglePrimitives.AabbAabbDistanceSquared(
                firstNode.Bounds,
                second._nodes[secondNode.RightOrCount].Bounds);
            if (leftDistance <= rightDistance)
            {
                SearchDual(first, second, firstNodeIndex, secondNode.LeftOrStart, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
                if (bestDistanceSquared > 0.0)
                {
                    SearchDual(first, second, firstNodeIndex, secondNode.RightOrCount, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
                }
            }
            else
            {
                SearchDual(first, second, firstNodeIndex, secondNode.RightOrCount, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
                if (bestDistanceSquared > 0.0)
                {
                    SearchDual(first, second, firstNodeIndex, secondNode.LeftOrStart, ref bestDistanceSquared, ref bestFirst, ref bestSecond);
                }
            }
        }
    }
}
