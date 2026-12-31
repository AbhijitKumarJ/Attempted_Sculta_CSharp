using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Boolean.Internal;

/// <summary>
/// Zero-<c>Dictionary</c>-iteration deterministic repair pipeline that turns
/// surviving unit-space CSG triangles into a watertight world-space mesh:
/// quantized welding, degenerate pruning, coincident-face cancellation,
/// boundary T-junction splitting, material unification, and freeze.
/// </summary>
internal static class TopologicalRepairPipeline
{
    private const double WeldGridScale = 1e5;
    private const double EdgeSplitToleranceSquared = 1e-10;
    private const double EdgeSplitTolerance = 1e-5;
    private const double DegenerateAreaEps = 1e-13;
    private const int BoundaryXSlabs = 64;

    /// <summary>
    /// X-slab index over boundary vertices. T-junction candidates must lie on
    /// the edge segment, so an AABB prefilter is exact; the slabs turn the
    /// previous all-vertices scan into a short per-edge range walk.
    /// </summary>
    private readonly struct BoundaryCandidateIndex
    {
        public BoundaryCandidateIndex(List<int>[] slabs, double minX, double span)
        {
            Slabs = slabs;
            MinX = minX;
            Span = span;
        }

        public List<int>[] Slabs { get; }
        public double MinX { get; }
        public double Span { get; }

        public int SlabOf(double x)
        {
            if (!(Span > 1e-12))
            {
                return 0;
            }

            double normalized = (x - MinX) / Span;
            int slab = (int)System.Math.Floor(normalized * (BoundaryXSlabs - 1));
            return slab < 0 ? 0 : (slab >= BoundaryXSlabs ? BoundaryXSlabs - 1 : slab);
        }

        public static BoundaryCandidateIndex Build(List<Vec3> vertices, ReadOnlySpan<int> candidates)
        {
            double minX = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            for (int i = 0; i < candidates.Length; i++)
            {
                double x = vertices[candidates[i]].X;
                if (x < minX)
                {
                    minX = x;
                }

                if (x > maxX)
                {
                    maxX = x;
                }
            }

            if (!double.IsFinite(minX))
            {
                minX = 0.0;
                maxX = 0.0;
            }

            var slabs = new List<int>[BoundaryXSlabs];
            for (int i = 0; i < slabs.Length; i++)
            {
                slabs[i] = new List<int>(4);
            }

            var index = new BoundaryCandidateIndex(slabs, minX, maxX - minX);
            for (int i = 0; i < candidates.Length; i++)
            {
                int candidate = candidates[i];
                index.Slabs[index.SlabOf(vertices[candidate].X)].Add(candidate);
            }

            return index;
        }
    }

    private readonly record struct Quant3(long X, long Y, long Z) : IComparable<Quant3>
    {
        public int CompareTo(Quant3 other)
        {
            int byX = X.CompareTo(other.X);
            if (byX != 0)
            {
                return byX;
            }

            int byY = Y.CompareTo(other.Y);
            return byY != 0 ? byY : Z.CompareTo(other.Z);
        }

        public static Quant3 From(Vec3 point) => new(
            (long)System.Math.Round(point.X * WeldGridScale),
            (long)System.Math.Round(point.Y * WeldGridScale),
            (long)System.Math.Round(point.Z * WeldGridScale));
    }

    private readonly record struct IndexedTri(
        int V0,
        int V1,
        int V2,
        LineageId Lineage,
        uint OpId,
        ushort MaterialId,
        ImmutableArray<string> Tags,
        SurfaceRef? Surface = null);

    private readonly record struct CanonicalTriKey(int A, int B, int C) : IComparable<CanonicalTriKey>
    {
        public int CompareTo(CanonicalTriKey other)
        {
            int byA = A.CompareTo(other.A);
            if (byA != 0)
            {
                return byA;
            }

            int byB = B.CompareTo(other.B);
            return byB != 0 ? byB : C.CompareTo(other.C);
        }

        public static CanonicalTriKey From(int v0, int v1, int v2)
        {
            int a = v0;
            int b = v1;
            int c = v2;
            if (a > b)
            {
                (a, b) = (b, a);
            }

            if (b > c)
            {
                (b, c) = (c, b);
            }

            if (a > b)
            {
                (a, b) = (b, a);
            }

            return new CanonicalTriKey(a, b, c);
        }
    }

    public static PolyMesh AssembleAndRepair(
        IReadOnlyList<CsgTriangle> unitTriangles,
        UnitCubeNormalizer normalizer,
        ImmutableArray<MaterialDescriptor> materials,
        ImmutableArray<AnalyticSurface> surfaces,
        double? smoothAngleDeg,
        bool weightedNormals)
    {
        ArgumentNullException.ThrowIfNull(unitTriangles);

        if (unitTriangles.Count == 0)
        {
            return PolyMesh.Empty;
        }

        // Stage 1: deterministic spatial welding in unit space.
        var quantizedMap = new SortedDictionary<Quant3, int>();
        var unitVertices = new List<Vec3>(unitTriangles.Count);

        int InternVertex(Vec3 point)
        {
            Quant3 key = Quant3.From(point);
            if (!quantizedMap.TryGetValue(key, out int index))
            {
                index = unitVertices.Count;
                unitVertices.Add(point);
                quantizedMap[key] = index;
            }

            return index;
        }

        var indexed = new List<IndexedTri>(unitTriangles.Count);
        for (int i = 0; i < unitTriangles.Count; i++)
        {
            CsgTriangle triangle = unitTriangles[i];
            int i0 = InternVertex(triangle.A);
            int i1 = InternVertex(triangle.B);
            int i2 = InternVertex(triangle.C);

            if (i0 == i1 || i1 == i2 || i2 == i0)
            {
                continue;
            }

            double area = 0.5 * (unitVertices[i1] - unitVertices[i0])
                .Cross(unitVertices[i2] - unitVertices[i0])
                .Length;
            if (!double.IsFinite(area) || area <= DegenerateAreaEps)
            {
                continue;
            }

            indexed.Add(new IndexedTri(
                i0,
                i1,
                i2,
                triangle.Lineage,
                triangle.OpId,
                triangle.MaterialId,
                triangle.Tags,
                triangle.Surface));
        }

        // Stage 2: cancel coincident opposite-winding faces and deduplicate.
        indexed = CancelCoincidentPairs(indexed);

        // Stage 2b: separate solids that touch only along an edge or at a vertex
        // (e.g. mutually tangent cylinders) without moving any geometry.
        SplitTouchingSolids(unitVertices, indexed);

        // Stage 3: resolve T-junctions on open boundary edges, then stitch any
        // remaining small boundary loops left by coplanar sliver removal.
        indexed = ResolveBoundaryTJunctions(unitVertices, indexed);
        indexed = StitchBoundaryLoops(unitVertices, indexed);
        SplitTouchingSolids(unitVertices, indexed);

        // Stage 4: build the frozen world-space mesh.
        var builder = new PolyMeshBuilder(unitVertices.Count, indexed.Count)
        {
            SmoothAngleDeg = smoothAngleDeg,
            WeightedNormals = weightedNormals
        };

        for (int m = 0; m < materials.Length; m++)
        {
            builder.AddMaterial(materials[m]);
        }

        if (!surfaces.IsDefaultOrEmpty)
        {
            for (int s = 0; s < surfaces.Length; s++)
            {
                builder.AddSurface(surfaces[s]);
            }
        }

        for (int v = 0; v < unitVertices.Count; v++)
        {
            builder.AddVertex(normalizer.ToWorld(unitVertices[v]));
        }

        for (int f = 0; f < indexed.Count; f++)
        {
            IndexedTri triangle = indexed[f];
            builder.AddFaceWithTags(
                [triangle.V0, triangle.V1, triangle.V2],
                triangle.OpId,
                triangle.Tags,
                triangle.MaterialId,
                triangle.Lineage);
            if (triangle.Surface.HasValue)
            {
                builder.SetFaceSurface(f, triangle.Surface);
            }
        }

        return builder.Build();
    }

    private static List<IndexedTri> CancelCoincidentPairs(List<IndexedTri> triangles)
    {
        var groups = new SortedDictionary<CanonicalTriKey, List<IndexedTri>>();
        for (int i = 0; i < triangles.Count; i++)
        {
            CanonicalTriKey key = CanonicalTriKey.From(
                triangles[i].V0,
                triangles[i].V1,
                triangles[i].V2);
            if (!groups.TryGetValue(key, out List<IndexedTri>? list))
            {
                list = new List<IndexedTri>(2);
                groups[key] = list;
            }

            list.Add(triangles[i]);
        }

        var result = new List<IndexedTri>(triangles.Count);
        foreach (KeyValuePair<CanonicalTriKey, List<IndexedTri>> entry in groups)
        {
            List<IndexedTri> list = entry.Value;
            if (list.Count == 1)
            {
                result.Add(list[0]);
                continue;
            }

            int positive = 0;
            int negative = 0;
            IndexedTri? positiveSample = null;
            IndexedTri? negativeSample = null;

            for (int i = 0; i < list.Count; i++)
            {
                if (HasPositivePermutation(list[i]))
                {
                    positive++;
                    positiveSample ??= list[i];
                }
                else
                {
                    negative++;
                    negativeSample ??= list[i];
                }
            }

            if (positive > negative && positiveSample is not null)
            {
                result.Add(positiveSample.Value);
            }
            else if (negative > positive && negativeSample is not null)
            {
                result.Add(negativeSample.Value);
            }
        }

        return result;
    }

    private static bool HasPositivePermutation(IndexedTri triangle)
    {
        int inversions = 0;
        if (triangle.V0 > triangle.V1)
        {
            inversions++;
        }

        if (triangle.V0 > triangle.V2)
        {
            inversions++;
        }

        if (triangle.V1 > triangle.V2)
        {
            inversions++;
        }

        return (inversions & 1) == 0;
    }

    private static List<IndexedTri> ResolveBoundaryTJunctions(
        List<Vec3> vertices,
        List<IndexedTri> triangles)
    {
        List<IndexedTri> current = triangles;

        for (int pass = 0; pass < 64; pass++)
        {
            var edgeCounts = new SortedDictionary<ulong, int>();
            for (int i = 0; i < current.Count; i++)
            {
                IndexedTri triangle = current[i];
                IncrementEdge(edgeCounts, EdgeKey.Undirected(triangle.V0, triangle.V1));
                IncrementEdge(edgeCounts, EdgeKey.Undirected(triangle.V1, triangle.V2));
                IncrementEdge(edgeCounts, EdgeKey.Undirected(triangle.V2, triangle.V0));
            }

            var boundaryEdges = new SortedSet<ulong>();
            var boundaryVertices = new SortedSet<int>();
            int boundaryCount = 0;
            foreach (KeyValuePair<ulong, int> entry in edgeCounts)
            {
                if (entry.Value != 1)
                {
                    continue;
                }

                boundaryCount++;
                boundaryEdges.Add(entry.Key);
                boundaryVertices.Add((int)(entry.Key >> 32));
                boundaryVertices.Add((int)(entry.Key & 0xFFFF_FFFFUL));
            }

            if (boundaryCount == 0)
            {
                return current;
            }

            int[] candidates = [.. boundaryVertices];
            BoundaryCandidateIndex candidateIndex = BoundaryCandidateIndex.Build(vertices, candidates);
            bool splitAny = false;
            var next = new List<IndexedTri>(current.Count + 16);

            for (int i = 0; i < current.Count; i++)
            {
                IndexedTri triangle = current[i];
                if (TrySplitBoundaryTJunction(
                        vertices,
                        triangle,
                        boundaryEdges,
                        candidateIndex,
                        out IndexedTri first,
                        out IndexedTri second))
                {
                    next.Add(first);
                    next.Add(second);
                    splitAny = true;
                }
                else
                {
                    next.Add(triangle);
                }
            }

            current = next;
            if (!splitAny)
            {
                return current;
            }
        }

        return current;
    }

    private static bool TrySplitBoundaryTJunction(
        List<Vec3> vertices,
        in IndexedTri triangle,
        SortedSet<ulong> boundaryEdges,
        in BoundaryCandidateIndex candidateIndex,
        out IndexedTri first,
        out IndexedTri second)
    {
        ReadOnlySpan<(int U, int V, int Opp)> edges =
        [
            (triangle.V0, triangle.V1, triangle.V2),
            (triangle.V1, triangle.V2, triangle.V0),
            (triangle.V2, triangle.V0, triangle.V1)
        ];

        for (int e = 0; e < 3; e++)
        {
            int u = edges[e].U;
            int v = edges[e].V;
            int opposite = edges[e].Opp;
            if (!boundaryEdges.Contains(EdgeKey.Undirected(u, v)))
            {
                continue;
            }

            Vec3 start = vertices[u];
            Vec3 end = vertices[v];
            Vec3 segment = end - start;
            double lengthSquared = segment.LengthSquared;
            if (lengthSquared <= 1e-14)
            {
                continue;
            }

            double minX = System.Math.Min(start.X, end.X) - EdgeSplitTolerance;
            double maxX = System.Math.Max(start.X, end.X) + EdgeSplitTolerance;
            double minY = System.Math.Min(start.Y, end.Y) - EdgeSplitTolerance;
            double maxY = System.Math.Max(start.Y, end.Y) + EdgeSplitTolerance;
            double minZ = System.Math.Min(start.Z, end.Z) - EdgeSplitTolerance;
            double maxZ = System.Math.Max(start.Z, end.Z) + EdgeSplitTolerance;

            int firstSlab = candidateIndex.SlabOf(minX);
            int lastSlab = candidateIndex.SlabOf(maxX);
            int bestCandidate = int.MaxValue;

            for (int slab = firstSlab; slab <= lastSlab; slab++)
            {
                List<int> bucket = candidateIndex.Slabs[slab];
                for (int c = 0; c < bucket.Count; c++)
                {
                    int k = bucket[c];
                    if (k == u || k == v || k == opposite)
                    {
                        continue;
                    }

                    Vec3 point = vertices[k];
                    if (point.X < minX || point.X > maxX ||
                        point.Y < minY || point.Y > maxY ||
                        point.Z < minZ || point.Z > maxZ)
                    {
                        continue;
                    }

                    double parameter = (point - start).Dot(segment) / lengthSquared;
                    if (parameter <= 1e-5 || parameter >= 1.0 - 1e-5)
                    {
                        continue;
                    }

                    Vec3 projection = start + (segment * parameter);
                    if ((point - projection).LengthSquared <= EdgeSplitToleranceSquared &&
                        k < bestCandidate)
                    {
                        bestCandidate = k;
                    }
                }
            }

            if (bestCandidate != int.MaxValue)
            {
                first = triangle with { V0 = u, V1 = bestCandidate, V2 = opposite };
                second = triangle with { V0 = bestCandidate, V1 = v, V2 = opposite };
                return true;
            }
        }

        first = default;
        second = default;
        return false;
    }

    private static List<IndexedTri> StitchBoundaryLoops(
        List<Vec3> vertices,
        List<IndexedTri> triangles)
    {
        var edgeCounts = new SortedDictionary<ulong, int>();
        for (int i = 0; i < triangles.Count; i++)
        {
            IndexedTri triangle = triangles[i];
            IncrementEdge(edgeCounts, EdgeKey.Undirected(triangle.V0, triangle.V1));
            IncrementEdge(edgeCounts, EdgeKey.Undirected(triangle.V1, triangle.V2));
            IncrementEdge(edgeCounts, EdgeKey.Undirected(triangle.V2, triangle.V0));
        }

        if (edgeCounts.Count == 0)
        {
            return triangles;
        }

        var attributeByEdge = new SortedDictionary<ulong, IndexedTri>();
        var outgoing = new SortedDictionary<int, List<int>>();
        var unused = new HashSet<(int From, int To)>();

        for (int i = 0; i < triangles.Count; i++)
        {
            IndexedTri triangle = triangles[i];
            AddBoundaryEdge(triangle.V0, triangle.V1);
            AddBoundaryEdge(triangle.V1, triangle.V2);
            AddBoundaryEdge(triangle.V2, triangle.V0);

            void AddBoundaryEdge(int from, int to)
            {
                ulong key = EdgeKey.Undirected(from, to);
                if (edgeCounts[key] != 1)
                {
                    return;
                }

                if (!attributeByEdge.ContainsKey(key))
                {
                    attributeByEdge[key] = triangle;
                }

                if (!outgoing.TryGetValue(from, out List<int>? targets))
                {
                    targets = new List<int>(2);
                    outgoing[from] = targets;
                }

                targets.Add(to);
                unused.Add((from, to));
            }
        }

        if (unused.Count == 0)
        {
            return triangles;
        }

        foreach (List<int> targets in outgoing.Values)
        {
            targets.Sort();
        }

        var bounds = Aabb.Empty;
        for (int v = 0; v < vertices.Count; v++)
        {
            bounds = bounds.Include(vertices[v]);
        }

        double maxCapArea = 0.01 * System.Math.Max(bounds.Size.LengthSquared, 1e-12);
        var result = new List<IndexedTri>(triangles.Count + 16);

        while (unused.Count > 0)
        {
            int start = int.MaxValue;
            foreach (KeyValuePair<int, List<int>> entry in outgoing)
            {
                List<int> targets = entry.Value;
                for (int i = 0; i < targets.Count; i++)
                {
                    if (unused.Contains((entry.Key, targets[i])))
                    {
                        start = entry.Key;
                        break;
                    }
                }

                if (start != int.MaxValue)
                {
                    break;
                }
            }

            if (start == int.MaxValue)
            {
                break;
            }

            var loop = new List<int>(16);
            int current = start;
            bool closed = false;

            while (loop.Count < 256)
            {
                loop.Add(current);
                if (!outgoing.TryGetValue(current, out List<int>? targets))
                {
                    break;
                }

                int next = -1;
                for (int i = 0; i < targets.Count; i++)
                {
                    if (unused.Contains((current, targets[i])))
                    {
                        next = targets[i];
                        break;
                    }
                }

                if (next < 0)
                {
                    break;
                }

                unused.Remove((current, next));
                current = next;
                if (current == start)
                {
                    closed = true;
                    break;
                }
            }

            if (!closed || loop.Count < 3)
            {
                continue;
            }

            ulong firstEdge = EdgeKey.Undirected(loop[0], loop[1]);
            if (!attributeByEdge.TryGetValue(firstEdge, out IndexedTri template))
            {
                continue;
            }

            Vec3 normal = ComputeNewellNormal(vertices, loop);
            double area = 0.5 * normal.Length;
            if (area <= 1e-12 || area > maxCapArea)
            {
                continue;
            }

            // The existing boundary half-edges run one way around the opening;
            // the cap must run the opposite way to close the surface.
            loop.Reverse();
            int beforeCap = result.Count;
            AddEarClippedCap(vertices, loop, template, result);
        }

        if (result.Count == 0)
        {
            return triangles;
        }

        result.AddRange(triangles);
        return CancelCoincidentPairs(result);
    }

    private static void AddEarClippedCap(
        List<Vec3> vertices,
        List<int> loop,
        in IndexedTri template,
        List<IndexedTri> destination)
    {
        Vec3 normal = ComputeNewellNormal(vertices, loop);
        double absX = System.Math.Abs(normal.X);
        double absY = System.Math.Abs(normal.Y);
        double absZ = System.Math.Abs(normal.Z);
        int dropAxis = absX >= absY && absX >= absZ ? 0 : (absY >= absZ ? 1 : 2);

        var projected = new (double X, double Y)[loop.Count];
        for (int i = 0; i < loop.Count; i++)
        {
            Vec3 point = vertices[loop[i]];
            projected[i] = dropAxis switch
            {
                0 => (point.Y, point.Z),
                1 => (point.Z, point.X),
                _ => (point.X, point.Y)
            };
        }

        double signedArea2 = 0.0;
        for (int i = 0; i < projected.Length; i++)
        {
            int j = (i + 1) % projected.Length;
            signedArea2 += (projected[i].X * projected[j].Y) -
                           (projected[j].X * projected[i].Y);
        }

        int orientation = signedArea2 >= 0.0 ? 1 : -1;
        var remaining = new List<int>(loop);
        int guard = 0;

        while (remaining.Count > 3 && guard++ < 512)
        {
            bool clipped = false;
            for (int i = 0; i < remaining.Count; i++)
            {
                int previousIndex = remaining[(i + remaining.Count - 1) % remaining.Count];
                int currentIndex = remaining[i];
                int nextIndex = remaining[(i + 1) % remaining.Count];

                int previousLocal = loop.IndexOf(previousIndex);
                int currentLocal = loop.IndexOf(currentIndex);
                int nextLocal = loop.IndexOf(nextIndex);

                if (orientation * Cross2(projected, previousLocal, currentLocal, nextLocal) <= 1e-18)
                {
                    continue;
                }

                bool contains = false;
                for (int j = 0; j < remaining.Count; j++)
                {
                    int test = remaining[j];
                    if (test == previousIndex || test == currentIndex || test == nextIndex)
                    {
                        continue;
                    }

                    int testLocal = loop.IndexOf(test);
                    if (PointInTriangle(
                            projected[testLocal],
                            projected[previousLocal],
                            projected[currentLocal],
                            projected[nextLocal],
                            orientation))
                    {
                        contains = true;
                        break;
                    }
                }

                if (contains)
                {
                    continue;
                }

                destination.Add(template with
                {
                    V0 = previousIndex,
                    V1 = currentIndex,
                    V2 = nextIndex
                });
                remaining.RemoveAt(i);
                clipped = true;
                break;
            }

            if (!clipped)
            {
                break;
            }
        }

        if (remaining.Count == 3)
        {
            destination.Add(template with
            {
                V0 = remaining[0],
                V1 = remaining[1],
                V2 = remaining[2]
            });
            return;
        }

        // Fallback fan for a non-convex or self-touching remainder. It may be
        // visually imperfect but keeps the boundary closed deterministically.
        if (remaining.Count > 3)
        {
            for (int i = 1; i < remaining.Count - 1; i++)
            {
                destination.Add(template with
                {
                    V0 = remaining[0],
                    V1 = remaining[i],
                    V2 = remaining[i + 1]
                });
            }
        }
    }

    private static Vec3 ComputeNewellNormal(List<Vec3> vertices, List<int> loop)
    {
        double nx = 0.0;
        double ny = 0.0;
        double nz = 0.0;
        for (int i = 0; i < loop.Count; i++)
        {
            Vec3 current = vertices[loop[i]];
            Vec3 next = vertices[loop[(i + 1) % loop.Count]];
            nx += (current.Y - next.Y) * (current.Z + next.Z);
            ny += (current.Z - next.Z) * (current.X + next.X);
            nz += (current.X - next.X) * (current.Y + next.Y);
        }

        return new Vec3(nx, ny, nz);
    }

    private static double Cross2(
        (double X, double Y)[] points,
        int a,
        int b,
        int c) =>
        ((points[b].X - points[a].X) * (points[c].Y - points[a].Y)) -
        ((points[b].Y - points[a].Y) * (points[c].X - points[a].X));

    private static bool PointInTriangle(
        (double X, double Y) point,
        (double X, double Y) a,
        (double X, double Y) b,
        (double X, double Y) c,
        int orientation)
    {
        const double Epsilon = 1e-18;
        double ab = orientation * (((b.X - a.X) * (point.Y - a.Y)) - ((b.Y - a.Y) * (point.X - a.X)));
        double bc = orientation * (((c.X - b.X) * (point.Y - b.Y)) - ((c.Y - b.Y) * (point.X - b.X)));
        double ca = orientation * (((a.X - c.X) * (point.Y - c.Y)) - ((a.Y - c.Y) * (point.X - c.X)));
        return ab >= -Epsilon && bc >= -Epsilon && ca >= -Epsilon;
    }

    private static bool TrySplitTJunctionEdge(
        List<Vec3> vertices,
        in IndexedTri triangle,
        ReadOnlySpan<int> candidates,
        out IndexedTri first,
        out IndexedTri second)
    {
        ReadOnlySpan<(int U, int V, int Opp)> edges =
        [
            (triangle.V0, triangle.V1, triangle.V2),
            (triangle.V1, triangle.V2, triangle.V0),
            (triangle.V2, triangle.V0, triangle.V1)
        ];

        for (int e = 0; e < 3; e++)
        {
            int u = edges[e].U;
            int v = edges[e].V;
            int opposite = edges[e].Opp;

            Vec3 start = vertices[u];
            Vec3 end = vertices[v];
            Vec3 segment = end - start;
            double lengthSquared = segment.LengthSquared;
            if (lengthSquared <= 1e-14)
            {
                continue;
            }

            for (int c = 0; c < candidates.Length; c++)
            {
                int k = candidates[c];
                if (k == u || k == v || k == opposite)
                {
                    continue;
                }

                Vec3 point = vertices[k];
                double parameter = (point - start).Dot(segment) / lengthSquared;
                if (parameter <= 1e-5 || parameter >= 1.0 - 1e-5)
                {
                    continue;
                }

                Vec3 projection = start + (segment * parameter);
                if ((point - projection).LengthSquared <= EdgeSplitToleranceSquared)
                {
                    first = triangle with { V0 = u, V1 = k, V2 = opposite };
                    second = triangle with { V0 = k, V1 = v, V2 = opposite };
                    return true;
                }
            }
        }

        first = default;
        second = default;
        return false;
    }

    private static void IncrementEdge(SortedDictionary<ulong, int> map, ulong key) =>
        map[key] = map.TryGetValue(key, out int count) ? count + 1 : 1;

    /// <summary>
    /// Separates solids that touch only along an edge or at a vertex (e.g.
    /// mutually tangent cylinders) by ordering faces around non-manifold edges
    /// by angle, pairing alternating solid wedges, and duplicating pinched
    /// vertices per connected fan — without moving any geometry. Port of
    /// <c>split_touching_solids</c> in <c>sculta-core/src/boolean.rs</c>.
    /// </summary>
    private static void SplitTouchingSolids(List<Vec3> vertices, List<IndexedTri> triangles)
    {
        const int None = -1;
        int nv = vertices.Count;
        int nf = triangles.Count;
        if (nf == 0 || nv == 0)
        {
            return;
        }

        int nh = nf * 3;
        var keys = new List<(ulong EdgeKey, int HalfEdge)>(nh);
        for (int fi = 0; fi < nf; fi++)
        {
            IndexedTri t = triangles[fi];
            int baseH = fi * 3;
            if (t.V0 != t.V1 && (uint)t.V0 < (uint)nv && (uint)t.V1 < (uint)nv)
            {
                keys.Add((EdgeKey.Undirected(t.V0, t.V1), baseH));
            }

            if (t.V1 != t.V2 && (uint)t.V1 < (uint)nv && (uint)t.V2 < (uint)nv)
            {
                keys.Add((EdgeKey.Undirected(t.V1, t.V2), baseH + 1));
            }

            if (t.V2 != t.V0 && (uint)t.V2 < (uint)nv && (uint)t.V0 < (uint)nv)
            {
                keys.Add((EdgeKey.Undirected(t.V2, t.V0), baseH + 2));
            }
        }

        keys.Sort(static (x, y) =>
        {
            int byKey = x.EdgeKey.CompareTo(y.EdgeKey);
            return byKey != 0 ? byKey : x.HalfEdge.CompareTo(y.HalfEdge);
        });

        int GetStart(int h)
        {
            IndexedTri t = triangles[h / 3];
            return (h % 3) switch { 0 => t.V0, 1 => t.V1, _ => t.V2 };
        }

        int GetEnd(int h)
        {
            IndexedTri t = triangles[h / 3];
            return (h % 3) switch { 0 => t.V1, 1 => t.V2, _ => t.V0 };
        }

        static int NextHalfEdge(int h)
        {
            int fBase = (h / 3) * 3;
            return fBase + (((h - fBase) + 1) % 3);
        }

        var mate = new int[nh];
        Array.Fill(mate, None);

        var nmFans = new List<int[]>();
        var normals = new Vec3?[nf];

        int i = 0;
        while (i < keys.Count)
        {
            ulong ek = keys[i].EdgeKey;
            int j = i + 1;
            while (j < keys.Count && keys[j].EdgeKey == ek)
            {
                j++;
            }

            int groupLen = j - i;
            int lo = (int)(ek >> 32);
            int hi = (int)(ek & 0xFFFF_FFFFUL);
            int fwd = 0;
            for (int g = i; g < j; g++)
            {
                if (GetStart(keys[g].HalfEdge) == lo)
                {
                    fwd++;
                }
            }

            if (groupLen == 2 && fwd == 1)
            {
                int h0 = keys[i].HalfEdge;
                int h1 = keys[i + 1].HalfEdge;
                mate[h0] = h1;
                mate[h1] = h0;
                i = j;
                continue;
            }

            if (groupLen < 4 || (2 * fwd) != groupLen)
            {
                i = j;
                continue;
            }

            Vec3 d = (vertices[hi] - vertices[lo]).Normalized();
            if (d.LengthSquared < 0.5)
            {
                i = j;
                continue;
            }

            var fan = new List<(double Angle, bool SolidAfter, int HalfEdge)>(groupLen);
            Vec3 r = Vec3.Zero;
            bool hasRef = false;
            bool abort = false;

            for (int g = i; g < j; g++)
            {
                int h = keys[g].HalfEdge;
                int fi = h / 3;
                Vec3 n;
                if (normals[fi].HasValue)
                {
                    n = normals[fi]!.Value;
                }
                else
                {
                    IndexedTri t = triangles[fi];
                    n = (vertices[t.V1] - vertices[t.V0]).Cross(vertices[t.V2] - vertices[t.V0]).Normalized();
                    normals[fi] = n;
                }

                Vec3 e = GetStart(h) == lo ? d : -d;
                Vec3 into = n.Cross(e);
                if (n.LengthSquared < 0.5 || into.LengthSquared < 0.5)
                {
                    abort = true;
                    break;
                }

                if (!hasRef)
                {
                    r = into;
                    hasRef = true;
                }

                double ang = System.Math.Atan2(into.Dot(d.Cross(r)), into.Dot(r));
                fan.Add((ang, d.Cross(into).Dot(n) < 0.0, h));
            }

            if (!abort && fan.Count == groupLen)
            {
                fan.Sort(static (a, b) =>
                {
                    int byAng = a.Angle.CompareTo(b.Angle);
                    return byAng != 0 ? byAng : a.HalfEdge.CompareTo(b.HalfEdge);
                });

                int m = fan.Count;
                int start = fan[0].SolidAfter ? 0 : 1;
                bool valid = true;
                const double twoPi = 2.0 * System.Math.PI;
                for (int t = 0; t < m; t++)
                {
                    var a = fan[(start + t) % m];
                    var b = fan[(start + t + 1) % m];
                    double gap = (b.Angle - a.Angle) % twoPi;
                    if (gap < 0.0)
                    {
                        gap += twoPi;
                    }

                    if (a.SolidAfter != ((t % 2) == 0) ||
                        b.SolidAfter == a.SolidAfter ||
                        GetStart(a.HalfEdge) == GetStart(b.HalfEdge) ||
                        gap <= 1e-9)
                    {
                        valid = false;
                        break;
                    }
                }

                if (valid)
                {
                    var ordered = new int[m];
                    for (int t = 0; t < m; t++)
                    {
                        ordered[t] = fan[(start + t) % m].HalfEdge;
                    }

                    nmFans.Add(ordered);
                }
            }

            i = j;
        }

        if (nmFans.Count == 0)
        {
            return;
        }

        static int DsuFind(int[] parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }

            return x;
        }

        static void DsuUnion(int[] parent, int a, int b)
        {
            int ra = DsuFind(parent, a);
            int rb = DsuFind(parent, b);
            if (ra != rb)
            {
                parent[rb] = ra;
            }
        }

        var blocked = new bool[nv];
        var solidPairs = new bool[nmFans.Count];
        Array.Fill(solidPairs, true);
        var parent = new int[nh];

        for (int attempt = 0; attempt < 2; attempt++)
        {
            for (int f = 0; f < nmFans.Count; f++)
            {
                int[] fan = nmFans[f];
                int m = fan.Length;
                int off = solidPairs[f] ? 0 : 1;
                for (int t = 0; t < m; t += 2)
                {
                    int a = fan[(t + off) % m];
                    int b = fan[(t + off + 1) % m];
                    mate[a] = b;
                    mate[b] = a;
                }
            }

            for (int h = 0; h < nh; h++)
            {
                parent[h] = h;
            }

            Array.Clear(blocked);
            for (int h = 0; h < nh; h++)
            {
                int u = GetStart(h);
                int v = GetEnd(h);
                if ((uint)u >= (uint)nv || (uint)v >= (uint)nv)
                {
                    continue;
                }

                int m = mate[h];
                if (u == v || m == None)
                {
                    blocked[u] = true;
                    blocked[v] = true;
                    continue;
                }

                DsuUnion(parent, h, NextHalfEdge(m));
            }

            if (attempt == 1)
            {
                break;
            }

            bool changed = false;
            var ends = new List<(int A, int B)>(8);
            for (int f = 0; f < nmFans.Count; f++)
            {
                int[] fan = nmFans[f];
                ends.Clear();
                for (int t = 0; t < fan.Length; t += 2)
                {
                    int h = fan[t];
                    int ra = DsuFind(parent, h);
                    int rb = DsuFind(parent, NextHalfEdge(h));
                    int u = GetStart(h);
                    int v = GetEnd(h);
                    ends.Add(u < v ? (ra, rb) : (rb, ra));
                }

                ends.Sort();
                for (int k = 1; k < ends.Count; k++)
                {
                    if (ends[k] == ends[k - 1])
                    {
                        solidPairs[f] = false;
                        changed = true;
                        break;
                    }
                }
            }

            if (!changed)
            {
                break;
            }
        }

        var firstRoot = new int[nv];
        Array.Fill(firstRoot, None);
        var extra = new SortedDictionary<int, int>();

        for (int fi = 0; fi < nf; fi++)
        {
            IndexedTri t = triangles[fi];
            int fBase = fi * 3;
            bool modified = false;
            int v0 = t.V0;
            int v1 = t.V1;
            int v2 = t.V2;

            for (int k = 0; k < 3; k++)
            {
                int v = k == 0 ? v0 : (k == 1 ? v1 : v2);
                if ((uint)v >= (uint)nv || blocked[v])
                {
                    continue;
                }

                int r = DsuFind(parent, fBase + k);
                if (firstRoot[v] == None)
                {
                    firstRoot[v] = r;
                }
                else if (firstRoot[v] != r)
                {
                    if (!extra.TryGetValue(r, out int nvi))
                    {
                        nvi = vertices.Count;
                        vertices.Add(vertices[v]);
                        extra[r] = nvi;
                    }

                    if (k == 0)
                    {
                        v0 = nvi;
                    }
                    else if (k == 1)
                    {
                        v1 = nvi;
                    }
                    else
                    {
                        v2 = nvi;
                    }

                    modified = true;
                }
            }

            if (modified)
            {
                triangles[fi] = t with { V0 = v0, V1 = v1, V2 = v2 };
            }
        }
    }
}
