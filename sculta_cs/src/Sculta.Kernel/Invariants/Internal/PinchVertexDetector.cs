using System;
using System.Buffers;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Invariants.Internal;

/// <summary>
/// Detects bowtie / pinch vertices whose incident faces split into two or more
/// edge-disconnected umbrellas. Uses flat CSR corner adjacency with no
/// per-vertex heap lists or dictionaries.
/// </summary>
internal static class PinchVertexDetector
{
    private const int StackCapacity = 64;

    public static int CountPinchVertices(PolyMesh mesh)
    {
        int vertexCount = mesh.Vertices.Length;
        int faceCount = mesh.Faces.Length;
        if (vertexCount == 0 || faceCount == 0)
        {
            return 0;
        }

        int[] offsets = ArrayPool<int>.Shared.Rent(vertexCount + 1);
        int[] cursor = ArrayPool<int>.Shared.Rent(vertexCount);
        int totalCorners = 0;

        try
        {
            Array.Clear(offsets, 0, vertexCount + 1);

            for (int f = 0; f < faceCount; f++)
            {
                var vertices = mesh.Faces[f].VertexIndices;
                totalCorners += vertices.Length;
                for (int i = 0; i < vertices.Length; i++)
                {
                    offsets[vertices[i] + 1]++;
                }
            }

            for (int v = 0; v < vertexCount; v++)
            {
                offsets[v + 1] += offsets[v];
                cursor[v] = offsets[v];
            }

            int[] cornerPrev = ArrayPool<int>.Shared.Rent(totalCorners);
            int[] cornerNext = ArrayPool<int>.Shared.Rent(totalCorners);

            try
            {
                for (int f = 0; f < faceCount; f++)
                {
                    var vertices = mesh.Faces[f].VertexIndices;
                    int vertexCountInFace = vertices.Length;
                    for (int i = 0; i < vertexCountInFace; i++)
                    {
                        int v = vertices[i];
                        int slot = cursor[v]++;
                        cornerPrev[slot] = vertices[(i + vertexCountInFace - 1) % vertexCountInFace];
                        cornerNext[slot] = vertices[(i + 1) % vertexCountInFace];
                    }
                }

                int pinchCount = 0;
                Span<bool> stackVisited = stackalloc bool[StackCapacity];
                Span<int> stackQueue = stackalloc int[StackCapacity];

                for (int v = 0; v < vertexCount; v++)
                {
                    int start = offsets[v];
                    int degree = offsets[v + 1] - start;
                    if (degree <= 1)
                    {
                        continue;
                    }

                    bool[]? rentedVisited = null;
                    int[]? rentedQueue = null;
                    Span<bool> visited = degree <= StackCapacity
                        ? stackVisited[..degree]
                        : (rentedVisited = ArrayPool<bool>.Shared.Rent(degree)).AsSpan(0, degree);
                    Span<int> queue = degree <= StackCapacity
                        ? stackQueue[..degree]
                        : (rentedQueue = ArrayPool<int>.Shared.Rent(degree)).AsSpan(0, degree);

                    try
                    {
                        visited.Clear();
                        visited[0] = true;
                        queue[0] = 0;
                        int head = 0;
                        int tail = 1;
                        int reached = 1;

                        // Two corners around v belong to the same umbrella when they
                        // share a spoke neighbour, i.e. an edge incident to v.
                        while (head < tail)
                        {
                            int localIndex = queue[head++];
                            int previousA = cornerPrev[start + localIndex];
                            int nextA = cornerNext[start + localIndex];

                            for (int j = 0; j < degree; j++)
                            {
                                if (visited[j])
                                {
                                    continue;
                                }

                                int previousB = cornerPrev[start + j];
                                int nextB = cornerNext[start + j];
                                if (previousA == previousB || previousA == nextB ||
                                    nextA == previousB || nextA == nextB)
                                {
                                    visited[j] = true;
                                    queue[tail++] = j;
                                    reached++;
                                }
                            }
                        }

                        if (reached < degree)
                        {
                            pinchCount++;
                        }
                    }
                    finally
                    {
                        if (rentedVisited is not null)
                        {
                            ArrayPool<bool>.Shared.Return(rentedVisited);
                        }

                        if (rentedQueue is not null)
                        {
                            ArrayPool<int>.Shared.Return(rentedQueue);
                        }
                    }
                }

                return pinchCount;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(cornerPrev);
                ArrayPool<int>.Shared.Return(cornerNext);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(offsets);
            ArrayPool<int>.Shared.Return(cursor);
        }
    }
}
