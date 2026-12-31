using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

internal static class MeshTestData
{
    public static void AssertWatertight(PolyMesh mesh)
    {
        Assert.False(mesh.IsEmpty);

        var counts = new Dictionary<ulong, int>();
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            ImmutableArray<int> vertices = mesh.Faces[f].VertexIndices;
            Assert.True(vertices.Length >= 3, $"Face {f} has fewer than 3 vertices.");
            Assert.True(mesh.ComputeFaceArea(f) > 1e-12, $"Face {f} is degenerate.");

            for (int i = 0; i < vertices.Length; i++)
            {
                ulong key = EdgeKey.Undirected(vertices[i], vertices[(i + 1) % vertices.Length]);
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }

        foreach (KeyValuePair<ulong, int> entry in counts)
        {
            Assert.True(
                entry.Value == 2,
                $"Edge {entry.Key >> 32}->{entry.Key & 0xFFFF_FFFFUL} has {entry.Value} incident faces.");
        }
    }

    public static double SignedVolume(PolyMesh mesh)
    {
        double volume6 = 0.0;
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            ImmutableArray<int> vertices = mesh.Faces[f].VertexIndices;
            if (vertices.Length < 3)
            {
                continue;
            }

            Vec3 origin = mesh.Vertices[vertices[0]];
            for (int i = 1; i < vertices.Length - 1; i++)
            {
                Vec3 a = mesh.Vertices[vertices[i]];
                Vec3 b = mesh.Vertices[vertices[i + 1]];
                volume6 += origin.Dot(a.Cross(b));
            }
        }

        return volume6 / 6.0;
    }

    public static void AssertClose(double expected, double actual, double relativeTolerance = 1e-9)
    {
        double tolerance = System.Math.Max(1e-12, System.Math.Abs(expected) * relativeTolerance);
        Assert.True(
            System.Math.Abs(expected - actual) <= tolerance,
            $"Expected {expected:R} +/- {tolerance:R}, got {actual:R}.");
    }

    public static int FaceCountWithTag(PolyMesh mesh, string tag)
    {
        int count = 0;
        for (int i = 0; i < mesh.Faces.Length; i++)
        {
            if (mesh.Faces[i].HasTag(tag))
            {
                count++;
            }
        }

        return count;
    }
}
