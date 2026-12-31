using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Features;

/// <summary>Deterministic, tag-free geometric fact extraction (planes, bores, symmetry, wall thickness).</summary>
public interface IMeshFeatureExtractor
{
    MeshFeatures Extract(PolyMesh mesh);
}

public sealed class MeshFeatureExtractor : IMeshFeatureExtractor
{
    private const double CoplanarCos = 0.9996573; // cos(1.5 degrees)
    private const double AxisCos = 0.996;
    private const int MaxFacesForPlanes = 4096;
    private const int MaxRays = 96;

    public MeshFeatures Extract(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsEmpty)
        {
            return MeshFeatures.Empty;
        }

        Vec3 min = mesh.Bounds.Min;
        Vec3 max = mesh.Bounds.Max;
        Vec3 size = mesh.Bounds.Size;
        double[] bmin = [min.X, min.Y, min.Z];
        double[] bmax = [max.X, max.Y, max.Z];
        double[] sz = [size.X, size.Y, size.Z];
        double[] center = [(min.X + max.X) / 2.0, (min.Y + max.Y) / 2.0, (min.Z + max.Z) / 2.0];
        double diag = size.Length;
        if (!(diag > 1e-12))
        {
            return MeshFeatures.Empty;
        }

        int faceCount = mesh.Faces.Length;
        var normals = new Vec3[faceCount];
        var areas = new double[faceCount];
        var centroids = new Vec3[faceCount];
        double totalArea = 0.0;
        for (int f = 0; f < faceCount; f++)
        {
            normals[f] = mesh.ComputeFaceNormal(f);
            areas[f] = mesh.ComputeFaceArea(f);
            centroids[f] = mesh.ComputeFaceCentroid(f);
            totalArea += areas[f];
        }

        IReadOnlyList<PlanarRegion> planes = DetectPlanes(mesh, normals, areas, centroids, totalArea, diag);
        IReadOnlyList<CylindricalFeature> cylinders = DetectCylinders(mesh, normals, areas, centroids, diag);
        bool[] symmetry = DetectSymmetry(mesh, center, diag);
        WallThicknessReport? wall = EstimateWallThickness(mesh, normals, areas, centroids, diag);

        return new MeshFeatures(bmin, bmax, sz, center, totalArea, symmetry, wall, planes, cylinders);
    }

    private static List<PlanarRegion> DetectPlanes(
        PolyMesh mesh, Vec3[] normals, double[] areas, Vec3[] centroids, double totalArea, double diag)
    {
        int count = System.Math.Min(mesh.Faces.Length, MaxFacesForPlanes);
        double planeTol = System.Math.Max(1e-4 * diag, 1e-6);
        var parent = new int[count];
        for (int i = 0; i < count; i++) parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        for (int i = 0; i < count; i++)
        {
            if (areas[i] <= 1e-12 || normals[i].Length < 0.5) continue;
            for (int j = i + 1; j < count; j++)
            {
                if (areas[j] <= 1e-12 || normals[j].Length < 0.5) continue;
                if (normals[i].Dot(normals[j]) < CoplanarCos) continue;
                if (System.Math.Abs((centroids[j] - centroids[i]).Dot(normals[i])) > planeTol * 2.5) continue;
                int ri = Find(i);
                int rj = Find(j);
                if (ri != rj) parent[System.Math.Max(ri, rj)] = System.Math.Min(ri, rj);
            }
        }

        var groups = new Dictionary<int, List<int>>();
        for (int f = 0; f < count; f++)
        {
            if (areas[f] <= 1e-12) continue;
            int root = Find(f);
            if (!groups.TryGetValue(root, out List<int>? group)) groups[root] = group = [];
            group.Add(f);
        }

        var regions = new List<PlanarRegion>();
        foreach (List<int> group in groups.Values)
        {
            double area = 0.0;
            Vec3 normalSum = Vec3.Zero;
            Vec3 centroidSum = Vec3.Zero;
            Vec3 gmin = new(double.MaxValue, double.MaxValue, double.MaxValue);
            Vec3 gmax = new(double.MinValue, double.MinValue, double.MinValue);
            foreach (int f in group)
            {
                area += areas[f];
                normalSum += normals[f];
                centroidSum += centroids[f] * areas[f];
                var idx = mesh.Faces[f].VertexIndices;
                for (int k = 0; k < idx.Length; k++)
                {
                    Vec3 v = mesh.Vertices[idx[k]];
                    gmin = Vec3.Min(gmin, v);
                    gmax = Vec3.Max(gmax, v);
                }
            }
            if (area < System.Math.Max(totalArea * 1e-5, 1e-10)) continue;
            Vec3 normal = normalSum.Normalized();
            Vec3 centroid = area > 0 ? centroidSum / area : centroidSum;
            double offset = normal.Dot(centroid);
            string orientation = Label(normal);
            regions.Add(new PlanarRegion(
                orientation,
                [normal.X, normal.Y, normal.Z],
                offset,
                area,
                [centroid.X, centroid.Y, centroid.Z],
                [gmin.X, gmin.Y, gmin.Z],
                [gmax.X, gmax.Y, gmax.Z],
                [gmax.X - gmin.X, gmax.Y - gmin.Y, gmax.Z - gmin.Z],
                group.Count));
        }

        regions.Sort((a, b) =>
        {
            int c = b.Area.CompareTo(a.Area);
            if (c != 0) return c;
            c = string.CompareOrdinal(a.Orientation, b.Orientation);
            if (c != 0) return c;
            return a.Offset.CompareTo(b.Offset);
        });
        if (regions.Count > 16) regions.RemoveRange(16, regions.Count - 16);
        return regions;
    }

    private static List<CylindricalFeature> DetectCylinders(
        PolyMesh mesh, Vec3[] normals, double[] areas, Vec3[] centroids, double diag)
    {
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int f = 0; f < mesh.Faces.Length && f < MaxFacesForPlanes; f++)
        {
            var tags = mesh.Faces[f].Tags;
            if (tags.IsDefaultOrEmpty) continue;
            string? kind = null;
            for (int t = 0; t < tags.Length; t++)
            {
                if (tags[t] is "hole" or "bore") { kind = "bore"; break; }
                if (tags[t] is "boss" or "outer") { kind = "boss"; break; }
            }
            if (kind is null) continue;
            if (!groups.TryGetValue(kind, out List<int>? list)) groups[kind] = list = [];
            list.Add(f);
        }

        var result = new List<CylindricalFeature>();
        foreach (var kv in groups)
        {
            Vec3 axisSum = Vec3.Zero;
            foreach (int f in kv.Value)
            {
                Vec3 n = normals[f].Normalized();
                axisSum += new Vec3(System.Math.Abs(n.X), System.Math.Abs(n.Y), System.Math.Abs(n.Z));
            }
            int axisIndex = axisSum.X <= axisSum.Y && axisSum.X <= axisSum.Z ? 0
                : axisSum.Y <= axisSum.Z ? 1 : 2;
            var axis = axisIndex switch
            {
                0 => new Vec3(1, 0, 0),
                1 => new Vec3(0, 1, 0),
                _ => new Vec3(0, 0, 1),
            };
            Vec3 cmin = new(double.MaxValue, double.MaxValue, double.MaxValue);
            Vec3 cmax = new(double.MinValue, double.MinValue, double.MinValue);
            double radius = 0.0;
            foreach (int f in kv.Value)
            {
                var idx = mesh.Faces[f].VertexIndices;
                for (int k = 0; k < idx.Length; k++)
                {
                    Vec3 v = mesh.Vertices[idx[k]];
                    cmin = Vec3.Min(cmin, v);
                    cmax = Vec3.Max(cmax, v);
                    Vec3 axial = axisIndex switch
                    {
                        0 => new Vec3(v.X, 0, 0),
                        1 => new Vec3(0, v.Y, 0),
                        _ => new Vec3(0, 0, v.Z),
                    };
                    radius = System.Math.Max(radius, (v - axial).Length);
                }
            }
            if (!(radius > 1e-5 * diag && radius < 100 * diag)) continue;
            Vec3 ctr = (cmin + cmax) / 2.0;
            double height = axisIndex switch
            {
                0 => cmax.X - cmin.X,
                1 => cmax.Y - cmin.Y,
                _ => cmax.Z - cmin.Z,
            };
            if (!(height > 1e-5 * diag)) continue;
            double[] cc = axisIndex switch
            {
                0 => [ctr.X == double.MaxValue ? 0 : (cmin.Y + cmax.Y) / 2.0, (cmin.Z + cmax.Z) / 2.0, 0],
                1 => [0, (cmin.X + cmax.X) / 2.0, (cmin.Z + cmax.Z) / 2.0],
                _ => [(cmin.X + cmax.X) / 2.0, (cmin.Y + cmax.Y) / 2.0, 0],
            };
            result.Add(new CylindricalFeature(
                kv.Key,
                axisIndex == 0 ? "+x" : axisIndex == 1 ? "+y" : "+z",
                [axis.X, axis.Y, axis.Z],
                cc,
                radius,
                radius * 2.0,
                height,
                360.0,
                kv.Value.Count));
        }

        result.Sort((a, b) =>
        {
            int c = string.CompareOrdinal(a.Kind, b.Kind);
            if (c != 0) return c;
            return b.Radius.CompareTo(a.Radius);
        });
        if (result.Count > 32) result.RemoveRange(32, result.Count - 32);
        return result;
    }

    private static bool[] DetectSymmetry(PolyMesh mesh, double[] center, double diag)
    {
        var result = new bool[3];
        double tol = System.Math.Max(1e-3 * diag, 1e-5);
        int stride = System.Math.Max(1, mesh.Vertices.Length / 2048);
        var vertices = new List<Vec3>();
        for (int i = 0; i < mesh.Vertices.Length; i += stride) vertices.Add(mesh.Vertices[i]);

        for (int axis = 0; axis < 3; axis++)
        {
            bool symmetric = true;
            int misses = 0;
            int maxMisses = System.Math.Max(2, vertices.Count / 100);
            foreach (Vec3 v in vertices)
            {
                var mirrored = new Vec3(
                    axis == 0 ? 2.0 * center[0] - v.X : v.X,
                    axis == 1 ? 2.0 * center[1] - v.Y : v.Y,
                    axis == 2 ? 2.0 * center[2] - v.Z : v.Z);
                bool found = false;
                foreach (Vec3 other in vertices)
                {
                    if ((other - mirrored).Length <= tol) { found = true; break; }
                }
                if (!found && ++misses > maxMisses) { symmetric = false; break; }
            }
            result[axis] = symmetric;
        }
        return result;
    }

    private static WallThicknessReport? EstimateWallThickness(
        PolyMesh mesh, Vec3[] normals, double[] areas, Vec3[] centroids, double diag)
    {
        var triangles = new List<(Vec3 A, Vec3 B, Vec3 C, Vec3 N)>();
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            var idx = mesh.Faces[f].VertexIndices;
            for (int i = 1; i < idx.Length - 1; i++)
            {
                Vec3 a = mesh.Vertices[idx[0]];
                Vec3 b = mesh.Vertices[idx[i]];
                Vec3 c = mesh.Vertices[idx[i + 1]];
                Vec3 cross = (b - a).Cross(c - a);
                if (cross.Length < 1e-14) continue;
                triangles.Add((a, b, c, cross.Normalized()));
            }
        }
        if (triangles.Count == 0) return null;

        var candidates = new List<int>();
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            if (areas[f] > 1e-12) candidates.Add(f);
        }
        if (candidates.Count == 0) return null;
        candidates.Sort((a, b) =>
        {
            int c = areas[b].CompareTo(areas[a]);
            return c != 0 ? c : a.CompareTo(b);
        });
        if (candidates.Count > MaxRays)
        {
            var chosen = new List<int>();
            for (int i = 0; i < MaxRays / 3; i++) chosen.Add(candidates[i]);
            int step = System.Math.Max(1, (candidates.Count - MaxRays / 3) / (MaxRays - chosen.Count));
            for (int i = MaxRays / 3; i < candidates.Count && chosen.Count < MaxRays; i += step) chosen.Add(candidates[i]);
            candidates = chosen;
        }

        double eps = System.Math.Max(1e-5 * diag, 1e-7);
        var distances = new List<double>();
        foreach (int f in candidates)
        {
            Vec3 origin = centroids[f] - normals[f].Normalized() * eps;
            Vec3 dir = -normals[f].Normalized();
            double best = double.PositiveInfinity;
            Vec3 hitNormal = Vec3.Zero;
            foreach (var tri in triangles)
            {
                double t = RayHit(origin, dir, tri);
                if (t > eps && t < best)
                {
                    best = t;
                    hitNormal = tri.N;
                }
            }
            if (double.IsFinite(best) && hitNormal.Dot(normals[f].Normalized()) < -0.5)
            {
                distances.Add(best + eps);
            }
        }
        if (distances.Count == 0) return null;
        distances.Sort();
        return new WallThicknessReport(
            distances[0],
            Quantile(distances, 0.01),
            Quantile(distances, 0.50),
            distances.Count);
    }

    private static double RayHit(Vec3 origin, Vec3 dir, (Vec3 A, Vec3 B, Vec3 C, Vec3 N) tri)
    {
        Vec3 e1 = tri.B - tri.A;
        Vec3 e2 = tri.C - tri.A;
        Vec3 p = dir.Cross(e2);
        double det = e1.Dot(p);
        if (System.Math.Abs(det) < 1e-12) return double.PositiveInfinity;
        double inv = 1.0 / det;
        Vec3 tv = origin - tri.A;
        double u = tv.Dot(p) * inv;
        if (u < 0.0 || u > 1.0) return double.PositiveInfinity;
        Vec3 q = tv.Cross(e1);
        double v = dir.Dot(q) * inv;
        if (v < 0.0 || u + v > 1.0) return double.PositiveInfinity;
        double t = e2.Dot(q) * inv;
        return t > 0.0 ? t : double.PositiveInfinity;
    }

    private static double Quantile(List<double> sorted, double q)
    {
        double pos = q * (sorted.Count - 1);
        int lo = (int)System.Math.Floor(pos);
        int hi = (int)System.Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    private static string Label(Vec3 n)
    {
        if (n.Z >= AxisCos) return "+z";
        if (n.Z <= -AxisCos) return "-z";
        if (n.X >= AxisCos) return "+x";
        if (n.X <= -AxisCos) return "-x";
        if (n.Y >= AxisCos) return "+y";
        if (n.Y <= -AxisCos) return "-y";
        return "oblique";
    }
}
