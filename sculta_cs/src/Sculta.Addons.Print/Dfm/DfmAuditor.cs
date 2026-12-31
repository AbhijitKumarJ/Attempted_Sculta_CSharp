using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Sculta.Addons.Print.Geometry;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Profiles;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Spatial;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Addons.Print.Dfm;

public static class DfmAuditor
{
    private static readonly MeshInvariantsVerifier InvariantsVerifier = new();
    private static readonly SpatialQueryService SpatialService = new();
    private static readonly double Sin12Deg = Math.Sin(12.0 * Math.PI / 180.0);
    private static readonly double Cos12Deg = Math.Cos(12.0 * Math.PI / 180.0);

    public static DfmReport Audit(
        LoadedGeometry geometry,
        PrinterProfile printer,
        MaterialProfile material,
        DfmOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        options ??= DfmOptions.Default;
        if (!geometry.IsMultiPart)
        {
            return AuditMesh(geometry.MergedMm, printer, material, options, partsForClearance: null);
        }

        return AuditMesh(geometry.MergedMm, printer, material, options, partsForClearance: geometry.PartsMm);
    }

    public static DfmReport AuditMesh(
        PolyMesh mesh,
        PrinterProfile printer,
        MaterialProfile material,
        DfmOptions? options = null,
        IReadOnlyDictionary<string, PolyMesh>? partsForClearance = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(material);
        options ??= DfmOptions.Default;

        var checks = new SortedDictionary<string, DfmCheckStatus>(StringComparer.Ordinal);
        var issues = ImmutableArray.CreateBuilder<DfmIssue>();
        var faceSevs = new FaceSeverity[mesh.Faces.Length];

        double layerH = ClampPositive(options.LayerHeightMm ?? printer.DefaultLayerHeightMm, 0.01, 2.0);
        double nozzleMm = ClampPositive(options.NozzleMm ?? printer.DefaultNozzleMm, 0.01, 5.0);
        double overhangLimitDeg = options.OverhangDeg ?? Math.Min(printer.DefaultOverhangDeg, material.MaxOverhangDeg);
        double fdmLineFloor = printer.Tech == PrintTech.Fdm ? Math.Max(2.0 * nozzleMm, printer.MinWallMm) : printer.MinWallMm;
        double minWallMm = options.MinWallMm ?? Math.Max(fdmLineFloor, material.MinWallMm);
        double minClearanceMm = options.MinClearanceMm ?? Math.Max(printer.MinClearanceMm, material.MinClearanceMm);
        double maxBridgeMm = options.MaxBridgeMm ?? Math.Min(printer.MaxBridgeMm, material.MaxBridgeMm);

        // 1. Watertightness & Manifoldness Gate
        MeshInvariants inv = InvariantsVerifier.Compute(mesh);
        bool meshEmpty = mesh.Vertices.Length == 0 || mesh.Faces.Length == 0;
        bool isWatertight = !meshEmpty &&
                            inv.Watertight &&
                            inv.NonManifoldEdges == 0 &&
                            inv.NonManifoldVerts == 0 &&
                            inv.BoundaryEdges == 0 &&
                            inv.NanVerts == 0 &&
                            inv.Volume > 1e-9;

        if (isWatertight)
        {
            checks["watertight"] = DfmCheckStatus.Pass;
        }
        else
        {
            checks["watertight"] = DfmCheckStatus.Fail;
            string reason = meshEmpty
                ? "Mesh is empty."
                : Fmt("Mesh is not a closed 2-manifold (WT={0}, NM_edges={1}, NM_verts={2}, boundary={3}, NaN={4}, vol={5:F3} mm^3).",
                    inv.Watertight, inv.NonManifoldEdges, inv.NonManifoldVerts, inv.BoundaryEdges, inv.NanVerts, inv.Volume);

            issues.Add(new DfmIssue(
                "watertight",
                FaceSeverity.Critical,
                reason,
                Math.Max(1, inv.BoundaryEdges + inv.NonManifoldEdges + inv.NonManifoldVerts),
                ImmutableArray<int>.Empty));

            for (int i = 0; i < faceSevs.Length; i++)
            {
                faceSevs[i] = FaceSeverity.Critical;
            }
        }

        Aabb bounds = mesh.Bounds;
        Vec3 size = bounds.IsValid ? bounds.Size : Vec3.Zero;
        double zMin = bounds.IsValid ? bounds.Min.Z : 0.0;
        double zMax = bounds.IsValid ? bounds.Max.Z : 0.0;

        // Precompute face geometry once for all downstream physical checks.
        int faceCount = mesh.Faces.Length;
        var faceNormals = new Vec3[faceCount];
        var faceCentroids = new Vec3[faceCount];
        var faceAreas = new double[faceCount];
        var faceMinZ = new double[faceCount];
        var faceMaxZ = new double[faceCount];

        for (int fi = 0; fi < faceCount; fi++)
        {
            ComputeFaceMetrics(mesh, fi, out faceNormals[fi], out faceCentroids[fi], out faceAreas[fi], out faceMinZ[fi], out faceMaxZ[fi]);
        }

        // 2. Build Volume & Exclusion Zones
        checks["build_volume"] = CheckBuildVolume(size, bounds, printer, options.PlateCenterXy, faceCount, faceSevs, issues);

        // Build BVH once if needed by wall thickness or floating islands.
        TriBvh? bvh = (!meshEmpty && (isWatertight || printer.Tech != PrintTech.Sls))
            ? TriBvh.Build(mesh)
            : null;

        // 3. Wall Thickness (inward -n + 4 tilted +-12 deg cone rays)
        double? measuredMinWall = null;
        if (options.SkipWallThickness || !isWatertight || bvh is null)
        {
            checks["wall_thickness"] = DfmCheckStatus.Skipped;
        }
        else
        {
            checks["wall_thickness"] = CheckWallThickness(
                bvh,
                faceNormals,
                faceCentroids,
                faceAreas,
                minWallMm,
                faceSevs,
                issues,
                out measuredMinWall);
        }

        // 4. Overhangs (non-horizontal downward surfaces above first layer)
        checks["overhangs"] = CheckOverhangs(
            printer,
            layerH,
            zMin,
            overhangLimitDeg,
            faceNormals,
            faceCentroids,
            faceAreas,
            faceMinZ,
            faceMaxZ,
            faceSevs,
            issues,
            out double overhangAreaMm2,
            out double supportVolProxyMm3);

        // 5. Bridges vs. Unsupported Ceilings / Cantilevers
        checks["bridges"] = CheckBridgesAndCeilings(
            mesh,
            printer,
            layerH,
            zMin,
            maxBridgeMm,
            faceNormals,
            faceCentroids,
            faceAreas,
            faceMinZ,
            faceSevs,
            issues,
            out int unsupportedCeilingCount);

        // 6. Floating Islands (local Z-minima & elevated disconnected shells)
        checks["floating_islands"] = CheckFloatingIslands(
            mesh,
            bvh,
            printer,
            layerH,
            zMin,
            faceSevs,
            issues,
            out int floatingIslandCount);

        // 7. Bed Adhesion, Warp Risk & Divergence-Theorem CoM Tipping Stability
        Vec3 com = ComputeCenterOfMass(mesh, bounds);
        checks["bed_adhesion"] = CheckBedAdhesionAndStability(
            mesh,
            printer,
            material,
            layerH,
            zMin,
            size,
            com,
            faceNormals,
            faceAreas,
            faceMinZ,
            faceMaxZ,
            faceSevs,
            issues,
            out double bedContactAreaMm2,
            out double heightToWidthRatio);

        // 8. Multi-Part Clearances & Collisions
        checks["clearance"] = CheckAssemblyClearance(
            partsForClearance,
            minClearanceMm,
            issues,
            out double? minPartClearanceMm);

        // 9. Cavities, Hardware Compatibility & AMS/MMU Swap Estimation
        checks["cavities_and_ams"] = CheckCavitiesAndAms(
            mesh,
            inv,
            printer,
            material,
            layerH,
            zMin,
            zMax,
            faceMinZ,
            faceMaxZ,
            issues,
            out int uniqueMaterials,
            out int amsSwapCount,
            out double purgeMassG,
            out double purgeTimeMin);

        // Mass & Print Time Estimates
        double volumeMm3 = Math.Max(0.0, FiniteOrZero(inv.Volume));
        double surfaceAreaMm2 = Math.Max(0.0, FiniteOrZero(inv.SurfaceArea));
        double shellVolMm3 = Math.Min(volumeMm3, surfaceAreaMm2 * (options.WallLoops * nozzleMm));
        double coreVolMm3 = Math.Max(0.0, volumeMm3 - shellVolMm3);
        double effectiveVolMm3 = printer.Tech == PrintTech.Fdm
            ? shellVolMm3 + (coreVolMm3 * Math.Clamp(options.InfillRatio, 0.0, 1.0))
            : volumeMm3;
        double estMassG = ((effectiveVolMm3 / 1000.0) * material.DensityGPerCm3) + purgeMassG;
        double estPrintTimeMin = EstimatePrintTimeMinutes(printer, material, effectiveVolMm3, size.Z, layerH, purgeTimeMin);

        bool printable = true;
        foreach (DfmCheckStatus status in checks.Values)
        {
            if (status == DfmCheckStatus.Fail)
            {
                printable = false;
                break;
            }
        }

        var stats = new PrintStats(
            BboxMinMm: bounds.IsValid ? [FiniteOrZero(bounds.Min.X), FiniteOrZero(bounds.Min.Y), FiniteOrZero(bounds.Min.Z)] : [0, 0, 0],
            BboxMaxMm: bounds.IsValid ? [FiniteOrZero(bounds.Max.X), FiniteOrZero(bounds.Max.Y), FiniteOrZero(bounds.Max.Z)] : [0, 0, 0],
            SizeMm: [FiniteOrZero(size.X), FiniteOrZero(size.Y), FiniteOrZero(size.Z)],
            VolumeMm3: volumeMm3,
            SurfaceAreaMm2: surfaceAreaMm2,
            EstMassG: FiniteOrZero(estMassG),
            EstPrintTimeMin: FiniteOrZero(estPrintTimeMin),
            BedContactAreaMm2: FiniteOrZero(bedContactAreaMm2),
            OverhangAreaMm2: FiniteOrZero(overhangAreaMm2),
            SupportVolumeProxyMm3: FiniteOrZero(supportVolProxyMm3),
            FloatingIslandCount: floatingIslandCount,
            UnsupportedCeilingCount: unsupportedCeilingCount,
            MinWallMm: measuredMinWall,
            HeightToWidthRatio: FiniteOrZero(heightToWidthRatio),
            ComMm: [FiniteOrZero(com.X), FiniteOrZero(com.Y), FiniteOrZero(com.Z)],
            MinPartClearanceMm: minPartClearanceMm,
            UniqueMaterials: uniqueMaterials,
            AmsSwapCount: amsSwapCount,
            PurgeMassG: FiniteOrZero(purgeMassG),
            PurgeTimeMin: FiniteOrZero(purgeTimeMin),
            Watertight: isWatertight,
            NonManifoldEdges: inv.NonManifoldEdges,
            NonManifoldVerts: inv.NonManifoldVerts,
            BoundaryEdges: inv.BoundaryEdges);

        return new DfmReport(
            printable,
            printer.Id,
            material.Id,
            checks,
            issues.ToImmutable(),
            stats,
            ImmutableArray.CreateRange(faceSevs));
    }

    private static DfmCheckStatus CheckBuildVolume(
        Vec3 size,
        Aabb bounds,
        PrinterProfile printer,
        bool plateCenterXy,
        int faceCount,
        FaceSeverity[] faceSevs,
        ImmutableArray<DfmIssue>.Builder issues)
    {
        const double eps = 0.05;
        bool exceedsX = size.X > printer.BuildXMm + eps;
        bool exceedsY = size.Y > printer.BuildYMm + eps;
        bool exceedsZ = size.Z > printer.BuildZMm + eps;

        if (exceedsX || exceedsY || exceedsZ)
        {
            issues.Add(new DfmIssue(
                "build_volume",
                FaceSeverity.Critical,
                Fmt("Part dimensions {0:F1}x{1:F1}x{2:F1} mm exceed {3} build volume {4:F1}x{5:F1}x{6:F1} mm.",
                    size.X, size.Y, size.Z, printer.Name, printer.BuildXMm, printer.BuildYMm, printer.BuildZMm),
                1,
                ImmutableArray<int>.Empty,
                MeasuredValue: Math.Max(size.X / printer.BuildXMm, Math.Max(size.Y / printer.BuildYMm, size.Z / printer.BuildZMm)),
                ThresholdValue: 1.0));
            return DfmCheckStatus.Fail;
        }

        if (!printer.ExclusionZones.IsDefaultOrEmpty && bounds.IsValid)
        {
            // Place footprint onto the physical bed (either centered or using raw positive coordinates).
            double placedMinX = plateCenterXy ? 0.5 * (printer.PhysicalBedXMm - size.X) : bounds.Min.X;
            double placedMaxX = placedMinX + size.X;
            double placedMinY = plateCenterXy ? 0.5 * (printer.PhysicalBedYMm - size.Y) : bounds.Min.Y;
            double placedMaxY = placedMinY + size.Y;

            foreach (ExclusionZoneMm zone in printer.ExclusionZones)
            {
                bool overlapsX = placedMinX < zone.MaxX - 1e-3 && placedMaxX > zone.MinX + 1e-3;
                bool overlapsY = placedMinY < zone.MaxY - 1e-3 && placedMaxY > zone.MinY + 1e-3;

                if (overlapsX && overlapsY)
                {
                    issues.Add(new DfmIssue(
                        "build_volume",
                        FaceSeverity.Critical,
                        Fmt("Footprint ({0:F1}..{1:F1}, {2:F1}..{3:F1} mm) intrudes into {4} exclusion zone '{5}' ({6:F0}..{7:F0}, {8:F0}..{9:F0} mm).",
                            placedMinX, placedMaxX, placedMinY, placedMaxY, printer.Name, zone.Label, zone.MinX, zone.MaxX, zone.MinY, zone.MaxY),
                        1,
                        ImmutableArray<int>.Empty,
                        LocationMm: [zone.MaxX * 0.5, zone.MaxY * 0.5, 0.0]));
                    for (int i = 0; i < faceCount; i++)
                    {
                        Bump(faceSevs, i, FaceSeverity.Warning);
                    }

                    return DfmCheckStatus.Fail;
                }
            }
        }

        return DfmCheckStatus.Pass;
    }

    private static DfmCheckStatus CheckWallThickness(
        TriBvh bvh,
        Vec3[] faceNormals,
        Vec3[] faceCentroids,
        double[] faceAreas,
        double minWallMm,
        FaceSeverity[] faceSevs,
        ImmutableArray<DfmIssue>.Builder issues,
        out double? measuredMinWall)
    {
        double globalMin = double.PositiveInfinity;
        var thinCriticalFaces = new List<int>();
        var thinWarnFaces = new List<int>();
        Vec3 worstLoc = Vec3.Zero;

        Span<Vec3> dirs = stackalloc Vec3[5];

        // Sample up to 2,500 largest faces deterministically if mesh is dense.
        int faceCount = faceNormals.Length;
        int stride = Math.Max(1, faceCount / 2_500);
        double maxProbeDist = Math.Max(minWallMm * 8.0, 20.0);

        for (int fi = 0; fi < faceCount; fi += stride)
        {
            if (faceAreas[fi] < 1e-4)
            {
                continue;
            }

            Vec3 n = faceNormals[fi];
            if (n.LengthSquared < 0.5)
            {
                continue;
            }

            Vec3 inward = -n;
            BuildOrthonormalBasis(inward, out Vec3 uAxis, out Vec3 vAxis);

            dirs[0] = inward;
            dirs[1] = ((inward * Cos12Deg) + (uAxis * Sin12Deg)).Normalized();
            dirs[2] = ((inward * Cos12Deg) - (uAxis * Sin12Deg)).Normalized();
            dirs[3] = ((inward * Cos12Deg) + (vAxis * Sin12Deg)).Normalized();
            dirs[4] = ((inward * Cos12Deg) - (vAxis * Sin12Deg)).Normalized();

            Vec3 origin = faceCentroids[fi] + (inward * 1e-4);
            double localThickness = double.PositiveInfinity;

            for (int r = 0; r < dirs.Length; r++)
            {
                if (bvh.TryRaycastClosest(origin, dirs[r], 1e-4, maxProbeDist, fi, out RayHit hit))
                {
                    // A wall-thickness hit must land on a surface roughly facing back at the
                    // source. Tilted probes otherwise graze perpendicular hole/bevel walls and
                    // report the lateral distance as a wall, e.g. 0.02 mm beside a bore.
                    if ((uint)hit.SourceFaceIndex >= (uint)faceNormals.Length)
                    {
                        continue;
                    }

                    double opposition = n.Dot(faceNormals[hit.SourceFaceIndex]);
                    if (opposition > -0.5)
                    {
                        continue;
                    }

                    // Project tilted ray hit distance back onto inward normal for true orthogonal wall thickness.
                    double orthoDist = hit.Distance * (r == 0 ? 1.0 : Cos12Deg);
                    if (orthoDist > 1e-4 && orthoDist < localThickness)
                    {
                        localThickness = orthoDist;
                    }
                }
            }

            if (!double.IsFinite(localThickness))
            {
                continue;
            }

            if (localThickness < globalMin)
            {
                globalMin = localThickness;
                worstLoc = faceCentroids[fi];
            }

            if (localThickness < minWallMm * 0.95)
            {
                thinCriticalFaces.Add(fi);
                Bump(faceSevs, fi, FaceSeverity.Critical);
            }
            else if (localThickness < minWallMm * 1.15)
            {
                thinWarnFaces.Add(fi);
                Bump(faceSevs, fi, FaceSeverity.Warning);
            }
        }

        measuredMinWall = double.IsFinite(globalMin) ? globalMin : null;

        if (thinCriticalFaces.Count > 0)
        {
            issues.Add(new DfmIssue(
                "wall_thickness",
                FaceSeverity.Critical,
                Fmt("Thin walls detected: minimum {0:F2} mm is below {1:F2} mm limit ({2} faces).",
                    globalMin, minWallMm, thinCriticalFaces.Count),
                thinCriticalFaces.Count,
                ImmutableArray.CreateRange(thinCriticalFaces),
                LocationMm: [worstLoc.X, worstLoc.Y, worstLoc.Z],
                MeasuredValue: globalMin,
                ThresholdValue: minWallMm));
            return DfmCheckStatus.Fail;
        }

        if (thinWarnFaces.Count > 0)
        {
            issues.Add(new DfmIssue(
                "wall_thickness",
                FaceSeverity.Warning,
                Fmt("Marginal wall thickness {0:F2} mm near {1:F2} mm minimum ({2} faces).",
                    globalMin, minWallMm, thinWarnFaces.Count),
                thinWarnFaces.Count,
                ImmutableArray.CreateRange(thinWarnFaces),
                LocationMm: [worstLoc.X, worstLoc.Y, worstLoc.Z],
                MeasuredValue: globalMin,
                ThresholdValue: minWallMm));
            return DfmCheckStatus.Warn;
        }

        return DfmCheckStatus.Pass;
    }

    private static DfmCheckStatus CheckOverhangs(
        PrinterProfile printer,
        double layerH,
        double zMin,
        double limitDeg,
        Vec3[] faceNormals,
        Vec3[] faceCentroids,
        double[] faceAreas,
        double[] faceMinZ,
        double[] faceMaxZ,
        FaceSeverity[] faceSevs,
        ImmutableArray<DfmIssue>.Builder issues,
        out double overhangAreaMm2,
        out double supportVolProxyMm3)
    {
        overhangAreaMm2 = 0.0;
        supportVolProxyMm3 = 0.0;

        if (printer.Tech == PrintTech.Sls)
        {
            return DfmCheckStatus.Pass;
        }

        double bedBand = zMin + (layerH * 1.25);
        double warnDeg = Math.Max(0.0, limitDeg - 3.0);
        double failDeg = limitDeg + 5.0;

        var critFaces = new List<int>();
        var warnFaces = new List<int>();
        double maxAngle = 0.0;
        Vec3 worstLoc = Vec3.Zero;

        for (int fi = 0; fi < faceNormals.Length; fi++)
        {
            Vec3 n = faceNormals[fi];
            // Horizontal downward faces (n.Z <= -0.98) are analyzed by CheckBridgesAndCeilings.
            if (n.Z >= -1e-3 || n.Z <= -0.98)
            {
                continue;
            }

            if (faceMaxZ[fi] <= bedBand || faceAreas[fi] < 1e-4)
            {
                continue;
            }

            double angleFromVerticalDeg = Math.Asin(Math.Clamp(-n.Z, 0.0, 1.0)) * (180.0 / Math.PI);
            if (angleFromVerticalDeg < warnDeg)
            {
                continue;
            }

            double area = faceAreas[fi];
            double hAboveBed = Math.Max(0.0, faceCentroids[fi].Z - zMin);
            overhangAreaMm2 += area;
            supportVolProxyMm3 += area * (-n.Z) * hAboveBed;

            if (angleFromVerticalDeg > maxAngle)
            {
                maxAngle = angleFromVerticalDeg;
                worstLoc = faceCentroids[fi];
            }

            if (angleFromVerticalDeg >= failDeg)
            {
                critFaces.Add(fi);
                Bump(faceSevs, fi, FaceSeverity.Critical);
            }
            else
            {
                warnFaces.Add(fi);
                Bump(faceSevs, fi, FaceSeverity.Warning);
            }
        }

        if (critFaces.Count > 0 && overhangAreaMm2 > 1.0)
        {
            issues.Add(new DfmIssue(
                "overhangs",
                FaceSeverity.Critical,
                Fmt("Steep overhangs up to {0:F1} deg exceed {1:F1} deg limit ({2:F1} mm^2 across {3} faces).",
                    maxAngle, limitDeg, overhangAreaMm2, critFaces.Count),
                critFaces.Count,
                ImmutableArray.CreateRange(critFaces),
                LocationMm: [worstLoc.X, worstLoc.Y, worstLoc.Z],
                MeasuredValue: maxAngle,
                ThresholdValue: limitDeg));
            return DfmCheckStatus.Fail;
        }

        if (warnFaces.Count > 0 && overhangAreaMm2 > 0.5)
        {
            issues.Add(new DfmIssue(
                "overhangs",
                FaceSeverity.Warning,
                Fmt("Borderline overhangs up to {0:F1} deg near {1:F1} deg limit ({2:F1} mm^2 across {3} faces).",
                    maxAngle, limitDeg, overhangAreaMm2, warnFaces.Count),
                warnFaces.Count,
                ImmutableArray.CreateRange(warnFaces),
                LocationMm: [worstLoc.X, worstLoc.Y, worstLoc.Z],
                MeasuredValue: maxAngle,
                ThresholdValue: limitDeg));
            return DfmCheckStatus.Warn;
        }

        return DfmCheckStatus.Pass;
    }

    private static DfmCheckStatus CheckBridgesAndCeilings(
        PolyMesh mesh,
        PrinterProfile printer,
        double layerH,
        double zMin,
        double maxBridgeMm,
        Vec3[] faceNormals,
        Vec3[] faceCentroids,
        double[] faceAreas,
        double[] faceMinZ,
        FaceSeverity[] faceSevs,
        ImmutableArray<DfmIssue>.Builder issues,
        out int unsupportedCeilingCount)
    {
        unsupportedCeilingCount = 0;
        if (printer.Tech == PrintTech.Sls)
        {
            return DfmCheckStatus.Pass;
        }

        double bedBand = zMin + (layerH * 1.5);
        var downFaces = new List<int>();
        var downFaceSet = new HashSet<int>();

        for (int fi = 0; fi < faceNormals.Length; fi++)
        {
            if (faceNormals[fi].Z <= -0.98 && faceMinZ[fi] > bedBand && faceAreas[fi] > 0.25)
            {
                downFaces.Add(fi);
                downFaceSet.Add(fi);
            }
        }

        if (downFaces.Count == 0)
        {
            return DfmCheckStatus.Pass;
        }

        // Build edge -> incident faces map using sorted edge keys.
        var edgeFaces = new SortedDictionary<ulong, List<int>>();
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            for (int k = 0; k < fv.Length; k++)
            {
                int a = fv[k];
                int b = fv[(k + 1) % fv.Length];
                ulong key = PackEdge(a, b);
                if (!edgeFaces.TryGetValue(key, out List<int>? list))
                {
                    list = [];
                    edgeFaces[key] = list;
                }

                list.Add(fi);
            }
        }

        // Group adjacent coplanar downward faces into horizontal ceiling clusters.
        var visited = new HashSet<int>();
        var failFaces = new List<int>();
        var warnFaces = new List<int>();
        double worstSpan = 0.0;
        Vec3 worstLoc = Vec3.Zero;

        foreach (int seed in downFaces)
        {
            if (!visited.Add(seed))
            {
                continue;
            }

            double zPlane = faceCentroids[seed].Z;
            var cluster = new List<int> { seed };
            var queue = new Queue<int>();
            queue.Enqueue(seed);

            while (queue.Count > 0)
            {
                int curr = queue.Dequeue();
                ImmutableArray<int> fv = mesh.Faces[curr].VertexIndices;
                for (int k = 0; k < fv.Length; k++)
                {
                    ulong key = PackEdge(fv[k], fv[(k + 1) % fv.Length]);
                    if (!edgeFaces.TryGetValue(key, out List<int>? adj))
                    {
                        continue;
                    }

                    foreach (int nb in adj)
                    {
                        if (downFaceSet.Contains(nb) &&
                            Math.Abs(faceCentroids[nb].Z - zPlane) <= layerH &&
                            visited.Add(nb))
                        {
                            cluster.Add(nb);
                            queue.Enqueue(nb);
                        }
                    }
                }
            }

            // Analyze boundary edges of this horizontal cluster to distinguish bridges vs. cantilevers.
            var clusterSet = new HashSet<int>(cluster);
            var supportedEdgeNormals2D = new List<Vec3>();
            Aabb clusterBounds = Aabb.Empty;
            double clusterArea = 0.0;

            foreach (int fi in cluster)
            {
                clusterArea += faceAreas[fi];
                ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
                for (int k = 0; k < fv.Length; k++)
                {
                    int va = fv[k];
                    int vb = fv[(k + 1) % fv.Length];
                    Vec3 pa = mesh.Vertices[va];
                    Vec3 pb = mesh.Vertices[vb];
                    clusterBounds = clusterBounds.Include(pa).Include(pb);

                    ulong key = PackEdge(va, vb);
                    if (!edgeFaces.TryGetValue(key, out List<int>? adj))
                    {
                        continue;
                    }

                    bool isInterior = false;
                    bool hasDownwardWallSupport = false;

                    foreach (int nb in adj)
                    {
                        if (nb == fi) continue;
                        if (clusterSet.Contains(nb))
                        {
                            isInterior = true;
                            break;
                        }

                        // A supporting pillar/wall meets the ceiling from BELOW (faceMinZ < zPlane - layerH).
                        if (faceMinZ[nb] < zPlane - (layerH * 0.75))
                        {
                            hasDownwardWallSupport = true;
                        }
                    }

                    if (!isInterior && hasDownwardWallSupport)
                    {
                        Vec3 edgeDir = pb - pa;
                        Vec3 perp = new(-edgeDir.Y, edgeDir.X, 0.0);
                        if (perp.LengthSquared > 1e-12)
                        {
                            supportedEdgeNormals2D.Add(perp.Normalized());
                        }
                    }
                }
            }

            if (clusterArea < 2.0)
            {
                continue;
            }

            // A true bridge has at least two opposing supported boundary edges (dot < -0.5).
            bool hasOpposingSupports = false;
            for (int i = 0; i < supportedEdgeNormals2D.Count && !hasOpposingSupports; i++)
            {
                for (int j = i + 1; j < supportedEdgeNormals2D.Count; j++)
                {
                    if (supportedEdgeNormals2D[i].Dot(supportedEdgeNormals2D[j]) < -0.5)
                    {
                        hasOpposingSupports = true;
                        break;
                    }
                }
            }

            double spanX = clusterBounds.Size.X;
            double spanY = clusterBounds.Size.Y;
            double bridgeSpan = Math.Min(spanX, spanY);
            double cantileverSpan = Math.Max(spanX, spanY);

            if (hasOpposingSupports)
            {
                if (bridgeSpan <= maxBridgeMm)
                {
                    foreach (int fi in cluster)
                    {
                        Bump(faceSevs, fi, FaceSeverity.Bridge);
                    }
                }
                else
                {
                    unsupportedCeilingCount++;
                    worstSpan = Math.Max(worstSpan, bridgeSpan);
                    worstLoc = clusterBounds.Center;
                    foreach (int fi in cluster)
                    {
                        failFaces.Add(fi);
                        Bump(faceSevs, fi, FaceSeverity.Critical);
                    }
                }
            }
            else if (cantileverSpan > Math.Max(2.5, layerH * 10.0))
            {
                // Unsupported cantilever / floating ceiling / upside-down T overhang.
                unsupportedCeilingCount++;
                worstSpan = Math.Max(worstSpan, cantileverSpan);
                worstLoc = clusterBounds.Center;
                foreach (int fi in cluster)
                {
                    failFaces.Add(fi);
                    Bump(faceSevs, fi, FaceSeverity.Critical);
                }
            }
            else
            {
                foreach (int fi in cluster)
                {
                    warnFaces.Add(fi);
                    Bump(faceSevs, fi, FaceSeverity.Warning);
                }
            }
        }

        if (failFaces.Count > 0)
        {
            issues.Add(new DfmIssue(
                "bridges",
                FaceSeverity.Critical,
                Fmt("{0} unsupported ceiling or over-limit bridge cluster(s) detected (max span {1:F1} mm vs {2:F1} mm limit).",
                    unsupportedCeilingCount, worstSpan, maxBridgeMm),
                unsupportedCeilingCount,
                ImmutableArray.CreateRange(failFaces),
                LocationMm: [worstLoc.X, worstLoc.Y, worstLoc.Z],
                MeasuredValue: worstSpan,
                ThresholdValue: maxBridgeMm));
            return DfmCheckStatus.Fail;
        }

        if (warnFaces.Count > 0)
        {
            issues.Add(new DfmIssue(
                "bridges",
                FaceSeverity.Warning,
                Fmt("Small unsupported downward ledge detected ({0} faces).", warnFaces.Count),
                warnFaces.Count,
                ImmutableArray.CreateRange(warnFaces)));
            return DfmCheckStatus.Warn;
        }

        return DfmCheckStatus.Pass;
    }

    private static DfmCheckStatus CheckFloatingIslands(
        PolyMesh mesh,
        TriBvh? bvh,
        PrinterProfile printer,
        double layerH,
        double zMin,
        FaceSeverity[] faceSevs,
        ImmutableArray<DfmIssue>.Builder issues,
        out int floatingIslandCount)
    {
        floatingIslandCount = 0;
        if (printer.Tech == PrintTech.Sls || mesh.Vertices.Length == 0 || bvh is null)
        {
            return DfmCheckStatus.Pass;
        }

        double bedBand = zMin + (layerH * 1.5);
        int vCount = mesh.Vertices.Length;
        var hasLowerNeighbor = new bool[vCount];
        var hasHigherNeighbor = new bool[vCount];
        var vertFaces = new List<int>[vCount];
        for (int i = 0; i < vCount; i++)
        {
            vertFaces[i] = [];
        }

        // Union-Find over connected mesh components to catch elevated floating shells.
        int[] parent = new int[vCount];
        for (int i = 0; i < vCount; i++)
        {
            parent[i] = i;
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            for (int k = 0; k < fv.Length; k++)
            {
                int a = fv[k];
                int b = fv[(k + 1) % fv.Length];
                vertFaces[a].Add(fi);
                Union(parent, a, b);

                double za = mesh.Vertices[a].Z;
                double zb = mesh.Vertices[b].Z;
                if (zb < za - 1e-4) hasLowerNeighbor[a] = true;
                if (za < zb - 1e-4) hasLowerNeighbor[b] = true;
                if (zb > za + 1e-4) hasHigherNeighbor[a] = true;
                if (za > zb + 1e-4) hasHigherNeighbor[b] = true;
            }
        }

        // Track minimum Z per connected component.
        var compMinZ = new SortedDictionary<int, double>();
        var compRepVert = new SortedDictionary<int, int>();
        for (int vi = 0; vi < vCount; vi++)
        {
            int root = Find(parent, vi);
            double z = mesh.Vertices[vi].Z;
            if (!compMinZ.TryGetValue(root, out double curr) || z < curr)
            {
                compMinZ[root] = z;
                compRepVert[root] = vi;
            }
        }

        var islandFaces = new HashSet<int>();
        Vec3 firstIslandLoc = Vec3.Zero;

        // 1. Disconnected components whose lowest vertex hovers above the build plate.
        foreach (KeyValuePair<int, double> kv in compMinZ)
        {
            if (kv.Value > bedBand)
            {
                int rep = compRepVert[kv.Key];
                Vec3 p = mesh.Vertices[rep];
                // Verify there is genuinely air directly beneath this floating component.
                bool supportedImmediatelyBelow = bvh.TryRaycastClosest(
                    p + new Vec3(0, 0, -1e-3),
                    new Vec3(0, 0, -1),
                    1e-3,
                    layerH * 2.0,
                    -1,
                    out _);

                if (!supportedImmediatelyBelow)
                {
                    floatingIslandCount++;
                    if (floatingIslandCount == 1) firstIslandLoc = p;
                    foreach (int fi in vertFaces[rep])
                    {
                        islandFaces.Add(fi);
                        Bump(faceSevs, fi, FaceSeverity.Critical);
                    }
                }
            }
        }

        // 2. Local Z-minima vertices on a connected part (e.g., hanging tip starting in mid-air).
        var countedGrid = new HashSet<(int, int, int)>();
        for (int vi = 0; vi < vCount; vi++)
        {
            if (hasLowerNeighbor[vi]) continue;

            // A hanging tip must have at least one strictly higher neighbour. Coplanar
            // vertices from triangulated top faces otherwise look like local minima.
            if (!hasHigherNeighbor[vi]) continue;

            Vec3 p = mesh.Vertices[vi];
            if (p.Z <= bedBand) continue;

            // Skip vertices already counted via disconnected floating components.
            int root = Find(parent, vi);
            if (compMinZ[root] > bedBand) continue;

            bool hitBelow = bvh.TryRaycastClosest(
                p + new Vec3(0, 0, -1e-3),
                new Vec3(0, 0, -1),
                1e-3,
                layerH * 2.5,
                -1,
                out _);

            if (!hitBelow)
            {
                var cell = ((int)Math.Round(p.X / 2.0), (int)Math.Round(p.Y / 2.0), (int)Math.Round(p.Z / 2.0));
                if (countedGrid.Add(cell))
                {
                    floatingIslandCount++;
                    if (floatingIslandCount == 1) firstIslandLoc = p;
                }

                foreach (int fi in vertFaces[vi])
                {
                    islandFaces.Add(fi);
                    Bump(faceSevs, fi, FaceSeverity.Critical);
                }
            }
        }

        if (floatingIslandCount > 0)
        {
            var sortedIslandFaces = new List<int>(islandFaces);
            sortedIslandFaces.Sort();
            issues.Add(new DfmIssue(
                "floating_islands",
                FaceSeverity.Critical,
                Fmt("{0} mid-air floating island(s) detected starting above build plate z={1:F2} mm.",
                    floatingIslandCount, zMin),
                floatingIslandCount,
                ImmutableArray.CreateRange(sortedIslandFaces),
                LocationMm: [firstIslandLoc.X, firstIslandLoc.Y, firstIslandLoc.Z],
                MeasuredValue: floatingIslandCount,
                ThresholdValue: 0.0));
            return DfmCheckStatus.Fail;
        }

        return DfmCheckStatus.Pass;
    }

    private static DfmCheckStatus CheckBedAdhesionAndStability(
        PolyMesh mesh,
        PrinterProfile printer,
        MaterialProfile material,
        double layerH,
        double zMin,
        Vec3 size,
        Vec3 com,
        Vec3[] faceNormals,
        double[] faceAreas,
        double[] faceMinZ,
        double[] faceMaxZ,
        FaceSeverity[] faceSevs,
        ImmutableArray<DfmIssue>.Builder issues,
        out double bedContactAreaMm2,
        out double heightToWidthRatio)
    {
        bedContactAreaMm2 = 0.0;
        var bedPoints = new List<(double X, double Y)>();
        double bedBand = zMin + Math.Max(layerH * 1.15, 0.25);

        for (int fi = 0; fi < faceNormals.Length; fi++)
        {
            if (faceNormals[fi].Z < -0.7 && faceMaxZ[fi] <= bedBand)
            {
                bedContactAreaMm2 += faceAreas[fi];
                Bump(faceSevs, fi, FaceSeverity.BedContact);
                ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
                for (int k = 0; k < fv.Length; k++)
                {
                    Vec3 v = mesh.Vertices[fv[k]];
                    bedPoints.Add((v.X, v.Y));
                }
            }
        }

        // Fallback: include any vertex touching the first-layer band for convex hull calculation.
        if (bedPoints.Count < 3)
        {
            for (int vi = 0; vi < mesh.Vertices.Length; vi++)
            {
                Vec3 v = mesh.Vertices[vi];
                if (v.Z <= bedBand)
                {
                    bedPoints.Add((v.X, v.Y));
                }
            }
        }

        double bedMinX = double.PositiveInfinity, bedMaxX = double.NegativeInfinity;
        double bedMinY = double.PositiveInfinity, bedMaxY = double.NegativeInfinity;
        foreach ((double x, double y) in bedPoints)
        {
            if (x < bedMinX) bedMinX = x;
            if (x > bedMaxX) bedMaxX = x;
            if (y < bedMinY) bedMinY = y;
            if (y > bedMaxY) bedMaxY = y;
        }

        double footSpan = bedPoints.Count >= 2
            ? Math.Max(1e-3, Math.Min(Math.Max(1e-3, bedMaxX - bedMinX), Math.Max(1e-3, bedMaxY - bedMinY)))
            : 1e-3;
        heightToWidthRatio = size.Z / footSpan;

        if (printer.Tech == PrintTech.Sls)
        {
            return DfmCheckStatus.Pass;
        }

        // 1. Check 2D convex-hull CoM stability (Make It Stand tipping criterion).
        List<(double X, double Y)> hull = BuildConvexHull2D(bedPoints);
        bool comSupported = hull.Count >= 3 && PointInConvexPolygon2D((com.X, com.Y), hull, tolerance: 0.25);

        if (!comSupported)
        {
            issues.Add(new DfmIssue(
                "bed_adhesion",
                FaceSeverity.Critical,
                Fmt("Center of mass ({0:F1}, {1:F1} mm) projects outside the bed contact footprint (tipping hazard).", com.X, com.Y),
                1,
                ImmutableArray<int>.Empty,
                LocationMm: [com.X, com.Y, com.Z]));
            return DfmCheckStatus.Fail;
        }

        // 2. Minimum bed contact area & tall-narrow tipping aspect ratio.
        double maxHwr = printer.Kinematics == PrinterKinematics.Bedslinger ? 4.0 : 6.0;
        if (bedContactAreaMm2 < 12.0 && size.Z > 15.0)
        {
            issues.Add(new DfmIssue(
                "bed_adhesion",
                FaceSeverity.Critical,
                Fmt("Very small bed contact area ({0:F1} mm^2) for {1:F1} mm tall part; add brim or reorient.", bedContactAreaMm2, size.Z),
                1,
                ImmutableArray<int>.Empty,
                MeasuredValue: bedContactAreaMm2,
                ThresholdValue: 12.0));
            return DfmCheckStatus.Fail;
        }

        if (heightToWidthRatio > maxHwr)
        {
            issues.Add(new DfmIssue(
                "bed_adhesion",
                FaceSeverity.Warning,
                Fmt("High height-to-base ratio {0:F1}:1 exceeds {1:F1}:1 stability guideline for {2}.",
                    heightToWidthRatio, maxHwr, printer.Name),
                1,
                ImmutableArray<int>.Empty,
                MeasuredValue: heightToWidthRatio,
                ThresholdValue: maxHwr));
            return DfmCheckStatus.Warn;
        }

        // 3. ABS/ASA large-footprint thermal warp warning (5x tighter threshold for high-shrinkage materials).
        double warpAreaLimit = material.ShrinkagePct >= 0.50 ? 4_000.0 : 20_000.0;
        if (printer.Tech == PrintTech.Fdm && bedContactAreaMm2 > warpAreaLimit)
        {
            issues.Add(new DfmIssue(
                "bed_adhesion",
                FaceSeverity.Warning,
                Fmt("Large bed footprint ({0:F0} mm^2) with {1} ({2:F2}% shrinkage) carries corner-warp risk; consider mouse-ears or enclosure.",
                    bedContactAreaMm2, material.Name, material.ShrinkagePct),
                1,
                ImmutableArray<int>.Empty,
                MeasuredValue: bedContactAreaMm2,
                ThresholdValue: warpAreaLimit));
            return DfmCheckStatus.Warn;
        }

        return DfmCheckStatus.Pass;
    }

    private static DfmCheckStatus CheckAssemblyClearance(
        IReadOnlyDictionary<string, PolyMesh>? parts,
        double minClearanceMm,
        ImmutableArray<DfmIssue>.Builder issues,
        out double? minPartClearanceMm)
    {
        minPartClearanceMm = null;
        if (parts is null || parts.Count < 2)
        {
            return DfmCheckStatus.Pass;
        }

        var ordered = new List<(string Name, PolyMesh Mesh)>(parts.Count);
        foreach (KeyValuePair<string, PolyMesh> kv in parts)
        {
            ordered.Add((kv.Key, kv.Value));
        }

        ordered.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

        double minDist = double.PositiveInfinity;
        int collisions = 0;
        int tightGaps = 0;
        string worstPair = string.Empty;

        for (int i = 0; i < ordered.Count; i++)
        {
            for (int j = i + 1; j < ordered.Count; j++)
            {
                ClearanceReport clr = SpatialService.ComputeClearance(ordered[i].Mesh, ordered[j].Mesh);
                double d = clr.Intersecting ? 0.0 : clr.MinDistance;

                if (d < minDist)
                {
                    minDist = d;
                    worstPair = $"{ordered[i].Name} <-> {ordered[j].Name}";
                }

                if (clr.Intersecting || d <= 1e-4)
                {
                    collisions++;
                }
                else if (d < minClearanceMm)
                {
                    tightGaps++;
                }
            }
        }

        minPartClearanceMm = double.IsFinite(minDist) ? minDist : null;

        if (collisions > 0)
        {
            issues.Add(new DfmIssue(
                "clearance",
                FaceSeverity.Critical,
                Fmt("{0} intersecting part pair(s) detected (worst: {1}, clearance 0.00 mm).", collisions, worstPair),
                collisions,
                ImmutableArray<int>.Empty,
                MeasuredValue: 0.0,
                ThresholdValue: minClearanceMm));
            return DfmCheckStatus.Fail;
        }

        if (tightGaps > 0)
        {
            issues.Add(new DfmIssue(
                "clearance",
                FaceSeverity.Warning,
                Fmt("{0} tight clearance pair(s) below {1:F2} mm ({2}: {3:F2} mm; risk of fusing).",
                    tightGaps, minClearanceMm, worstPair, minDist),
                tightGaps,
                ImmutableArray<int>.Empty,
                MeasuredValue: minDist,
                ThresholdValue: minClearanceMm));
            return DfmCheckStatus.Warn;
        }

        return DfmCheckStatus.Pass;
    }

    private static DfmCheckStatus CheckCavitiesAndAms(
        PolyMesh mesh,
        MeshInvariants inv,
        PrinterProfile printer,
        MaterialProfile material,
        double layerH,
        double zMin,
        double zMax,
        double[] faceMinZ,
        double[] faceMaxZ,
        ImmutableArray<DfmIssue>.Builder issues,
        out int uniqueMaterials,
        out int amsSwapCount,
        out double purgeMassG,
        out double purgeTimeMin)
    {
        var usedMats = new SortedSet<ushort>();
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            usedMats.Add(mesh.Faces[fi].MaterialId);
        }

        uniqueMaterials = Math.Max(1, usedMats.Count);
        amsSwapCount = 0;

        if (uniqueMaterials > 1 && zMax > zMin + 1e-6)
        {
            int numLayers = Math.Clamp((int)Math.Ceiling((zMax - zMin) / layerH), 1, 5_000);
            var layerMask = new uint[numLayers];

            for (int fi = 0; fi < mesh.Faces.Length; fi++)
            {
                int slot = mesh.Faces[fi].MaterialId & 31;
                uint bit = 1u << slot;
                int l0 = Math.Clamp((int)Math.Floor((faceMinZ[fi] - zMin) / layerH), 0, numLayers - 1);
                int l1 = Math.Clamp((int)Math.Floor((faceMaxZ[fi] - zMin) / layerH), 0, numLayers - 1);
                for (int l = l0; l <= l1; l++)
                {
                    layerMask[l] |= bit;
                }
            }

            uint prevMask = 0;
            for (int l = 0; l < numLayers; l++)
            {
                uint mask = layerMask[l];
                if (mask == 0) continue;
                int matsInLayer = System.Numerics.BitOperations.PopCount(mask);
                if (matsInLayer > 1)
                {
                    amsSwapCount += matsInLayer - 1;
                }
                else if (prevMask != 0 && (prevMask & mask) == 0)
                {
                    amsSwapCount += 1;
                }

                prevMask = mask;
            }
        }

        purgeMassG = amsSwapCount * printer.Purge.GramsPerSwap;
        purgeTimeMin = amsSwapCount * printer.Purge.SecondsPerSwap / 60.0;

        DfmCheckStatus status = DfmCheckStatus.Pass;

        if (uniqueMaterials > printer.MultiMaterialSlots)
        {
            issues.Add(new DfmIssue(
                "cavities_and_ams",
                FaceSeverity.Warning,
                Fmt("Model uses {0} material slots but {1} supports {2} slot(s).",
                    uniqueMaterials, printer.Name, printer.MultiMaterialSlots),
                uniqueMaterials,
                ImmutableArray<int>.Empty,
                MeasuredValue: uniqueMaterials,
                ThresholdValue: printer.MultiMaterialSlots));
            status = DfmCheckStatus.Warn;
        }

        if (material.RequiresEnclosure && !printer.Enclosed)
        {
            issues.Add(new DfmIssue(
                "cavities_and_ams",
                FaceSeverity.Warning,
                Fmt("{0} recommends an enclosed chamber, but {1} is open-frame.", material.Name, printer.Name),
                1,
                ImmutableArray<int>.Empty));
            status = DfmCheckStatus.Warn;
        }

        if (material.RequiresHardenedNozzle && !printer.HardenedNozzle)
        {
            issues.Add(new DfmIssue(
                "cavities_and_ams",
                FaceSeverity.Warning,
                Fmt("Abrasive material {0} requires a hardened nozzle; {1} ships brass by default.", material.Name, printer.Name),
                1,
                ImmutableArray<int>.Empty));
            status = DfmCheckStatus.Warn;
        }

        // Enclosed internal voids in MSLA/SLS trap uncured resin or unsintered powder.
        if ((printer.Tech == PrintTech.Msla || printer.Tech == PrintTech.Sls) && inv.Components > 1)
        {
            issues.Add(new DfmIssue(
                "cavities_and_ams",
                FaceSeverity.Warning,
                Fmt("Multiple closed shells ({0}) detected under {1}; ensure drain/escape holes exist for enclosed cavities.",
                    inv.Components, printer.Tech),
                inv.Components,
                ImmutableArray<int>.Empty));
            status = DfmCheckStatus.Warn;
        }

        return status;
    }

    private static double EstimatePrintTimeMinutes(
        PrinterProfile printer,
        MaterialProfile material,
        double effectiveVolMm3,
        double heightMm,
        double layerH,
        double purgeTimeMin)
    {
        double layers = Math.Max(1.0, heightMm / Math.Max(0.01, layerH));
        return printer.Tech switch
        {
            PrintTech.Fdm => (effectiveVolMm3 / Math.Max(1.0, material.MaxVolumetricFlowMm3PerS * 0.45)) / 60.0 + (layers * 0.04) + purgeTimeMin,
            PrintTech.Msla => layers * 3.5 / 60.0,
            PrintTech.Sls => (layers * 8.0 / 60.0) + 30.0,
            _ => 0.0,
        };
    }

    private static void ComputeFaceMetrics(
        PolyMesh mesh,
        int fi,
        out Vec3 normal,
        out Vec3 centroid,
        out double area,
        out double minZ,
        out double maxZ)
    {
        ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
        if (fv.Length < 3)
        {
            normal = Vec3.Zero;
            centroid = Vec3.Zero;
            area = 0.0;
            minZ = 0.0;
            maxZ = 0.0;
            return;
        }

        Vec3 v0 = mesh.Vertices[fv[0]];
        Vec3 crossSum = Vec3.Zero;
        Vec3 sum = v0;
        minZ = v0.Z;
        maxZ = v0.Z;

        for (int k = 1; k < fv.Length; k++)
        {
            Vec3 vk = mesh.Vertices[fv[k]];
            sum += vk;
            if (vk.Z < minZ) minZ = vk.Z;
            if (vk.Z > maxZ) maxZ = vk.Z;
            if (k + 1 < fv.Length)
            {
                Vec3 vk1 = mesh.Vertices[fv[k + 1]];
                crossSum += (vk - v0).Cross(vk1 - v0);
            }
        }

        double len = crossSum.Length;
        area = 0.5 * len;
        normal = len > 1e-14 ? crossSum / len : Vec3.Zero;
        centroid = sum / fv.Length;
    }

    private static Vec3 ComputeCenterOfMass(PolyMesh mesh, Aabb bounds)
    {
        double signedVol6 = 0.0;
        Vec3 weightedSum = Vec3.Zero;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            if (fv.Length < 3) continue;
            Vec3 v0 = mesh.Vertices[fv[0]];
            for (int k = 1; k + 1 < fv.Length; k++)
            {
                Vec3 v1 = mesh.Vertices[fv[k]];
                Vec3 v2 = mesh.Vertices[fv[k + 1]];
                double v6 = v0.Dot(v1.Cross(v2));
                signedVol6 += v6;
                weightedSum += (v0 + v1 + v2) * (v6 * 0.25);
            }
        }

        if (Math.Abs(signedVol6) > 1e-9)
        {
            return weightedSum / signedVol6;
        }

        return bounds.IsValid ? bounds.Center : Vec3.Zero;
    }

    private static List<(double X, double Y)> BuildConvexHull2D(List<(double X, double Y)> points)
    {
        if (points.Count < 3) return [.. points];

        var pts = new List<(double X, double Y)>(points);
        pts.Sort((a, b) =>
        {
            int cx = a.X.CompareTo(b.X);
            return cx != 0 ? cx : a.Y.CompareTo(b.Y);
        });

        var lower = new List<(double X, double Y)>();
        foreach ((double X, double Y) p in pts)
        {
            while (lower.Count >= 2 && Cross2D(lower[^2], lower[^1], p) <= 0.0)
            {
                lower.RemoveAt(lower.Count - 1);
            }

            lower.Add(p);
        }

        var upper = new List<(double X, double Y)>();
        for (int i = pts.Count - 1; i >= 0; i--)
        {
            (double X, double Y) p = pts[i];
            while (upper.Count >= 2 && Cross2D(upper[^2], upper[^1], p) <= 0.0)
            {
                upper.RemoveAt(upper.Count - 1);
            }

            upper.Add(p);
        }

        lower.RemoveAt(lower.Count - 1);
        upper.RemoveAt(upper.Count - 1);
        lower.AddRange(upper);
        return lower;
    }

    private static bool PointInConvexPolygon2D((double X, double Y) p, List<(double X, double Y)> hull, double tolerance)
    {
        int n = hull.Count;
        for (int i = 0; i < n; i++)
        {
            (double X, double Y) a = hull[i];
            (double X, double Y) b = hull[(i + 1) % n];
            double edgeLen = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Y - a.Y) * (b.Y - a.Y)));
            if (edgeLen < 1e-12) continue;
            if (Cross2D(a, b, p) < -tolerance * edgeLen)
            {
                return false;
            }
        }

        return true;
    }

    private static double Cross2D((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
        ((a.X - o.X) * (b.Y - o.Y)) - ((a.Y - o.Y) * (b.X - o.X));

    private static void BuildOrthonormalBasis(Vec3 n, out Vec3 u, out Vec3 v)
    {
        Vec3 up = Math.Abs(n.Z) < 0.9 ? new Vec3(0, 0, 1) : new Vec3(1, 0, 0);
        u = up.Cross(n).Normalized();
        v = n.Cross(u).Normalized();
    }

    private static ulong PackEdge(int a, int b)
    {
        uint lo = (uint)Math.Min(a, b);
        uint hi = (uint)Math.Max(a, b);
        return ((ulong)lo << 32) | hi;
    }

    private static int Find(int[] parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }

        return x;
    }

    private static void Union(int[] parent, int a, int b)
    {
        int ra = Find(parent, a);
        int rb = Find(parent, b);
        if (ra != rb) parent[rb] = ra;
    }

    private static void Bump(FaceSeverity[] sevs, int fi, FaceSeverity cand)
    {
        if ((uint)fi < (uint)sevs.Length && cand > sevs[fi])
        {
            sevs[fi] = cand;
        }
    }

    private static double ClampPositive(double value, double min, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : min;

    private static double FiniteOrZero(double v) => double.IsFinite(v) ? v : 0.0;

    private static string Fmt(string format, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, format, args);
}
