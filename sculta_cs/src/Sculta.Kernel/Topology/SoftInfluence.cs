using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Topology;

/// <summary>Distance metric used by <see cref="SoftInfluence.ComputeWeights"/>.</summary>
public enum InfluenceDistance : byte
{
    /// <summary>Shortest path distance along polygon edges (weighted by Euclidean edge length).</summary>
    Edges = 0,
    /// <summary>Direct 3D Euclidean distance through space.</summary>
    Volume = 1
}

/// <summary>
/// Non-mutating soft-selection smoothstep proximity weights for proportional mesh editing
/// (upstream <c>influence.rs</c>).
/// </summary>
public static class SoftInfluence
{
    public static double[] ComputeWeights(
        PolyMesh mesh,
        ReadOnlySpan<int> seeds,
        double radius,
        InfluenceDistance mode)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (!double.IsFinite(radius) || radius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius), radius, "soft_weights: radius must be finite and positive.");
        }

        int nv = mesh.Vertices.Length;
        for (int i = 0; i < seeds.Length; i++)
        {
            int s = seeds[i];
            if ((uint)s >= (uint)nv)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(seeds), s, $"soft_weights: seed index {s} out of range (verts={nv}).");
            }
        }

        for (int vi = 0; vi < nv; vi++)
        {
            if (!mesh.Vertices[vi].IsFinite)
            {
                throw new InvalidOperationException(
                    $"soft_weights: vertex {vi} has non-finite position.");
            }
        }

        double[] weights = new double[nv];
        if (seeds.IsEmpty)
        {
            return weights;
        }

        if (mode == InfluenceDistance.Volume)
        {
            for (int vi = 0; vi < nv; vi++)
            {
                Vec3 p = mesh.Vertices[vi];
                double minD = double.PositiveInfinity;
                for (int i = 0; i < seeds.Length; i++)
                {
                    double d = p.DistanceTo(mesh.Vertices[seeds[i]]);
                    if (d < minD)
                    {
                        minD = d;
                    }
                }

                weights[vi] = SmoothstepFalloff(minD, radius);
            }

            return weights;
        }

        var adj = new List<(int Neighbor, double Weight)>[nv];
        for (int i = 0; i < nv; i++)
        {
            adj[i] = [];
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> verts = mesh.Faces[fi].VertexIndices;
            int n = verts.Length;
            for (int i = 0; i < n; i++)
            {
                int u = verts[i];
                int v = verts[(i + 1) % n];
                if (u == v || (uint)u >= (uint)nv || (uint)v >= (uint)nv)
                {
                    continue;
                }

                double len = mesh.Vertices[u].DistanceTo(mesh.Vertices[v]);
                adj[u].Add((v, len));
                adj[v].Add((u, len));
            }
        }

        for (int i = 0; i < nv; i++)
        {
            List<(int Neighbor, double Weight)> list = adj[i];
            if (list.Count <= 1)
            {
                continue;
            }

            list.Sort(static (a, b) =>
            {
                int cmp = a.Neighbor.CompareTo(b.Neighbor);
                return cmp != 0 ? cmp : a.Weight.CompareTo(b.Weight);
            });
            int write = 1;
            for (int read = 1; read < list.Count; read++)
            {
                if (list[read].Neighbor != list[write - 1].Neighbor)
                {
                    list[write++] = list[read];
                }
            }

            if (write < list.Count)
            {
                list.RemoveRange(write, list.Count - write);
            }
        }

        double[] dist = new double[nv];
        Array.Fill(dist, double.PositiveInfinity);
        var pq = new PriorityQueue<int, (double Dist, int Vert)>();

        for (int i = 0; i < seeds.Length; i++)
        {
            int s = seeds[i];
            if (dist[s] > 0.0)
            {
                dist[s] = 0.0;
                pq.Enqueue(s, (0.0, s));
            }
        }

        while (pq.TryDequeue(out int u, out (double Dist, int Vert) prio))
        {
            double d = prio.Dist;
            if (d > dist[u] || d >= radius)
            {
                continue;
            }

            foreach ((int v, double w) in adj[u])
            {
                double nd = d + w;
                if (nd < dist[v] && nd < radius)
                {
                    dist[v] = nd;
                    pq.Enqueue(v, (nd, v));
                }
            }
        }

        for (int i = 0; i < nv; i++)
        {
            weights[i] = SmoothstepFalloff(dist[i], radius);
        }

        return weights;
    }

    private static double SmoothstepFalloff(double dist, double radius)
    {
        if (dist <= 0.0)
        {
            return 1.0;
        }

        if (dist >= radius)
        {
            return 0.0;
        }

        double t = dist / radius;
        return 1.0 - (t * t * (3.0 - (2.0 * t)));
    }
}
