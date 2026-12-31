using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations.Internal;

/// <summary>
/// Zero-dictionary, sort-based Catmull-Clark subdivision preserving face
/// materials and tags, with optional sharp-crease preservation.
/// </summary>
internal static class CatmullClarkWorker
{
    public static PolyMesh Subdivide(
        PolyMesh mesh,
        int levels,
        bool preserveCreases,
        double creaseAngleDeg,
        uint opId)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty || levels <= 0)
        {
            return mesh;
        }

        int clampedLevels = System.Math.Clamp(levels, 1, 4);
        double? creaseCos = preserveCreases
            ? System.Math.Cos(System.Math.Clamp(creaseAngleDeg, 5.0, 175.0) * (System.Math.PI / 180.0))
            : null;

        PolyMesh current = mesh;
        for (int i = 0; i < clampedLevels; i++)
        {
            current = Step(current, creaseCos, opId);
        }

        return current;
    }

    private static PolyMesh Step(PolyMesh mesh, double? creaseCos, uint opId)
    {
        int nVerts = mesh.Vertices.Length;
        int nFaces = mesh.Faces.Length;

        var facePoints = new Vec3[nFaces];
        var faceNormals = new Vec3[nFaces];
        int halfEdgeTotal = 0;

        for (int fi = 0; fi < nFaces; fi++)
        {
            facePoints[fi] = mesh.ComputeFaceCentroid(fi);
            faceNormals[fi] = mesh.ComputeFaceNormal(fi);
            halfEdgeTotal += mesh.Faces[fi].VertexCount;
        }

        var rawEdges = new List<(ulong Key, int U, int V, int FaceIndex)>(halfEdgeTotal);
        for (int fi = 0; fi < nFaces; fi++)
        {
            var fv = mesh.Faces[fi].VertexIndices;
            int m = fv.Length;
            for (int k = 0; k < m; k++)
            {
                int a = fv[k];
                int b = fv[(k + 1) % m];
                int lo = a < b ? a : b;
                int hi = a < b ? b : a;
                rawEdges.Add((EdgeKey.Undirected(lo, hi), lo, hi, fi));
            }
        }

        rawEdges.Sort(static (x, y) =>
        {
            int c = x.Key.CompareTo(y.Key);
            return c != 0 ? c : x.FaceIndex.CompareTo(y.FaceIndex);
        });

        var edges = new List<EdgeRecord>(halfEdgeTotal / 2);
        var edgeKeys = new List<ulong>(halfEdgeTotal / 2);

        var avgFaceSum = new Vec3[nVerts];
        var faceValence = new int[nVerts];
        var avgMidSum = new Vec3[nVerts];
        var edgeValence = new int[nVerts];
        var creaseSum = new Vec3[nVerts];
        var creaseValence = new int[nVerts];

        for (int fi = 0; fi < nFaces; fi++)
        {
            var fv = mesh.Faces[fi].VertexIndices;
            Vec3 fp = facePoints[fi];
            for (int k = 0; k < fv.Length; k++)
            {
                int vi = fv[k];
                avgFaceSum[vi] += fp;
                faceValence[vi]++;
            }
        }

        int idx = 0;
        while (idx < rawEdges.Count)
        {
            ulong key = rawEdges[idx].Key;
            int end = idx + 1;
            while (end < rawEdges.Count && rawEdges[end].Key == key)
            {
                end++;
            }

            int u = rawEdges[idx].U;
            int v = rawEdges[idx].V;
            int f0 = rawEdges[idx].FaceIndex;
            int f1 = (end - idx >= 2) ? rawEdges[idx + 1].FaceIndex : -1;

            Vec3 pu = mesh.Vertices[u];
            Vec3 pv = mesh.Vertices[v];
            Vec3 mid = (pu + pv) * 0.5;

            bool isBoundary = f1 < 0;
            bool isCrease = isBoundary ||
                (creaseCos.HasValue && f1 >= 0 && faceNormals[f0].Dot(faceNormals[f1]) < creaseCos.Value);

            Vec3 edgePoint = isCrease
                ? mid
                : (pu + pv + facePoints[f0] + facePoints[f1]) * 0.25;

            edges.Add(new EdgeRecord(u, v, edgePoint));
            edgeKeys.Add(key);

            avgMidSum[u] += mid;
            edgeValence[u]++;
            avgMidSum[v] += mid;
            edgeValence[v]++;

            if (isCrease)
            {
                creaseSum[u] += pv;
                creaseValence[u]++;
                creaseSum[v] += pu;
                creaseValence[v]++;
            }

            idx = end;
        }

        var builder = PolyMeshBuilder.FromTemplate(mesh);

        for (int vi = 0; vi < nVerts; vi++)
        {
            Vec3 orig = mesh.Vertices[vi];
            Vec3 updated;

            if (creaseValence[vi] >= 3)
            {
                updated = orig;
            }
            else if (creaseValence[vi] == 2)
            {
                updated = (orig * 0.75) + (creaseSum[vi] * 0.125);
            }
            else if (faceValence[vi] > 0 && edgeValence[vi] > 0)
            {
                double n = edgeValence[vi];
                Vec3 fAvg = avgFaceSum[vi] / faceValence[vi];
                Vec3 rAvg = avgMidSum[vi] / n;
                updated = (fAvg + (2.0 * rAvg) + ((n - 3.0) * orig)) / n;
            }
            else
            {
                updated = orig;
            }

            builder.AddVertex(updated);
        }

        int faceOffset = nVerts;
        for (int fi = 0; fi < nFaces; fi++)
        {
            builder.AddVertex(facePoints[fi]);
        }

        int edgeOffset = nVerts + nFaces;
        for (int ei = 0; ei < edges.Count; ei++)
        {
            builder.AddVertex(edges[ei].Point);
        }

        int FindEdgeVertex(int a, int b)
        {
            int pos = edgeKeys.BinarySearch(EdgeKey.Undirected(a, b));
            if (pos < 0)
            {
                throw new InvalidOperationException("Catmull-Clark: missing edge entry.");
            }

            return edgeOffset + pos;
        }

        ulong nextLineage = mesh.NextLineage;
        for (int fi = 0; fi < nFaces; fi++)
        {
            Face f = mesh.Faces[fi];
            var fv = f.VertexIndices;
            int m = fv.Length;
            int fpIdx = faceOffset + fi;

            for (int k = 0; k < m; k++)
            {
                int prev = fv[(k - 1 + m) % m];
                int curr = fv[k];
                int next = fv[(k + 1) % m];

                int ePrev = FindEdgeVertex(prev, curr);
                int eNext = FindEdgeVertex(curr, next);

                builder.AddRawFace(new Face(
                    [curr, eNext, fpIdx, ePrev],
                    new LineageId(nextLineage++),
                    opId,
                    f.MaterialId,
                    f.Tags));
            }
        }

        return builder.Build();
    }

    private readonly record struct EdgeRecord(int U, int V, Vec3 Point);
}
