using System;
using System.Buffers;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Selectors.Internal;

/// <summary>
/// Zero-dictionary deterministic edge adjacency built by sorting bit-packed
/// undirected edge keys. Incident faces are ordered by face index, not hash.
/// </summary>
internal sealed class HalfEdgeAdjacency
{
    private readonly ResolvedEdge[] _edges;
    private readonly Vec3[] _faceNormals;
    private readonly Vec3[] _faceCentroids;

    private HalfEdgeAdjacency(ResolvedEdge[] edges, Vec3[] faceNormals, Vec3[] faceCentroids)
    {
        _edges = edges;
        _faceNormals = faceNormals;
        _faceCentroids = faceCentroids;
    }

    public ReadOnlySpan<ResolvedEdge> Edges => _edges;

    public ReadOnlySpan<Vec3> FaceNormals => _faceNormals;

    public ReadOnlySpan<Vec3> FaceCentroids => _faceCentroids;

    public static HalfEdgeAdjacency Build(PolyMesh mesh)
    {
        int faceCount = mesh.Faces.Length;
        var normals = new Vec3[faceCount];
        var centroids = new Vec3[faceCount];

        int halfEdgeCount = 0;
        for (int f = 0; f < faceCount; f++)
        {
            normals[f] = mesh.ComputeFaceNormal(f);
            centroids[f] = mesh.ComputeFaceCentroid(f);
            halfEdgeCount += mesh.Faces[f].VertexCount;
        }

        if (halfEdgeCount == 0)
        {
            return new HalfEdgeAdjacency([], normals, centroids);
        }

        var entries = ArrayPool<(ulong Key, int FaceIndex)>.Shared.Rent(halfEdgeCount);
        try
        {
            int write = 0;
            for (int f = 0; f < faceCount; f++)
            {
                var verts = mesh.Faces[f].VertexIndices;
                int vertexCount = verts.Length;
                for (int i = 0; i < vertexCount; i++)
                {
                    int a = verts[i];
                    int b = verts[(i + 1) % vertexCount];
                    entries[write++] = (EdgeKey.Undirected(a, b), f);
                }
            }

            Array.Sort(entries, 0, halfEdgeCount, EntryComparer.Instance);

            var edges = new List<ResolvedEdge>(halfEdgeCount / 2);
            int index = 0;
            while (index < halfEdgeCount)
            {
                ulong key = entries[index].Key;
                int runEnd = index + 1;
                while (runEnd < halfEdgeCount && entries[runEnd].Key == key)
                {
                    runEnd++;
                }

                int vertexA = (int)(key >> 32);
                int vertexB = (int)(key & 0xFFFF_FFFFUL);
                int faceA = entries[index].FaceIndex;
                int faceB = runEnd - index >= 2 ? entries[index + 1].FaceIndex : -1;
                if (faceB == faceA)
                {
                    faceB = -1;
                }

                double dihedralDegrees = 0.0;
                if (faceB >= 0)
                {
                    double dot = System.Math.Clamp(normals[faceA].Dot(normals[faceB]), -1.0, 1.0);
                    dihedralDegrees = System.Math.Acos(dot) * (180.0 / System.Math.PI);
                }

                edges.Add(new ResolvedEdge(vertexA, vertexB, faceA, faceB, dihedralDegrees));
                index = runEnd;
            }

            return new HalfEdgeAdjacency([.. edges], normals, centroids);
        }
        finally
        {
            ArrayPool<(ulong Key, int FaceIndex)>.Shared.Return(entries);
        }
    }

    private sealed class EntryComparer : IComparer<(ulong Key, int FaceIndex)>
    {
        public static readonly EntryComparer Instance = new();

        public int Compare((ulong Key, int FaceIndex) x, (ulong Key, int FaceIndex) y)
        {
            int byKey = x.Key.CompareTo(y.Key);
            return byKey != 0 ? byKey : x.FaceIndex.CompareTo(y.FaceIndex);
        }
    }
}
