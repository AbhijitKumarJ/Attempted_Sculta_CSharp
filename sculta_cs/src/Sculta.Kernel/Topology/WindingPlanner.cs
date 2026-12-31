using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace Sculta.Kernel.Topology;

/// <summary>One edge-connected polygon component produced by <see cref="WindingPlanner"/>.</summary>
public sealed record WindingComponent(ImmutableArray<int> Faces, bool Closed);

/// <summary>Relative face-flip plan and edge-connected component breakdown for indexed polygon loops.</summary>
public sealed record WindingPlan(ImmutableArray<bool> Flip, ImmutableArray<WindingComponent> Components);

/// <summary>
/// Read-only boundary and relative winding analysis for indexed polygon loops (upstream <c>boundary.rs</c>).
/// </summary>
public static class WindingPlanner
{
    public static WindingPlan ComputeStrict(IReadOnlyList<IReadOnlyList<int>> loops) =>
        Build(loops, strict: true);

    internal static WindingPlan ComputeBestEffort(IReadOnlyList<IReadOnlyList<int>> loops) =>
        Build(loops, strict: false);

    private static (int A, int B) UndirEdge(int a, int b) => a < b ? (a, b) : (b, a);

    private static WindingPlan Build(IReadOnlyList<IReadOnlyList<int>> loops, bool strict)
    {
        int nf = loops.Count;
        var adjEdges = new SortedDictionary<(int A, int B), List<(int Face, bool Forward)>>();

        for (int fi = 0; fi < nf; fi++)
        {
            IReadOnlyList<int> verts = loops[fi];
            int n = verts.Count;
            if (strict)
            {
                if (n < 3)
                {
                    throw new InvalidOperationException($"winding_plan: face {fi} has fewer than 3 vertices");
                }

                for (int i = 0; i < n; i++)
                {
                    for (int j = i + 1; j < n; j++)
                    {
                        if (verts[i] == verts[j])
                        {
                            throw new InvalidOperationException(
                                $"winding_plan: face {fi} contains duplicate vertex {verts[i]}");
                        }
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                int u = verts[i];
                int v = verts[(i + 1) % n];
                var key = UndirEdge(u, v);
                if (!adjEdges.TryGetValue(key, out List<(int Face, bool Forward)>? list))
                {
                    list = [];
                    adjEdges[key] = list;
                }

                list.Add((fi, u < v));
            }
        }

        var faceAdj = new List<(int Neighbor, bool NeedFlipRel)>[nf];
        for (int i = 0; i < nf; i++)
        {
            faceAdj[i] = [];
        }

        foreach (((int u, int v), List<(int Face, bool Forward)> list) in adjEdges)
        {
            if (list.Count > 2)
            {
                if (strict)
                {
                    throw new InvalidOperationException(
                        $"winding_plan: non-manifold edge ({u}, {v}) shared by {list.Count} faces");
                }

                continue;
            }

            if (list.Count == 2)
            {
                var (f0, d0) = list[0];
                var (f1, d1) = list[1];
                if (f0 == f1)
                {
                    if (strict)
                    {
                        throw new InvalidOperationException(
                            $"winding_plan: face {f0} reuses edge ({u}, {v})");
                    }

                    continue;
                }

                bool needFlipRel = d0 == d1;
                faceAdj[f0].Add((f1, needFlipRel));
                faceAdj[f1].Add((f0, needFlipRel));
            }
        }

        bool[] visited = new bool[nf];
        bool[] flip = new bool[nf];
        var components = ImmutableArray.CreateBuilder<WindingComponent>();
        var queue = new Queue<int>();

        for (int start = 0; start < nf; start++)
        {
            if (visited[start])
            {
                continue;
            }

            var compFaces = new List<int>();
            visited[start] = true;
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                int u = queue.Dequeue();
                compFaces.Add(u);
                foreach ((int v, bool needFlipRel) in faceAdj[u])
                {
                    bool expected = flip[u] ^ needFlipRel;
                    if (!visited[v])
                    {
                        visited[v] = true;
                        flip[v] = expected;
                        queue.Enqueue(v);
                    }
                    else if (strict && flip[v] != expected)
                    {
                        throw new InvalidOperationException(
                            $"winding_plan: contradictory winding cycle between faces {u} and {v}");
                    }
                }
            }

            var compEdges = new Dictionary<(int A, int B), int>(IntPairComparer.Instance);
            foreach (int fi in compFaces)
            {
                IReadOnlyList<int> verts = loops[fi];
                int n = verts.Count;
                for (int i = 0; i < n; i++)
                {
                    var key = UndirEdge(verts[i], verts[(i + 1) % n]);
                    compEdges[key] = compEdges.TryGetValue(key, out int c) ? c + 1 : 1;
                }
            }

            bool closed = compEdges.Count > 0 && compEdges.Values.All(c => c == 2);
            components.Add(new WindingComponent([.. compFaces], closed));
        }

        return new WindingPlan([.. flip], components.ToImmutable());
    }
}
