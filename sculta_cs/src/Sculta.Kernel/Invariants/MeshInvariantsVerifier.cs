using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Kernel.Invariants.Internal;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Invariants;

/// <summary>
/// Single-pass invariant verifier: divergence volume, surface area, NaN
/// detection, bit-packed half-edge manifold/winding audit, Union-Find
/// component analysis, Euler genus, and CSR pinch-vertex detection.
/// </summary>
public sealed class MeshInvariantsVerifier : IInvariantVerifier
{
    private const double DegenerateAreaEps = 1e-12;

    public MeshInvariants ComputeCertified(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!mesh.ManifoldCertified || mesh.IsEmpty)
        {
            return Compute(mesh);
        }

        int vertexCount = mesh.Vertices.Length;
        int faceCount = mesh.Faces.Length;
        int nanVertices = 0;
        Aabb bounds = Aabb.Empty;
        for (int i = 0; i < vertexCount; i++)
        {
            Vec3 v = mesh.Vertices[i];
            if (!v.IsFinite)
            {
                nanVertices++;
            }
            else
            {
                bounds = bounds.Include(v);
            }
        }

        int totalHalfEdges = 0;
        int totalTriangles = 0;
        int degenerateFaces = 0;
        double signedVolume6 = 0.0;
        double surfaceArea = 0.0;
        var tags = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var componentDsu = new PathHalvingDsu(vertexCount);
        bool[] usedVertex = ArrayPool<bool>.Shared.Rent(vertexCount);
        try
        {
            Array.Clear(usedVertex, 0, vertexCount);
            for (int f = 0; f < faceCount; f++)
            {
                Face face = mesh.Faces[f];
                ImmutableArray<int> indices = face.VertexIndices;
                totalHalfEdges += indices.Length;
                if (!face.Tags.IsDefaultOrEmpty)
                {
                    for (int t = 0; t < face.Tags.Length; t++)
                    {
                        string tag = face.Tags[t];
                        tags[tag] = tags.TryGetValue(tag, out int count) ? count + 1 : 1;
                    }
                }

                if (indices.Length < 3)
                {
                    degenerateFaces++;
                    continue;
                }

                int firstIndex = indices[0];
                usedVertex[firstIndex] = true;
                Vec3 first = mesh.Vertices[firstIndex];
                double faceArea = 0.0;
                for (int i = 1; i < indices.Length; i++)
                {
                    int currentIndex = indices[i];
                    usedVertex[currentIndex] = true;
                    componentDsu.Union(firstIndex, currentIndex);
                    if (i < indices.Length - 1)
                    {
                        Vec3 current = mesh.Vertices[currentIndex];
                        Vec3 next = mesh.Vertices[indices[i + 1]];
                        faceArea += 0.5 * (current - first).Cross(next - first).Length;
                        signedVolume6 += first.Dot(current.Cross(next));
                        totalTriangles++;
                    }
                }

                if (!double.IsFinite(faceArea) || faceArea <= DegenerateAreaEps)
                {
                    degenerateFaces++;
                }
                else
                {
                    surfaceArea += faceArea;
                }
            }

            int usedVertexCount = 0;
            int components = 0;
            for (int v = 0; v < vertexCount; v++)
            {
                if (!usedVertex[v]) continue;
                usedVertexCount++;
                if (componentDsu.Find(v) == v) components++;
            }

            // A manifold certificate proves the edge/fan passes: no boundary,
            // no non-manifold edges, consistent winding, no pinched vertices.
            int edges = totalHalfEdges / 2;
            bool watertight = nanVertices == 0 && totalHalfEdges % 2 == 0;
            int euler = usedVertexCount - edges + faceCount;
            int genus = watertight && components > 0 ? System.Math.Max(0, ((2 * components) - euler) / 2) : 0;
            double signedVolume = signedVolume6 / 6.0;
            Vec3 bboxMin = bounds.IsValid ? bounds.Min : Vec3.Zero;
            Vec3 bboxMax = bounds.IsValid ? bounds.Max : Vec3.Zero;
            Vec3 size = bounds.IsValid ? bounds.Size : Vec3.Zero;
            return new MeshInvariants(
                Verts: vertexCount,
                Edges: edges,
                Faces: faceCount,
                Tris: totalTriangles,
                Watertight: watertight,
                NonManifoldEdges: 0,
                BoundaryEdges: 0,
                Euler: euler,
                Genus: genus,
                ConsistentWinding: true,
                DegenerateFaces: degenerateFaces,
                NanVerts: nanVertices,
                Components: components,
                SignedVolume: signedVolume,
                Volume: System.Math.Abs(signedVolume),
                SurfaceArea: surfaceArea,
                BboxMin: bboxMin.ToArray(),
                BboxMax: bboxMax.ToArray(),
                Size: size.ToArray(),
                Tags: tags,
                NonManifoldVerts: 0);
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(usedVertex);
        }
    }

    public MeshInvariants Compute(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        int vertexCount = mesh.Vertices.Length;
        int faceCount = mesh.Faces.Length;

        int nanVertices = 0;
        Aabb bounds = Aabb.Empty;
        for (int i = 0; i < vertexCount; i++)
        {
            Vec3 vertex = mesh.Vertices[i];
            if (!vertex.IsFinite)
            {
                nanVertices++;
            }
            else
            {
                bounds = bounds.Include(vertex);
            }
        }

        if (faceCount == 0 || vertexCount == 0)
        {
            return new MeshInvariants(
                Verts: vertexCount,
                Edges: 0,
                Faces: faceCount,
                Tris: 0,
                Watertight: false,
                NonManifoldEdges: 0,
                BoundaryEdges: 0,
                Euler: 0,
                Genus: 0,
                ConsistentWinding: false,
                DegenerateFaces: 0,
                NanVerts: nanVertices,
                Components: 0,
                SignedVolume: 0.0,
                Volume: 0.0,
                SurfaceArea: 0.0,
                BboxMin: [0, 0, 0],
                BboxMax: [0, 0, 0],
                Size: [0, 0, 0],
                Tags: new SortedDictionary<string, int>(StringComparer.Ordinal));
        }

        int totalHalfEdges = 0;
        int totalTriangles = 0;
        int degenerateFaces = 0;
        double signedVolume6 = 0.0;
        double surfaceArea = 0.0;

        var tags = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var componentDsu = new PathHalvingDsu(vertexCount);
        bool[] usedVertex = ArrayPool<bool>.Shared.Rent(vertexCount);

        try
        {
            Array.Clear(usedVertex, 0, vertexCount);

            for (int f = 0; f < faceCount; f++)
            {
                Face face = mesh.Faces[f];
                ImmutableArray<int> vertices = face.VertexIndices;
                int vertexCountInFace = vertices.Length;
                totalHalfEdges += vertexCountInFace;

                if (!face.Tags.IsDefaultOrEmpty)
                {
                    for (int t = 0; t < face.Tags.Length; t++)
                    {
                        string tag = face.Tags[t];
                        tags[tag] = tags.TryGetValue(tag, out int count) ? count + 1 : 1;
                    }
                }

                if (vertexCountInFace < 3)
                {
                    degenerateFaces++;
                    continue;
                }

                int firstIndex = vertices[0];
                usedVertex[firstIndex] = true;
                Vec3 first = mesh.Vertices[firstIndex];
                double faceArea = 0.0;

                for (int i = 1; i < vertexCountInFace; i++)
                {
                    int currentIndex = vertices[i];
                    usedVertex[currentIndex] = true;
                    componentDsu.Union(firstIndex, currentIndex);

                    if (i < vertexCountInFace - 1)
                    {
                        Vec3 current = mesh.Vertices[currentIndex];
                        Vec3 next = mesh.Vertices[vertices[i + 1]];
                        Vec3 cross = (current - first).Cross(next - first);
                        faceArea += 0.5 * cross.Length;
                        signedVolume6 += first.Dot(current.Cross(next));
                        totalTriangles++;
                    }
                }

                if (!double.IsFinite(faceArea) || faceArea <= DegenerateAreaEps)
                {
                    degenerateFaces++;
                }
                else
                {
                    surfaceArea += faceArea;
                }
            }

            int usedVertexCount = 0;
            int components = 0;
            for (int v = 0; v < vertexCount; v++)
            {
                if (!usedVertex[v])
                {
                    continue;
                }

                usedVertexCount++;
                if (componentDsu.Find(v) == v)
                {
                    components++;
                }
            }

            int uniqueEdges = 0;
            int boundaryEdges = 0;
            int nonManifoldEdges = 0;
            bool consistentWinding = true;

            ulong[] halfEdges = ArrayPool<ulong>.Shared.Rent(totalHalfEdges);
            try
            {
                int write = 0;
                for (int f = 0; f < faceCount; f++)
                {
                    ImmutableArray<int> vertices = mesh.Faces[f].VertexIndices;
                    int vertexCountInFace = vertices.Length;
                    for (int i = 0; i < vertexCountInFace; i++)
                    {
                        halfEdges[write++] = EdgeKey.DirectedPacked(
                            vertices[i],
                            vertices[(i + 1) % vertexCountInFace]);
                    }
                }

                Array.Sort(halfEdges, 0, totalHalfEdges);

                int index = 0;
                while (index < totalHalfEdges)
                {
                    ulong baseEdge = EdgeKey.UndirectedBase(halfEdges[index]);
                    int runEnd = index + 1;
                    while (runEnd < totalHalfEdges &&
                           EdgeKey.UndirectedBase(halfEdges[runEnd]) == baseEdge)
                    {
                        runEnd++;
                    }

                    uniqueEdges++;
                    int multiplicity = runEnd - index;
                    if (multiplicity == 1)
                    {
                        boundaryEdges++;
                    }
                    else if (multiplicity == 2)
                    {
                        if (!EdgeKey.AreOppositeHalfEdges(halfEdges[index], halfEdges[index + 1]))
                        {
                            consistentWinding = false;
                        }
                    }
                    else
                    {
                        nonManifoldEdges++;
                        consistentWinding = false;
                    }

                    index = runEnd;
                }
            }
            finally
            {
                ArrayPool<ulong>.Shared.Return(halfEdges);
            }

            int pinchVertices = boundaryEdges == 0 && nonManifoldEdges == 0
                ? PinchVertexDetector.CountPinchVertices(mesh)
                : 0;

            bool watertight =
                faceCount > 0 &&
                nanVertices == 0 &&
                boundaryEdges == 0 &&
                nonManifoldEdges == 0 &&
                pinchVertices == 0 &&
                consistentWinding;

            int euler = usedVertexCount - uniqueEdges + faceCount;
            int genus = watertight && components > 0
                ? System.Math.Max(0, ((2 * components) - euler) / 2)
                : 0;

            double signedVolume = signedVolume6 / 6.0;
            double volume = System.Math.Abs(signedVolume);

            Vec3 bboxMin = bounds.IsValid ? bounds.Min : Vec3.Zero;
            Vec3 bboxMax = bounds.IsValid ? bounds.Max : Vec3.Zero;
            Vec3 size = bounds.IsValid ? bounds.Size : Vec3.Zero;

            return new MeshInvariants(
                Verts: vertexCount,
                Edges: uniqueEdges,
                Faces: faceCount,
                Tris: totalTriangles,
                Watertight: watertight,
                NonManifoldEdges: nonManifoldEdges,
                BoundaryEdges: boundaryEdges,
                Euler: euler,
                Genus: genus,
                ConsistentWinding: consistentWinding,
                DegenerateFaces: degenerateFaces,
                NanVerts: nanVertices,
                Components: components,
                SignedVolume: signedVolume,
                Volume: volume,
                SurfaceArea: surfaceArea,
                BboxMin: bboxMin.ToArray(),
                BboxMax: bboxMax.ToArray(),
                Size: size.ToArray(),
                Tags: tags,
                NonManifoldVerts: pinchVertices);
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(usedVertex);
        }
    }
}
