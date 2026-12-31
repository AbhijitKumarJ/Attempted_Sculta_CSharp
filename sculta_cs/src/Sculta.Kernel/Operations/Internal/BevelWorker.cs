using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Sculta.Kernel.Selectors;
using Sculta.Primitives.Math;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations.Internal;

/// <summary>
/// Edge bevel with three paths: a hole-preserving vertical Z-prism fillet, a
/// layered top/bottom rim bevel that preserves opposite-rim work, and a general
/// 1-segment chamfer for arbitrary manifold polyhedra (full or partial edge sets).
/// </summary>
internal static class BevelWorker
{
    public static BevelResult Bevel(
        PolyMesh mesh,
        EdgeSelector selector,
        double width,
        int segments,
        uint opId,
        ISelectorResolver selectors)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(selector);

        if (!double.IsFinite(width) || width <= 1e-7)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "bevel: width must be finite and positive.");
        }

        int segs = System.Math.Clamp(segments, 1, 16);
        ImmutableArray<ResolvedEdge> selectedEdges = selectors.SelectEdges(mesh, selector);
        if (selectedEdges.IsEmpty)
        {
            throw new InvalidOperationException("bevel: edge selector matched 0 edges.");
        }

        var warnings = new List<string>(2);

        // Path 1: vertical edges of a Z-prism (including triangulated caps & holes).
        if (selector is EdgeSelector.Vertical &&
            TryBevelVerticalPrism(mesh, width, segs, opId, out PolyMesh vertMesh, out double? vertClamped))
        {
            if (vertClamped.HasValue)
            {
                warnings.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"bevel: width={width:G6} clamped to {vertClamped.Value:F4} to fit edge geometry"));
            }

            return new BevelResult(vertMesh, warnings.Count > 0 ? string.Join("; ", warnings) : null);
        }

        // Path 2: top/bottom/outer rim on a Z-prism, preserving opposite-rim bevels.
        if (selector is EdgeSelector.TopRim or EdgeSelector.BottomRim or EdgeSelector.OuterRim)
        {
            bool doTop = selector is EdgeSelector.TopRim or EdgeSelector.OuterRim;
            bool doBot = selector is EdgeSelector.BottomRim or EdgeSelector.OuterRim;

            if (TryBevelZRims(mesh, width, segs, doTop, doBot, opId, out PolyMesh rimMesh, out double? rimClamped))
            {
                if (rimClamped.HasValue)
                {
                    warnings.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"bevel: width={width:G6} clamped to {rimClamped.Value:F4} to fit edge geometry"));
                }

                return new BevelResult(rimMesh, warnings.Count > 0 ? string.Join("; ", warnings) : null);
            }
        }

        // Path 3: general chamfer.
        if (segs > 1)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"bevel: segs={segs} is only supported on prism/rim edges; fell back to 1-segment chamfer"));
        }

        PolyMesh generalMesh = BevelGeneralPolyhedron(mesh, selectedEdges, width, opId, out double? generalClamped);
        if (generalClamped.HasValue)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"bevel: width={width:G6} clamped to {generalClamped.Value:F4} to fit edge geometry"));
        }

        return new BevelResult(generalMesh, warnings.Count > 0 ? string.Join("; ", warnings) : null);
    }

    // -----------------------------------------------------------------------
    // Path 1: vertical edges of a Z-prism (with or without through-holes)
    // -----------------------------------------------------------------------

    private static bool TryBevelVerticalPrism(
        PolyMesh mesh,
        double width,
        int segments,
        uint opId,
        out PolyMesh result,
        out double? clampedWidth)
    {
        result = PolyMesh.Empty;
        clampedWidth = null;

        if (!ZPrismFootprintExtractor.TryExtract(mesh, out ZPrismFootprint fp))
        {
            return false;
        }

        var poly = fp.OuterCcw;
        int n = poly.Length;
        if (n < 3)
        {
            return false;
        }

        double minSharpAdjEdge = double.PositiveInfinity;
        int sharpCorners = 0;

        for (int i = 0; i < n; i++)
        {
            var prev = poly[(i - 1 + n) % n];
            var curr = poly[i];
            var next = poly[(i + 1) % n];

            double d1x = prev.X - curr.X, d1y = prev.Y - curr.Y;
            double l1 = MeshBuilderHelpers.Hypot(d1x, d1y);
            double d2x = next.X - curr.X, d2y = next.Y - curr.Y;
            double l2 = MeshBuilderHelpers.Hypot(d2x, d2y);
            if (l1 <= 1e-12 || l2 <= 1e-12)
            {
                continue;
            }

            double cosTheta = System.Math.Clamp(((d1x * d2x) + (d1y * d2y)) / (l1 * l2), -1.0, 1.0);
            double turnDeg = 180.0 - (System.Math.Acos(cosTheta) * (180.0 / System.Math.PI));
            if (turnDeg >= 20.0)
            {
                sharpCorners++;
                minSharpAdjEdge = System.Math.Min(minSharpAdjEdge, System.Math.Min(l1, l2));
            }
        }

        if (sharpCorners == 0 || !double.IsFinite(minSharpAdjEdge))
        {
            return false;
        }

        double usedW = System.Math.Min(width, minSharpAdjEdge * 0.45);
        if (usedW <= 1e-7)
        {
            return false;
        }

        (double X, double Y)[]? filletedOuter = null;
        double candidateW = usedW;

        for (int attempt = 0; attempt < 6; attempt++)
        {
            var candidate = FilletCcwPolygon2D(poly, candidateW, segments);
            bool valid = candidate.Length >= 3 && !ZPrismFootprintExtractor.LoopSelfIntersects2D(candidate);
            if (valid)
            {
                for (int h = 0; h < fp.HolesCw.Count; h++)
                {
                    if (!ZPrismFootprintExtractor.LoopsDisjointAndContained(candidate, fp.HolesCw[h]))
                    {
                        valid = false;
                        break;
                    }
                }
            }

            if (valid)
            {
                filletedOuter = candidate;
                usedW = candidateW;
                break;
            }

            candidateW *= 0.5;
            if (candidateW <= 1e-7)
            {
                break;
            }
        }

        if (filletedOuter is null)
        {
            return false;
        }

        if (usedW < width - 1e-9)
        {
            clampedWidth = usedW;
        }

        ushort uniformMat = mesh.Materials.Length == 1 ? (ushort)0 : mesh.Faces[0].MaterialId;
        result = Extrude2DWorker.ExtrudeWithHoles(
            filletedOuter,
            fp.HolesCw,
            fp.Z0,
            fp.Z1,
            mesh,
            uniformMat,
            opId,
            wallTag: "bevel");

        return true;
    }

    /// <summary>
    /// Fillets every sharp corner (>= 20 deg turn) of a CCW 2D polygon, preserving
    /// exact tangent arcs on both convex and concave (reflex) corners.
    /// </summary>
    private static (double X, double Y)[] FilletCcwPolygon2D(
        ReadOnlySpan<(double X, double Y)> poly,
        double width,
        int segments)
    {
        int n = poly.Length;
        var outPts = new List<(double X, double Y)>(n * (segments + 1));

        for (int i = 0; i < n; i++)
        {
            var prev = poly[(i - 1 + n) % n];
            var curr = poly[i];
            var next = poly[(i + 1) % n];

            double d1x = prev.X - curr.X, d1y = prev.Y - curr.Y;
            double l1 = MeshBuilderHelpers.Hypot(d1x, d1y);
            double d2x = next.X - curr.X, d2y = next.Y - curr.Y;
            double l2 = MeshBuilderHelpers.Hypot(d2x, d2y);

            if (l1 <= 1e-12 || l2 <= 1e-12)
            {
                outPts.Add(curr);
                continue;
            }

            d1x /= l1;
            d1y /= l1;
            d2x /= l2;
            d2y /= l2;

            double cosTheta = System.Math.Clamp((d1x * d2x) + (d1y * d2y), -1.0, 1.0);
            double cornerAngle = System.Math.Acos(cosTheta);
            double turnDeg = 180.0 - (cornerAngle * (180.0 / System.Math.PI));
            if (turnDeg < 20.0)
            {
                outPts.Add(curr);
                continue;
            }

            double tangentDist = System.Math.Min(width, System.Math.Min(l1, l2) * 0.45);
            (double X, double Y) pStart = (curr.X + (d1x * tangentDist), curr.Y + (d1y * tangentDist));
            (double X, double Y) pEnd = (curr.X + (d2x * tangentDist), curr.Y + (d2y * tangentDist));

            double halfAngle = cornerAngle * 0.5;
            double radius = tangentDist * System.Math.Tan(halfAngle);

            if (segments == 1 || radius <= 1e-12 || System.Math.Sin(halfAngle) <= 1e-9)
            {
                outPts.Add(pStart);
                outPts.Add(pEnd);
                continue;
            }

            // Bisector of (d1, d2) points toward the arc center for both convex
            // and reflex corners.
            double bx = d1x + d2x;
            double by = d1y + d2y;
            double bLen = MeshBuilderHelpers.Hypot(bx, by);
            if (bLen <= 1e-12)
            {
                outPts.Add(pStart);
                outPts.Add(pEnd);
                continue;
            }

            double centerDist = radius / System.Math.Sin(halfAngle);
            double cx = curr.X + ((bx / bLen) * centerDist);
            double cy = curr.Y + ((by / bLen) * centerDist);

            double signedCross = (d2x * d1y) - (d2y * d1x);
            double a0 = System.Math.Atan2(pStart.Y - cy, pStart.X - cx);
            double a1 = System.Math.Atan2(pEnd.Y - cy, pEnd.X - cx);
            double da = a1 - a0;

            if (signedCross >= 0.0)
            {
                while (da <= 0.0)
                {
                    da += 2.0 * System.Math.PI;
                }

                if (da > System.Math.PI)
                {
                    da -= 2.0 * System.Math.PI;
                }
            }
            else
            {
                while (da >= 0.0)
                {
                    da -= 2.0 * System.Math.PI;
                }

                if (da < -System.Math.PI)
                {
                    da += 2.0 * System.Math.PI;
                }
            }

            for (int s = 0; s <= segments; s++)
            {
                double a = a0 + ((da * s) / segments);
                (double sin, double cos) = System.Math.SinCos(a);
                outPts.Add((cx + (radius * cos), cy + (radius * sin)));
            }
        }

        return [.. outPts];
    }

    // -----------------------------------------------------------------------
    // Path 2: TopRim / BottomRim / OuterRim on a layered Z-prism
    // -----------------------------------------------------------------------

    private static bool TryBevelZRims(
        PolyMesh mesh,
        double width,
        int segments,
        bool doTop,
        bool doBot,
        uint opId,
        out PolyMesh result,
        out double? clampedWidth)
    {
        result = PolyMesh.Empty;
        clampedWidth = null;

        Aabb bb = mesh.Bounds;
        double z0 = bb.Min.Z;
        double z1 = bb.Max.Z;
        double h = z1 - z0;
        if (h < 1e-9)
        {
            return false;
        }

        double zTol = System.Math.Max(1e-4 * h, 1e-9);
        double xyTol = System.Math.Max(1e-5 * System.Math.Max(bb.Size.X, bb.Size.Y), 1e-9);

        if (!TryFindSingleTopAndBottomCaps(mesh, z0, z1, zTol, out int botFi, out int topFi))
        {
            return false;
        }

        if (!TryExtractZPrismRings(mesh, botFi, topFi, zTol, out var existing))
        {
            return false;
        }

        int n = existing[0].Poly.Length;
        int k = existing.Count;

        double botAvail = existing[1].Z - existing[0].Z;
        double topAvail = existing[k - 1].Z - existing[k - 2].Z;
        bool botIsVert = AreRingsSameXy(existing[0].Poly, existing[1].Poly, xyTol);
        bool topIsVert = AreRingsSameXy(existing[k - 2].Poly, existing[k - 1].Poly, xyTol);
        double botXyMax = MeshBuilderHelpers.MaxSafePolygonInset(existing[0].Poly);
        double topXyMax = MeshBuilderHelpers.MaxSafePolygonInset(existing[k - 1].Poly);

        double wBot, wTop;
        if (k == 2 && doTop && doBot)
        {
            double w = System.Math.Min(width, System.Math.Min(h * 0.45, System.Math.Min(botXyMax, topXyMax)));
            wBot = w;
            wTop = w;
        }
        else
        {
            wBot = System.Math.Min(width, System.Math.Min(botAvail * 0.9, botXyMax));
            wTop = System.Math.Min(width, System.Math.Min(topAvail * 0.9, topXyMax));
        }

        if (doBot && botIsVert && wBot < width - 1e-9)
        {
            clampedWidth = clampedWidth.HasValue ? System.Math.Min(clampedWidth.Value, wBot) : wBot;
        }

        if (doTop && topIsVert && wTop < width - 1e-9)
        {
            clampedWidth = clampedWidth.HasValue ? System.Math.Min(clampedWidth.Value, wTop) : wTop;
        }

        var finalRings = new List<((double X, double Y)[] Poly, double Z, string Tag)>(k + (2 * segments) + 2);

        if (doBot && botIsVert && wBot > 1e-7)
        {
            var basePoly = existing[0].Poly;
            for (int s = 0; s <= segments; s++)
            {
                double t = (double)s / segments;
                double ins, dz;
                if (segments == 1)
                {
                    ins = wBot * (1.0 - t);
                    dz = wBot * t;
                }
                else
                {
                    double a = t * System.Math.PI * 0.5;
                    ins = wBot * (1.0 - System.Math.Sin(a));
                    dz = wBot * (1.0 - System.Math.Cos(a));
                }

                finalRings.Add((MeshBuilderHelpers.InsetCcwPolygon(basePoly, ins), z0 + dz, "bevel"));
            }
        }
        else
        {
            finalRings.Add((existing[0].Poly, existing[0].Z, "side"));
        }

        for (int idx = 1; idx < k - 1; idx++)
        {
            string tag = AreRingsSameXy(existing[idx - 1].Poly, existing[idx].Poly, xyTol) ? "side" : "bevel";
            finalRings.Add((existing[idx].Poly, existing[idx].Z, tag));
        }

        if (doTop && topIsVert && wTop > 1e-7)
        {
            var topPoly = existing[k - 1].Poly;
            for (int s = 0; s <= segments; s++)
            {
                double t = (double)s / segments;
                double ins, dz;
                if (segments == 1)
                {
                    ins = wTop * t;
                    dz = wTop * (1.0 - t);
                }
                else
                {
                    double a = t * System.Math.PI * 0.5;
                    ins = wTop * (1.0 - System.Math.Cos(a));
                    dz = wTop * (1.0 - System.Math.Sin(a));
                }

                string tag = s == 0 ? "side" : "bevel";
                finalRings.Add((MeshBuilderHelpers.InsetCcwPolygon(topPoly, ins), z1 - dz, tag));
            }
        }
        else
        {
            string tag = AreRingsSameXy(existing[k - 2].Poly, existing[k - 1].Poly, xyTol) ? "side" : "bevel";
            finalRings.Add((existing[k - 1].Poly, existing[k - 1].Z, tag));
        }

        var cleanRings = new List<((double X, double Y)[] Poly, double Z, string Tag)>(finalRings.Count);
        for (int i = 0; i < finalRings.Count; i++)
        {
            var r = finalRings[i];
            if (cleanRings.Count > 0)
            {
                var prev = cleanRings[^1];
                if (System.Math.Abs(prev.Z - r.Z) < 1e-7 && AreRingsSameXy(prev.Poly, r.Poly, xyTol))
                {
                    continue;
                }
            }

            cleanRings.Add(r);
        }

        if (cleanRings.Count < 2)
        {
            return false;
        }

        ushort uniformMat = mesh.Materials.Length == 1 ? (ushort)0 : mesh.Faces[botFi].MaterialId;
        var builder = PolyMeshBuilder.FromTemplate(mesh);
        int[][] vertRings = new int[cleanRings.Count][];

        for (int i = 0; i < cleanRings.Count; i++)
        {
            var ring = new int[n];
            var poly = cleanRings[i].Poly;
            double z = cleanRings[i].Z;
            for (int j = 0; j < n; j++)
            {
                ring[j] = builder.AddVertex(new Vec3(poly[j].X, poly[j].Y, z));
            }

            vertRings[i] = ring;
        }

        ulong nextLineage = mesh.NextLineage;

        var botCap = ImmutableArray.CreateBuilder<int>(n);
        for (int j = n - 1; j >= 0; j--)
        {
            botCap.Add(vertRings[0][j]);
        }

        builder.AddRawFace(new Face(
            botCap.MoveToImmutable(),
            new LineageId(nextLineage++),
            opId,
            uniformMat,
            ["bottom"]));

        for (int i = 0; i < vertRings.Length - 1; i++)
        {
            string tag = cleanRings[i + 1].Tag;
            for (int j = 0; j < n; j++)
            {
                int nj = (j + 1) % n;
                builder.AddRawFace(new Face(
                    [vertRings[i][j], vertRings[i][nj], vertRings[i + 1][nj], vertRings[i + 1][j]],
                    new LineageId(nextLineage++),
                    opId,
                    uniformMat,
                    [tag]));
            }
        }

        var topCap = ImmutableArray.CreateBuilder<int>(n);
        for (int j = 0; j < n; j++)
        {
            topCap.Add(vertRings[^1][j]);
        }

        builder.AddRawFace(new Face(
            topCap.MoveToImmutable(),
            new LineageId(nextLineage++),
            opId,
            uniformMat,
            ["top"]));

        result = MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
        return true;
    }

    private static bool TryFindSingleTopAndBottomCaps(
        PolyMesh mesh,
        double z0,
        double z1,
        double zTol,
        out int botFi,
        out int topFi)
    {
        botFi = -1;
        topFi = -1;
        int botCount = 0;
        int topCount = 0;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Vec3 n = mesh.ComputeFaceNormal(fi);
            Vec3 c = mesh.ComputeFaceCentroid(fi);
            if (n.Z > 0.99 && System.Math.Abs(c.Z - z1) < zTol)
            {
                topFi = fi;
                topCount++;
            }
            else if (n.Z < -0.99 && System.Math.Abs(c.Z - z0) < zTol)
            {
                botFi = fi;
                botCount++;
            }
        }

        return botCount == 1 && topCount == 1;
    }

    private static bool TryExtractZPrismRings(
        PolyMesh mesh,
        int botFi,
        int topFi,
        double zTol,
        out List<((double X, double Y)[] Poly, double Z)> rings)
    {
        rings = [];
        var botRaw = mesh.Faces[botFi].VertexIndices;
        var topRaw = mesh.Faces[topFi].VertexIndices;
        int n = botRaw.Length;
        if (n < 3 || topRaw.Length != n)
        {
            return false;
        }

        int[] curRing = new int[n];
        for (int i = 0; i < n; i++)
        {
            curRing[i] = botRaw[n - 1 - i];
        }

        bool[] visitedFaces = new bool[mesh.Faces.Length];
        visitedFaces[botFi] = true;
        visitedFaces[topFi] = true;

        var halfEdges = new List<(ulong Key, int FaceIndex)>(mesh.Faces.Length * 4);
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            if (visitedFaces[fi])
            {
                continue;
            }

            var fv = mesh.Faces[fi].VertexIndices;
            for (int i = 0; i < fv.Length; i++)
            {
                halfEdges.Add((EdgeKey.DirectedPacked(fv[i], fv[(i + 1) % fv.Length]), fi));
            }
        }

        halfEdges.Sort(static (a, b) => a.Key.CompareTo(b.Key));

        int FindFaceWithHalfEdge(int u, int v)
        {
            ulong target = EdgeKey.DirectedPacked(u, v);
            int lo = 0, hi = halfEdges.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                ulong midKey = halfEdges[mid].Key;
                if (midKey == target)
                {
                    return halfEdges[mid].FaceIndex;
                }

                if (midKey < target)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return -1;
        }

        void AppendRing(int[] r, List<((double X, double Y)[] Poly, double Z)> target)
        {
            var pts = new (double X, double Y)[n];
            double zSum = 0.0;
            for (int i = 0; i < n; i++)
            {
                Vec3 p = mesh.Vertices[r[i]];
                pts[i] = (p.X, p.Y);
                zSum += p.Z;
            }

            target.Add((pts, zSum / n));
        }

        AppendRing(curRing, rings);
        double topZ = mesh.ComputeFaceCentroid(topFi).Z;
        int visitedCount = 2;

        for (int guard = 0; guard < 128; guard++)
        {
            int[] nextRing = new int[n];
            Array.Fill(nextRing, -1);

            for (int i = 0; i < n; i++)
            {
                int u = curRing[i];
                int v = curRing[(i + 1) % n];
                int fi = FindFaceWithHalfEdge(u, v);
                if (fi < 0 || visitedFaces[fi])
                {
                    return false;
                }

                var fv = mesh.Faces[fi].VertexIndices;
                if (fv.Length != 4)
                {
                    return false;
                }

                int posU = -1;
                for (int k = 0; k < 4; k++)
                {
                    if (fv[k] == u && fv[(k + 1) % 4] == v)
                    {
                        posU = k;
                        break;
                    }
                }

                if (posU < 0)
                {
                    return false;
                }

                int nextV = fv[(posU + 2) % 4];
                int nextU = fv[(posU + 3) % 4];

                if (nextRing[i] >= 0 && nextRing[i] != nextU)
                {
                    return false;
                }

                if (nextRing[(i + 1) % n] >= 0 && nextRing[(i + 1) % n] != nextV)
                {
                    return false;
                }

                nextRing[i] = nextU;
                nextRing[(i + 1) % n] = nextV;

                visitedFaces[fi] = true;
                visitedCount++;
            }

            double zRef = mesh.Vertices[nextRing[0]].Z;
            for (int i = 1; i < n; i++)
            {
                if (System.Math.Abs(mesh.Vertices[nextRing[i]].Z - zRef) > zTol)
                {
                    return false;
                }
            }

            AppendRing(nextRing, rings);
            curRing = nextRing;

            if (System.Math.Abs(zRef - topZ) <= zTol)
            {
                return visitedCount == mesh.Faces.Length;
            }
        }

        return false;
    }

    private static bool AreRingsSameXy(
        ReadOnlySpan<(double X, double Y)> a,
        ReadOnlySpan<(double X, double Y)> b,
        double xyTol)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (MeshBuilderHelpers.Hypot(a[i].X - b[i].X, a[i].Y - b[i].Y) >= xyTol)
            {
                return false;
            }
        }

        return true;
    }

    // -----------------------------------------------------------------------
    // Path 3: general 1-segment manifold chamfer (full & partial edge sets)
    // -----------------------------------------------------------------------

    private readonly record struct FaceCornerSlot(int FaceIndex, int CornerIndex, int PrevVert, int NextVert);

    private static PolyMesh BevelGeneralPolyhedron(
        PolyMesh mesh,
        ImmutableArray<ResolvedEdge> selectedEdges,
        double width,
        uint opId,
        out double? clampedWidth)
    {
        clampedWidth = null;

        ulong[] selKeys = new ulong[selectedEdges.Length];
        double minLen = double.PositiveInfinity;
        for (int i = 0; i < selectedEdges.Length; i++)
        {
            ResolvedEdge e = selectedEdges[i];
            selKeys[i] = e.Key;
            double len = mesh.Vertices[e.VertexA].DistanceTo(mesh.Vertices[e.VertexB]);
            if (len < minLen)
            {
                minLen = len;
            }
        }

        Array.Sort(selKeys);

        int vCount = mesh.Vertices.Length;
        int fCount = mesh.Faces.Length;
        bool[] touchedVert = new bool[vCount];
        for (int i = 0; i < selectedEdges.Length; i++)
        {
            touchedVert[selectedEdges[i].VertexA] = true;
            touchedVert[selectedEdges[i].VertexB] = true;
        }

        for (int fi = 0; fi < fCount; fi++)
        {
            var fv = mesh.Faces[fi].VertexIndices;
            int n = fv.Length;
            for (int k = 0; k < n; k++)
            {
                int u = fv[k];
                int v = fv[(k + 1) % n];
                if (touchedVert[u] || touchedVert[v])
                {
                    double len = mesh.Vertices[u].DistanceTo(mesh.Vertices[v]);
                    if (len < minLen)
                    {
                        minLen = len;
                    }
                }
            }
        }

        double usedW = System.Math.Min(width, minLen * 0.42);
        if (usedW <= 1e-9)
        {
            throw new InvalidOperationException("bevel: adjacent edges are too short to chamfer.");
        }

        if (usedW < width - 1e-9)
        {
            clampedWidth = usedW;
        }

        bool IsSelected(int u, int v) => Array.BinarySearch(selKeys, EdgeKey.Undirected(u, v)) >= 0;

        var halfEdgeFaces = new List<(ulong Directed, int FaceIndex)>(fCount * 4);
        var incidentSlots = new List<FaceCornerSlot>[vCount];
        for (int fi = 0; fi < fCount; fi++)
        {
            var fv = mesh.Faces[fi].VertexIndices;
            int n = fv.Length;
            for (int k = 0; k < n; k++)
            {
                int prev = fv[(k - 1 + n) % n];
                int curr = fv[k];
                int next = fv[(k + 1) % n];
                halfEdgeFaces.Add((EdgeKey.DirectedPacked(curr, next), fi));
                if (touchedVert[curr])
                {
                    incidentSlots[curr] ??= new List<FaceCornerSlot>(4);
                    incidentSlots[curr].Add(new FaceCornerSlot(fi, k, prev, next));
                }
            }
        }

        halfEdgeFaces.Sort(static (a, b) => a.Directed.CompareTo(b.Directed));

        int FindFaceByHalfEdge(int u, int v)
        {
            ulong key = EdgeKey.DirectedPacked(u, v);
            int lo = 0, hi = halfEdgeFaces.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                ulong mk = halfEdgeFaces[mid].Directed;
                if (mk == key)
                {
                    return halfEdgeFaces[mid].FaceIndex;
                }

                if (mk < key)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return -1;
        }

        var builder = PolyMeshBuilder.FromTemplate(mesh);
        ulong nextLineage = mesh.NextLineage;

        var faceCornerVerts = new List<int>[fCount][];
        for (int fi = 0; fi < fCount; fi++)
        {
            faceCornerVerts[fi] = new List<int>[mesh.Faces[fi].VertexCount];
        }

        int[] untouchedMap = new int[vCount];
        Array.Fill(untouchedMap, -1);
        for (int v = 0; v < vCount; v++)
        {
            if (!touchedVert[v])
            {
                untouchedMap[v] = builder.AddVertex(mesh.Vertices[v]);
            }
        }

        var cornerCaps = new List<(ImmutableArray<int> Loop, ushort MaterialId)>();

        for (int v = 0; v < vCount; v++)
        {
            if (!touchedVert[v])
            {
                continue;
            }

            var slots = incidentSlots[v];
            if (slots is null || slots.Count == 0)
            {
                continue;
            }

            slots.Sort(static (a, b) => a.FaceIndex.CompareTo(b.FaceIndex));
            var fan = new List<FaceCornerSlot>(slots.Count);
            var startSlot = slots[0];
            fan.Add(startSlot);

            FaceCornerSlot currSlot = startSlot;
            while (fan.Count < slots.Count)
            {
                int nextFi = FindFaceByHalfEdge(v, currSlot.PrevVert);
                if (nextFi < 0 || nextFi == startSlot.FaceIndex)
                {
                    break;
                }

                int foundIdx = -1;
                for (int s = 0; s < slots.Count; s++)
                {
                    if (slots[s].FaceIndex == nextFi)
                    {
                        foundIdx = s;
                        break;
                    }
                }

                if (foundIdx < 0)
                {
                    break;
                }

                currSlot = slots[foundIdx];
                fan.Add(currSlot);
            }

            int d = fan.Count;
            bool[] edgeSel = new bool[d];
            var selectedIndices = new List<int>(d);
            for (int i = 0; i < d; i++)
            {
                if (IsSelected(v, fan[i].PrevVert))
                {
                    edgeSel[i] = true;
                    selectedIndices.Add(i);
                }
            }

            if (selectedIndices.Count == 0)
            {
                int nv = builder.AddVertex(mesh.Vertices[v]);
                for (int i = 0; i < d; i++)
                {
                    faceCornerVerts[fan[i].FaceIndex][fan[i].CornerIndex] = [nv];
                }

                continue;
            }

            Vec3 pv = mesh.Vertices[v];
            var cornerRing = new List<int>(d);
            ushort cornerMat = mesh.Faces[fan[0].FaceIndex].MaterialId;

            int sectorCount = selectedIndices.Count;
            for (int s = 0; s < sectorCount; s++)
            {
                int prevSelEdge = selectedIndices[s];
                int nextSelEdge = selectedIndices[(s + 1) % sectorCount];

                var sectorFaces = new List<FaceCornerSlot>(d);
                int cur = (prevSelEdge + 1) % d;
                while (true)
                {
                    sectorFaces.Add(fan[cur]);
                    if (cur == nextSelEdge)
                    {
                        break;
                    }

                    cur = (cur + 1) % d;
                }

                int m = sectorFaces.Count;
                if (m == 1)
                {
                    FaceCornerSlot slot = sectorFaces[0];
                    Vec3 uPrev = (mesh.Vertices[slot.PrevVert] - pv).Normalized();
                    Vec3 uNext = (mesh.Vertices[slot.NextVert] - pv).Normalized();
                    int q = builder.AddVertex(pv + ((uPrev + uNext) * usedW));

                    faceCornerVerts[slot.FaceIndex][slot.CornerIndex] = [q];
                    cornerRing.Add(q);
                }
                else
                {
                    int[] internalVerts = new int[m - 1];
                    for (int t = 0; t < m - 1; t++)
                    {
                        int otherVert = sectorFaces[t].PrevVert;
                        Vec3 dir = (mesh.Vertices[otherVert] - pv).Normalized();
                        internalVerts[t] = builder.AddVertex(pv + (dir * usedW));
                    }

                    faceCornerVerts[sectorFaces[0].FaceIndex][sectorFaces[0].CornerIndex] = [internalVerts[0]];
                    for (int t = 1; t < m - 1; t++)
                    {
                        faceCornerVerts[sectorFaces[t].FaceIndex][sectorFaces[t].CornerIndex] =
                            [internalVerts[t], internalVerts[t - 1]];
                    }

                    faceCornerVerts[sectorFaces[m - 1].FaceIndex][sectorFaces[m - 1].CornerIndex] = [internalVerts[m - 2]];

                    for (int t = 0; t < m - 1; t++)
                    {
                        cornerRing.Add(internalVerts[t]);
                    }
                }
            }

            if (cornerRing.Count >= 3)
            {
                cornerCaps.Add((ImmutableArray.CreateRange(cornerRing), cornerMat));
            }
        }

        var bridgeEntries = new List<(ulong UndirectedKey, int FaceIndex, int OrigU, int OrigV, int NewU, int NewV)>(
            selectedEdges.Length * 2);

        for (int fi = 0; fi < fCount; fi++)
        {
            Face f = mesh.Faces[fi];
            var fv = f.VertexIndices;
            int n = fv.Length;

            var newLoop = ImmutableArray.CreateBuilder<int>(n + 2);
            int[] firstAtCorner = new int[n];
            int[] lastAtCorner = new int[n];

            for (int k = 0; k < n; k++)
            {
                int origV = fv[k];
                if (!touchedVert[origV])
                {
                    int mapped = untouchedMap[origV];
                    firstAtCorner[k] = mapped;
                    lastAtCorner[k] = mapped;
                    newLoop.Add(mapped);
                }
                else
                {
                    var expanded = faceCornerVerts[fi][k];
                    firstAtCorner[k] = expanded[0];
                    lastAtCorner[k] = expanded[^1];
                    for (int j = 0; j < expanded.Count; j++)
                    {
                        newLoop.Add(expanded[j]);
                    }
                }
            }

            builder.AddRawFace(f with
            {
                VertexIndices = newLoop.ToImmutable(),
                Lineage = new LineageId(nextLineage++)
            });

            for (int k = 0; k < n; k++)
            {
                int nk = (k + 1) % n;
                int u = fv[k];
                int v = fv[nk];
                if (IsSelected(u, v))
                {
                    bridgeEntries.Add((EdgeKey.Undirected(u, v), fi, u, v, lastAtCorner[k], firstAtCorner[nk]));
                }
            }
        }

        bridgeEntries.Sort(static (a, b) =>
        {
            int c = a.UndirectedKey.CompareTo(b.UndirectedKey);
            return c != 0 ? c : a.FaceIndex.CompareTo(b.FaceIndex);
        });

        int idx = 0;
        while (idx < bridgeEntries.Count)
        {
            ulong key = bridgeEntries[idx].UndirectedKey;
            int end = idx + 1;
            while (end < bridgeEntries.Count && bridgeEntries[end].UndirectedKey == key)
            {
                end++;
            }

            if (end - idx == 2)
            {
                var h0 = bridgeEntries[idx];
                var h1 = bridgeEntries[idx + 1];
                ushort matId = mesh.Faces[h0.FaceIndex].MaterialId;

                if (h0.OrigU == h1.OrigV && h0.OrigV == h1.OrigU)
                {
                    builder.AddRawFace(new Face(
                        [h0.NewV, h0.NewU, h1.NewV, h1.NewU],
                        new LineageId(nextLineage++),
                        opId,
                        matId,
                        ["bevel"]));
                }
            }

            idx = end;
        }

        for (int i = 0; i < cornerCaps.Count; i++)
        {
            var (loop, matId) = cornerCaps[i];
            builder.AddRawFace(new Face(
                loop,
                new LineageId(nextLineage++),
                opId,
                matId,
                ["bevel", "corner"]));
        }

        return MeshBuilderHelpers.EnsureOutwardWinding(builder.Build());
    }
}
