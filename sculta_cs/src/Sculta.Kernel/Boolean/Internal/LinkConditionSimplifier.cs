using System;
using System.Collections.Generic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Boolean.Internal;

/// <summary>
/// Collapses redundant interior coplanar vertices introduced by planar CSG
/// splits while respecting the topological link condition
/// <c>Link(u) ∩ Link(v) = Link(uv)</c>.
/// </summary>
internal static class LinkConditionSimplifier
{
    private const double CoplanarDotThreshold = 0.99999;

    public static PolyMesh SimplifyCoplanar(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        if (mesh.Faces.Length < 12)
        {
            return mesh;
        }

        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            if (mesh.Faces[f].VertexCount != 3)
            {
                return mesh;
            }
        }

        int vertexCount = mesh.Vertices.Length;
        int faceCount = mesh.Faces.Length;
        var normals = new Vec3[faceCount];
        var active = new bool[faceCount];
        var vertexTriangles = new List<int>[vertexCount];
        for (int v = 0; v < vertexCount; v++)
        {
            vertexTriangles[v] = new List<int>(8);
        }

        var triangleVertices = new (int A, int B, int C)[faceCount];
        for (int f = 0; f < faceCount; f++)
        {
            var indices = mesh.Faces[f].VertexIndices;
            triangleVertices[f] = (indices[0], indices[1], indices[2]);
            normals[f] = mesh.ComputeFaceNormal(f);
            active[f] = true;
            vertexTriangles[indices[0]].Add(f);
            vertexTriangles[indices[1]].Add(f);
            vertexTriangles[indices[2]].Add(f);
        }

        var vertexPositions = new Vec3[vertexCount];
        for (int v = 0; v < vertexCount; v++)
        {
            vertexPositions[v] = mesh.Vertices[v];
        }

        bool collapsedAny = false;

        for (int u = 0; u < vertexCount; u++)
        {
            List<int> incident = vertexTriangles[u];
            if (incident.Count < 3)
            {
                continue;
            }

            if (!IsFlatInteriorVertex(
                    u,
                    incident,
                    active,
                    normals,
                    mesh,
                    out Vec3 planeNormal,
                    out int targetVertex))
            {
                continue;
            }

            if (targetVertex < 0 ||
                !SatisfiesLinkCondition(
                    u,
                    targetVertex,
                    incident,
                    vertexTriangles[targetVertex],
                    active,
                    triangleVertices))
            {
                continue;
            }

            if (!PreservesOrientation(
                    u,
                    targetVertex,
                    incident,
                    active,
                    triangleVertices,
                    vertexPositions,
                    planeNormal))
            {
                continue;
            }

            for (int i = 0; i < incident.Count; i++)
            {
                int f = incident[i];
                if (!active[f])
                {
                    continue;
                }

                var (a, b, c) = triangleVertices[f];
                if (a == targetVertex || b == targetVertex || c == targetVertex)
                {
                    active[f] = false;
                }
                else
                {
                    if (a == u)
                    {
                        a = targetVertex;
                    }
                    else if (b == u)
                    {
                        b = targetVertex;
                    }
                    else if (c == u)
                    {
                        c = targetVertex;
                    }

                    triangleVertices[f] = (a, b, c);
                    vertexTriangles[targetVertex].Add(f);
                }
            }

            incident.Clear();
            collapsedAny = true;
        }

        return collapsedAny
            ? CompactMesh(mesh, vertexPositions, triangleVertices, active)
            : mesh;
    }

    private static bool IsFlatInteriorVertex(
        int u,
        List<int> incident,
        bool[] active,
        Vec3[] normals,
        PolyMesh mesh,
        out Vec3 referenceNormal,
        out int candidateNeighbor)
    {
        referenceNormal = Vec3.Zero;
        candidateNeighbor = -1;
        ushort referenceMaterial = 0;
        bool initialized = false;

        for (int i = 0; i < incident.Count; i++)
        {
            int f = incident[i];
            if (!active[f])
            {
                continue;
            }

            Face face = mesh.Faces[f];
            if (!initialized)
            {
                referenceNormal = normals[f];
                referenceMaterial = face.MaterialId;
                initialized = true;
                var indices = face.VertexIndices;
                candidateNeighbor = indices[0] != u ? indices[0] : indices[1];
            }
            else if (face.MaterialId != referenceMaterial ||
                     referenceNormal.Dot(normals[f]) < CoplanarDotThreshold)
            {
                return false;
            }
        }

        return initialized && candidateNeighbor >= 0;
    }

    private static bool SatisfiesLinkCondition(
        int u,
        int v,
        List<int> trianglesU,
        List<int> trianglesV,
        bool[] active,
        (int A, int B, int C)[] triangleVertices)
    {
        var neighborsU = new SortedSet<int>();
        int sharedFaces = 0;
        for (int i = 0; i < trianglesU.Count; i++)
        {
            int f = trianglesU[i];
            if (!active[f])
            {
                continue;
            }

            var (a, b, c) = triangleVertices[f];
            if (a != u)
            {
                neighborsU.Add(a);
            }

            if (b != u)
            {
                neighborsU.Add(b);
            }

            if (c != u)
            {
                neighborsU.Add(c);
            }

            if (a == v || b == v || c == v)
            {
                sharedFaces++;
            }
        }

        if (sharedFaces != 2)
        {
            return false;
        }

        var commonNeighbors = new SortedSet<int>();
        for (int i = 0; i < trianglesV.Count; i++)
        {
            int f = trianglesV[i];
            if (!active[f])
            {
                continue;
            }

            var (a, b, c) = triangleVertices[f];
            if (a != u && a != v && neighborsU.Contains(a))
            {
                commonNeighbors.Add(a);
            }

            if (b != u && b != v && neighborsU.Contains(b))
            {
                commonNeighbors.Add(b);
            }

            if (c != u && c != v && neighborsU.Contains(c))
            {
                commonNeighbors.Add(c);
            }
        }

        return commonNeighbors.Count == 2;
    }

    private static bool PreservesOrientation(
        int u,
        int v,
        List<int> trianglesU,
        bool[] active,
        (int A, int B, int C)[] triangleVertices,
        Vec3[] vertices,
        Vec3 referenceNormal)
    {
        for (int i = 0; i < trianglesU.Count; i++)
        {
            int f = trianglesU[i];
            if (!active[f])
            {
                continue;
            }

            var (a, b, c) = triangleVertices[f];
            if (a == v || b == v || c == v)
            {
                continue;
            }

            int na = a == u ? v : a;
            int nb = b == u ? v : b;
            int nc = c == u ? v : c;

            Vec3 cross = (vertices[nb] - vertices[na]).Cross(vertices[nc] - vertices[na]);
            double length = cross.Length;
            if (length <= 1e-13 || (cross / length).Dot(referenceNormal) < CoplanarDotThreshold)
            {
                return false;
            }
        }

        return true;
    }

    private static PolyMesh CompactMesh(
        PolyMesh original,
        Vec3[] vertices,
        (int A, int B, int C)[] triangleVertices,
        bool[] active)
    {
        var remap = new int[vertices.Length];
        Array.Fill(remap, -1);

        var builder = new PolyMeshBuilder(vertices.Length, original.Faces.Length)
        {
            SmoothAngleDeg = original.SmoothAngleDeg,
            WeightedNormals = original.WeightedNormals
        };

        for (int m = 0; m < original.Materials.Length; m++)
        {
            builder.AddMaterial(original.Materials[m]);
        }

        int MapVertex(int oldIndex)
        {
            int mapped = remap[oldIndex];
            if (mapped < 0)
            {
                mapped = builder.AddVertex(vertices[oldIndex]);
                remap[oldIndex] = mapped;
            }

            return mapped;
        }

        for (int f = 0; f < triangleVertices.Length; f++)
        {
            if (!active[f])
            {
                continue;
            }

            var (a, b, c) = triangleVertices[f];
            Face originalFace = original.Faces[f];
            builder.AddFaceWithTags(
                [MapVertex(a), MapVertex(b), MapVertex(c)],
                originalFace.OpId,
                originalFace.Tags,
                originalFace.MaterialId,
                originalFace.Lineage);
        }

        return builder.Build();
    }
}
