using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Sculta.Kernel.Invariants;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Topology;

/// <summary>Output of <see cref="EdgeFanSplitter.Split"/>.</summary>
public sealed record EdgeFanSplit(PolyMesh Mesh, ImmutableArray<int> SourceVertices);

/// <summary>
/// Cuts a closed surface open along chosen edges by duplicating vertices (upstream <c>edge_split.rs</c>).
/// </summary>
public static class EdgeFanSplitter
{
    private readonly record struct Corner(int Face, int From, int To);

    public static EdgeFanSplit Split(PolyMesh mesh, ReadOnlySpan<(int U, int V)> edges)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        CheckClosed(mesh);

        int nv = mesh.Vertices.Length;
        var rings = new SortedDictionary<int, List<Corner>>();
        var chosen = new HashSet<ulong>(EdgeKeyComparer.Instance);

        for (int i = 0; i < edges.Length; i++)
        {
            var (u, v) = edges[i];
            if (u == v || (uint)u >= (uint)nv || (uint)v >= (uint)nv)
            {
                throw new ArgumentException($"split edges: ({u}, {v}) is not a valid edge.");
            }

            chosen.Add(EdgeKey.Undirected(u, v));
            if (!rings.ContainsKey(u)) rings[u] = [];
            if (!rings.ContainsKey(v)) rings[v] = [];
        }

        var edgeFaces = new Dictionary<ulong, List<int>>(EdgeKeyComparer.Instance);
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            int n = fv.Length;
            for (int i = 0; i < n; i++)
            {
                int v = fv[i];
                int from = fv[(i + n - 1) % n];
                int to = fv[(i + 1) % n];
                if (rings.TryGetValue(v, out List<Corner>? ring))
                {
                    ring.Add(new Corner(fi, from, to));
                }

                ulong key = EdgeKey.Undirected(v, to);
                if (chosen.Contains(key))
                {
                    if (!edgeFaces.TryGetValue(key, out List<int>? list))
                    {
                        list = [];
                        edgeFaces[key] = list;
                    }

                    list.Add(fi);
                }
            }
        }

        for (int i = 0; i < edges.Length; i++)
        {
            var (u, v) = edges[i];
            if (!edgeFaces.ContainsKey(EdgeKey.Undirected(u, v)))
            {
                throw new InvalidOperationException($"split edges: ({u}, {v}) is not an edge of the mesh.");
            }
        }

        var verts = mesh.Vertices.ToList();
        var faceVerts = new int[mesh.Faces.Length][];
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            faceVerts[fi] = [.. mesh.Faces[fi].VertexIndices];
        }

        var sourceVertices = new List<int>(nv);
        for (int i = 0; i < nv; i++) sourceVertices.Add(i);

        foreach ((int v, List<Corner> ring) in rings)
        {
            List<List<int>> groups = GroupsAround(ring, w => chosen.Contains(EdgeKey.Undirected(v, w)));
            for (int g = 1; g < groups.Count; g++)
            {
                int copy = verts.Count;
                verts.Add(mesh.Vertices[v]);
                sourceVertices.Add(v);
                foreach (int fi in groups[g])
                {
                    int[] arr = faceVerts[fi];
                    for (int k = 0; k < arr.Length; k++)
                    {
                        if (arr[k] == v)
                        {
                            arr[k] = copy;
                        }
                    }
                }
            }
        }

        for (int i = 0; i < edges.Length; i++)
        {
            var (u, v) = edges[i];
            List<int> faces = edgeFaces[EdgeKey.Undirected(u, v)];
            (int EndU, int EndV) Ends(int fi)
            {
                ImmutableArray<int> orig = mesh.Faces[fi].VertexIndices;
                int cu = orig.IndexOf(u);
                int cv = orig.IndexOf(v);
                return (cu >= 0 ? faceVerts[fi][cu] : -1, cv >= 0 ? faceVerts[fi][cv] : -1);
            }

            var first = Ends(faces[0]);
            bool staysClosed = true;
            for (int j = 1; j < faces.Count; j++)
            {
                if (Ends(faces[j]) != first)
                {
                    staysClosed = false;
                    break;
                }
            }

            if (staysClosed)
            {
                throw new InvalidOperationException(
                    $"split edges: cutting only ({u}, {v}) opens nothing; the cut must continue at one of its ends.");
            }
        }

        var builder = new PolyMeshBuilder(verts.Count, mesh.Faces.Length)
        {
            SmoothAngleDeg = mesh.SmoothAngleDeg,
            WeightedNormals = mesh.WeightedNormals,
            RenderMeta = mesh.RenderMeta,
        };
        foreach (MaterialDescriptor mat in mesh.Materials) builder.AddMaterial(mat);
        foreach (AnalyticSurface surf in mesh.Surfaces) builder.AddSurface(surf);
        foreach (var p in verts) builder.AddVertex(p);

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face orig = mesh.Faces[fi];
            builder.AddFace(
                faceVerts[fi],
                orig.OpId,
                materialId: orig.MaterialId,
                explicitLineage: orig.Lineage,
                uvs: orig.Uvs,
                colors: orig.Colors);
            if (orig.Surface.HasValue)
            {
                builder.SetFaceSurface(fi, orig.Surface);
            }
        }

        return new EdgeFanSplit(builder.Build(), [.. sourceVertices]);
    }

    private static void CheckClosed(PolyMesh mesh)
    {
        if (mesh.Faces.IsEmpty)
        {
            throw new InvalidOperationException("split edges: the mesh is empty.");
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            if (fv.Length < 3)
            {
                throw new InvalidOperationException($"split edges: face {fi} is degenerate.");
            }

            for (int i = 0; i < fv.Length; i++)
            {
                if ((uint)fv[i] >= (uint)mesh.Vertices.Length)
                {
                    throw new InvalidOperationException(
                        $"split edges: face {fi} uses a vertex that does not exist.");
                }

                for (int j = i + 1; j < fv.Length; j++)
                {
                    if (fv[i] == fv[j])
                    {
                        throw new InvalidOperationException($"split edges: face {fi} is degenerate.");
                    }
                }
            }
        }

        MeshInvariants inv = new MeshInvariantsVerifier().Compute(mesh);
        if (!inv.Watertight || !inv.ConsistentWinding || inv.BoundaryEdges > 0 || inv.NonManifoldEdges > 0 || inv.NonManifoldVerts > 0)
        {
            throw new InvalidOperationException(
                "split edges: the mesh must be a closed, consistently wound manifold.");
        }
    }

    private static List<List<int>> GroupsAround(List<Corner> ring, Func<int, bool> isCut)
    {
        var entering = new Dictionary<int, Corner>(ring.Count);
        int startIdx = -1;
        for (int i = 0; i < ring.Count; i++)
        {
            entering[ring[i].From] = ring[i];
            if (startIdx < 0 && isCut(ring[i].From))
            {
                startIdx = i;
            }
        }

        if (startIdx < 0)
        {
            return [];
        }

        var groups = new List<List<int>>();
        Corner at = ring[startIdx];
        for (int step = 0; step < ring.Count; step++)
        {
            if (groups.Count > 0 && !isCut(at.From))
            {
                groups[^1].Add(at.Face);
            }
            else
            {
                groups.Add([at.Face]);
            }

            at = entering[at.To];
        }

        groups.Sort(static (a, b) => a.Min().CompareTo(b.Min()));
        return groups;
    }
}
