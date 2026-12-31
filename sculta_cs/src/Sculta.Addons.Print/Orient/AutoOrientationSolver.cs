using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Addons.Print.Dfm;
using Sculta.Addons.Print.Geometry;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Profiles;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Addons.Print.Orient;

public static class AutoOrientationSolver
{
    public static OrientResult AutoOrient(
        PolyMesh meshMm,
        PrinterProfile printer,
        MaterialProfile material,
        DfmOptions? options = null)
    {
        ValidateMesh(meshMm);
        options ??= DfmOptions.Default;

        List<(string Source, Vec3 DownDir, double YawDeg)> rawCandidates = GenerateCandidates(meshMm, printer);
        DfmOptions fastOpts = options with { SkipWallThickness = true };

        var evaluated = new List<OrientCandidate>(rawCandidates.Count);
        OrientCandidate? bestCandidate = null;
        double[,]? bestMatrix = null;

        for (int i = 0; i < rawCandidates.Count; i++)
        {
            (string source, Vec3 downDir, double yawDeg) = rawCandidates[i];
            double[,] rot = BuildDownAlignmentMatrix(downDir, yawDeg);
            PolyMesh rotated = ApplyRotationAndDropToBed(meshMm, rot);

            DfmReport fastReport = DfmAuditor.AuditMesh(rotated, printer, material, fastOpts);
            double score = ScoreCandidate(fastReport, printer, isInput: i == 0);

            int critCount = 0;
            int warnCount = 0;
            foreach (DfmIssue issue in fastReport.Issues)
            {
                if (issue.Severity == FaceSeverity.Critical) critCount++;
                else if (issue.Severity == FaceSeverity.Warning) warnCount++;
            }

            bool buildVolOk = !fastReport.Checks.TryGetValue("build_volume", out DfmCheckStatus bv) || bv != DfmCheckStatus.Fail;
            bool bedOk = !fastReport.Checks.TryGetValue("bed_adhesion", out DfmCheckStatus ba) || ba != DfmCheckStatus.Fail;

            var cand = new OrientCandidate(
                Index: i,
                Source: source,
                DownDirection: [downDir.X, downDir.Y, downDir.Z],
                ZYawDeg: yawDeg,
                RotationDeg: MatrixToEulerDegrees(rot),
                RotationMatrix: ToJagged(rot),
                Score: score,
                PrintableFast: fastReport.Printable,
                BuildVolumeOk: buildVolOk,
                BedAdhesionOk: bedOk,
                CriticalCount: critCount,
                WarningCount: warnCount,
                FloatingIslandCount: fastReport.Stats.FloatingIslandCount,
                UnsupportedCeilingCount: fastReport.Stats.UnsupportedCeilingCount,
                OverhangAreaMm2: fastReport.Stats.OverhangAreaMm2,
                SupportVolumeProxyMm3: fastReport.Stats.SupportVolumeProxyMm3,
                BedContactAreaMm2: fastReport.Stats.BedContactAreaMm2,
                HeightToWidthRatio: fastReport.Stats.HeightToWidthRatio,
                ZHeightMm: fastReport.Stats.SizeMm[2],
                AmsSwapCount: fastReport.Stats.AmsSwapCount,
                PurgeMassG: fastReport.Stats.PurgeMassG);

            evaluated.Add(cand);

            if (bestCandidate is null || score < bestCandidate.Score - 1e-6)
            {
                bestCandidate = cand;
                bestMatrix = rot;
            }
        }

        OrientCandidate winner = bestCandidate!;
        double[,] winningRot = bestMatrix!;
        bool rotatedFromInput = winner.Index != 0;

        PolyMesh finalMesh = ApplyRotationAndDropToBed(meshMm, winningRot);
        DfmReport fullReport = DfmAuditor.AuditMesh(finalMesh, printer, material, options);

        evaluated.Sort((a, b) =>
        {
            int cmp = a.Score.CompareTo(b.Score);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });

        return new OrientResult(
            Mesh: finalMesh,
            Report: fullReport,
            Best: winner,
            RotatedFromInput: rotatedFromInput,
            CandidatesEvaluated: evaluated.Count,
            Candidates: ImmutableArray.CreateRange(evaluated));
    }

    /// <summary>
    /// Optimizes build orientation on the merged assembly and applies the exact same rigid
    /// rotation and z0=0 bed-drop shift across all named parts, preserving inter-part clearances.
    /// </summary>
    public static MultiPartOrientResult AutoOrientAssembly(
        LoadedGeometry geometry,
        PrinterProfile printer,
        MaterialProfile material,
        DfmOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        options ??= DfmOptions.Default;
        OrientResult mergedResult = AutoOrient(geometry.MergedMm, printer, material, options);

        double[,] rot = FromJagged(mergedResult.Best.RotationMatrix);

        // Compute the shared global Z-shift from the merged assembly so every part shifts rigidly together.
        double zShift = ComputeDropShift(geometry.MergedMm, rot);

        var orientedParts = new SortedDictionary<string, PolyMesh>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, PolyMesh> kv in geometry.PartsMm)
        {
            orientedParts[kv.Key] = ApplyRigidTransform(kv.Value, rot, zShift);
        }

        var orientedGeometry = new LoadedGeometry(
            geometry.SourceLabel,
            geometry.IsFormaSource,
            geometry.UnitScale,
            orientedParts,
            mergedResult.Mesh);

        DfmReport fullReport = DfmAuditor.Audit(orientedGeometry, printer, material, options);

        return new MultiPartOrientResult(
            OrientedGeometry: orientedGeometry,
            Report: fullReport,
            Best: mergedResult.Best,
            RotatedFromInput: mergedResult.RotatedFromInput,
            CandidatesEvaluated: mergedResult.CandidatesEvaluated,
            Candidates: mergedResult.Candidates);
    }

    private static List<(string Source, Vec3 DownDir, double YawDeg)> GenerateCandidates(
        PolyMesh mesh,
        PrinterProfile printer)
    {
        var dirs = new List<(string Source, Vec3 Dir)>();

        // 1. Canonical 6 axes (input orientation -Z always first at index 0).
        AddUniqueDir(dirs, "input", new Vec3(0, 0, -1));
        AddUniqueDir(dirs, "canonical_+z", new Vec3(0, 0, 1));
        AddUniqueDir(dirs, "canonical_+x", new Vec3(1, 0, 0));
        AddUniqueDir(dirs, "canonical_-x", new Vec3(-1, 0, 0));
        AddUniqueDir(dirs, "canonical_+y", new Vec3(0, 1, 0));
        AddUniqueDir(dirs, "canonical_-y", new Vec3(0, -1, 0));

        // 2. Spherical-quantized planar face-normal clusters weighted by total face area.
        var clusters = new SortedDictionary<(int, int, int), (double Area, Vec3 WeightedNormal)>();
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            if (fv.Length < 3) continue;
            Vec3 v0 = mesh.Vertices[fv[0]];
            Vec3 crossSum = Vec3.Zero;
            for (int k = 1; k + 1 < fv.Length; k++)
            {
                crossSum += (mesh.Vertices[fv[k]] - v0).Cross(mesh.Vertices[fv[k + 1]] - v0);
            }

            double len = crossSum.Length;
            if (len < 1e-12) continue;
            double area = 0.5 * len;
            Vec3 n = crossSum / len;

            var bucket = ((int)Math.Round(n.X * 20.0), (int)Math.Round(n.Y * 20.0), (int)Math.Round(n.Z * 20.0));
            if (clusters.TryGetValue(bucket, out (double Area, Vec3 WeightedNormal) existing))
            {
                clusters[bucket] = (existing.Area + area, existing.WeightedNormal + (n * area));
            }
            else
            {
                clusters[bucket] = (area, n * area);
            }
        }

        var rankedClusters = new List<(double Area, Vec3 Normal)>(clusters.Count);
        foreach ((double Area, Vec3 WeightedNormal) entry in clusters.Values)
        {
            if (entry.WeightedNormal.LengthSquared > 1e-12)
            {
                rankedClusters.Add((entry.Area, entry.WeightedNormal.Normalized()));
            }
        }

        rankedClusters.Sort((a, b) =>
        {
            int cmp = b.Area.CompareTo(a.Area);
            if (cmp != 0) return cmp;
            cmp = a.Normal.X.CompareTo(b.Normal.X);
            if (cmp != 0) return cmp;
            cmp = a.Normal.Y.CompareTo(b.Normal.Y);
            return cmp != 0 ? cmp : a.Normal.Z.CompareTo(b.Normal.Z);
        });

        int clusterCap = Math.Min(8, rankedClusters.Count);
        for (int i = 0; i < clusterCap; i++)
        {
            AddUniqueDir(dirs, $"planar_cluster_{i}", rankedClusters[i].Normal);
        }

        // 3. Convex-hull resting facet directions from extreme silhouette triplets.
        Vec3[] hullDirs =
        [
            new Vec3(1, 1, -1).Normalized(),
            new Vec3(-1, 1, -1).Normalized(),
            new Vec3(1, -1, -1).Normalized(),
            new Vec3(-1, -1, -1).Normalized(),
            new Vec3(1, 0, -1).Normalized(),
            new Vec3(-1, 0, -1).Normalized(),
            new Vec3(0, 1, -1).Normalized(),
            new Vec3(0, -1, -1).Normalized(),
        ];

        for (int i = 0; i < hullDirs.Length; i++)
        {
            AddUniqueDir(dirs, $"hull_dir_{i}", hullDirs[i]);
        }

        // Expand into (Source, DownDir, YawDeg); include 45 deg diagonal yaw if part exceeds one bed axis.
        var expanded = new List<(string, Vec3, double)>(dirs.Count + 4);
        Vec3 size = mesh.Bounds.Size;
        double maxSide = Math.Max(size.X, Math.Max(size.Y, size.Z));
        bool tryDiagonalYaw = maxSide > Math.Min(printer.BuildXMm, printer.BuildYMm) * 0.85;

        foreach ((string src, Vec3 dir) in dirs)
        {
            expanded.Add((src, dir, 0.0));
            if (tryDiagonalYaw && src.StartsWith("canonical", StringComparison.Ordinal))
            {
                expanded.Add(($"{src}_yaw45", dir, 45.0));
            }
        }

        return expanded;
    }

    private static double ScoreCandidate(DfmReport report, PrinterProfile printer, bool isInput)
    {
        double score = 0.0;

        bool buildVolOk = !report.Checks.TryGetValue("build_volume", out DfmCheckStatus bv) || bv != DfmCheckStatus.Fail;
        bool bedOk = !report.Checks.TryGetValue("bed_adhesion", out DfmCheckStatus ba) || ba != DfmCheckStatus.Fail;

        if (!buildVolOk) score += 100_000.0;
        if (!bedOk) score += 20_000.0;

        int criticalNonFit = 0;
        int warnings = 0;
        foreach (DfmIssue issue in report.Issues)
        {
            if (issue.Severity == FaceSeverity.Critical &&
                issue.Check != "build_volume" &&
                issue.Check != "bed_adhesion")
            {
                criticalNonFit++;
            }
            else if (issue.Severity == FaceSeverity.Warning)
            {
                warnings++;
            }
        }

        score += criticalNonFit * 5_000.0;
        score += report.Stats.FloatingIslandCount * 4_000.0;
        score += report.Stats.UnsupportedCeilingCount * 3_000.0;
        score += warnings * 250.0;

        // Continuous physical terms (support volume, overhangs, stability, build height, AMS waste).
        score += report.Stats.OverhangAreaMm2 * 1.2;
        score += report.Stats.SupportVolumeProxyMm3 * 0.02;
        double stabilityWeight = printer.Kinematics == PrinterKinematics.Bedslinger ? 60.0 : 25.0;
        score += Math.Min(report.Stats.HeightToWidthRatio, 20.0) * stabilityWeight;
        score += report.Stats.SizeMm[2] * 0.8;
        score += (report.Stats.AmsSwapCount * 15.0) + (report.Stats.PurgeMassG * 5.0);

        // Reward large bed contact area (bounded so it breaks ties without overriding printability).
        score -= Math.Min(report.Stats.BedContactAreaMm2, 5_000.0) * 0.05;

        // Slight tie-breaker favoring keeping an already-optimal input orientation unchanged.
        if (isInput && report.Printable)
        {
            score -= 5.0;
        }

        return score;
    }

    private static void AddUniqueDir(List<(string Source, Vec3 Dir)> list, string source, Vec3 rawDir)
    {
        Vec3 d = rawDir.Normalized();
        if (d.LengthSquared < 0.5) return;

        foreach ((string _, Vec3 existing) in list)
        {
            // Deduplicate within ~4 degrees.
            if (existing.Dot(d) > 0.9975)
            {
                return;
            }
        }

        list.Add((source, d));
    }

    /// <summary>
    /// Builds a deterministic proper rotation matrix (det = +1) mapping <paramref name="downDir"/>
    /// to (0, 0, -1), followed by a Z-axis yaw rotation of <paramref name="yawDeg"/> degrees.
    /// </summary>
    private static double[,] BuildDownAlignmentMatrix(Vec3 downDir, double yawDeg)
    {
        Vec3 from = downDir.Normalized();
        Vec3 target = new(0.0, 0.0, -1.0);
        double dot = Math.Clamp(from.Dot(target), -1.0, 1.0);

        double[,] rAlign;
        if (dot > 1.0 - 1e-10)
        {
            rAlign = Identity3();
        }
        else if (dot < -1.0 + 1e-10)
        {
            // 180-degree rotation about X axis: (x, y, z) -> (x, -y, -z)
            rAlign = new double[,]
            {
                { 1.0,  0.0,  0.0 },
                { 0.0, -1.0,  0.0 },
                { 0.0,  0.0, -1.0 },
            };
        }
        else
        {
            Vec3 axis = from.Cross(target).Normalized();
            double angle = Math.Acos(dot);
            rAlign = AxisAngleMatrix(axis, angle);
        }

        if (Math.Abs(yawDeg) <= 1e-9)
        {
            return rAlign;
        }

        double rad = yawDeg * (Math.PI / 180.0);
        double c = Math.Cos(rad);
        double s = Math.Sin(rad);
        double[,] rYaw =
        {
            {  c, -s, 0.0 },
            {  s,  c, 0.0 },
            { 0.0, 0.0, 1.0 },
        };

        return Multiply3(rYaw, rAlign);
    }

    private static PolyMesh ApplyRotationAndDropToBed(PolyMesh mesh, double[,] rot)
    {
        double zShift = ComputeDropShift(mesh, rot);
        return ApplyAffine(mesh, rot, zShift);
    }

    private static double ComputeDropShift(PolyMesh mesh, double[,] rot)
    {
        double minZ = double.PositiveInfinity;
        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            Vec3 rv = MulVec(rot, mesh.Vertices[i]);
            if (rv.Z < minZ) minZ = rv.Z;
        }

        return double.IsFinite(minZ) ? -minZ : 0.0;
    }

    private static PolyMesh ApplyRigidTransform(PolyMesh mesh, double[,] rot, double zShift) =>
        ApplyAffine(mesh, rot, zShift);

    private static PolyMesh ApplyAffine(PolyMesh mesh, double[,] rot, double zShift)
    {
        var transform = new Transform3D(
            rot[0, 0], rot[0, 1], rot[0, 2],
            rot[1, 0], rot[1, 1], rot[1, 2],
            rot[2, 0], rot[2, 1], rot[2, 2],
            new Vec3(0.0, 0.0, zShift));
        return mesh.Transform(transform);
    }

    private static void ValidateMesh(PolyMesh mesh)
    {
        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw PrintException.InvalidMesh("Cannot auto-orient an empty mesh.");
        }

        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            Vec3 v = mesh.Vertices[i];
            if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z))
            {
                throw PrintException.InvalidMesh($"Mesh contains non-finite vertex at index {i}.");
            }
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            for (int k = 0; k < fv.Length; k++)
            {
                if ((uint)fv[k] >= (uint)mesh.Vertices.Length)
                {
                    throw PrintException.InvalidMesh($"Face {fi} contains out-of-bounds vertex index {fv[k]}.");
                }
            }
        }
    }

    private static double[,] Identity3() => new double[,]
    {
        { 1.0, 0.0, 0.0 },
        { 0.0, 1.0, 0.0 },
        { 0.0, 0.0, 1.0 },
    };

    private static double[,] AxisAngleMatrix(Vec3 u, double rad)
    {
        double c = Math.Cos(rad);
        double s = Math.Sin(rad);
        double t = 1.0 - c;
        return new double[,]
        {
            { (t * u.X * u.X) + c,       (t * u.X * u.Y) - (s * u.Z), (t * u.X * u.Z) + (s * u.Y) },
            { (t * u.X * u.Y) + (s * u.Z), (t * u.Y * u.Y) + c,       (t * u.Y * u.Z) - (s * u.X) },
            { (t * u.X * u.Z) - (s * u.Y), (t * u.Y * u.Z) + (s * u.X), (t * u.Z * u.Z) + c       },
        };
    }

    private static double[,] Multiply3(double[,] a, double[,] b)
    {
        var r = new double[3, 3];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                r[i, j] = (a[i, 0] * b[0, j]) + (a[i, 1] * b[1, j]) + (a[i, 2] * b[2, j]);
            }
        }

        return r;
    }

    private static Vec3 MulVec(double[,] m, Vec3 v) => new(
        (m[0, 0] * v.X) + (m[0, 1] * v.Y) + (m[0, 2] * v.Z),
        (m[1, 0] * v.X) + (m[1, 1] * v.Y) + (m[1, 2] * v.Z),
        (m[2, 0] * v.X) + (m[2, 1] * v.Y) + (m[2, 2] * v.Z));

    private static double[] MatrixToEulerDegrees(double[,] m)
    {
        double sy = Math.Sqrt((m[0, 0] * m[0, 0]) + (m[1, 0] * m[1, 0]));
        double rx, ry, rz;
        if (sy > 1e-6)
        {
            rx = Math.Atan2(m[2, 1], m[2, 2]);
            ry = Math.Atan2(-m[2, 0], sy);
            rz = Math.Atan2(m[1, 0], m[0, 0]);
        }
        else
        {
            rx = Math.Atan2(-m[1, 2], m[1, 1]);
            ry = Math.Atan2(-m[2, 0], sy);
            rz = 0.0;
        }

        const double rad2Deg = 180.0 / Math.PI;
        return [rx * rad2Deg, ry * rad2Deg, rz * rad2Deg];
    }

    private static double[][] ToJagged(double[,] m) =>
    [
        [m[0, 0], m[0, 1], m[0, 2]],
        [m[1, 0], m[1, 1], m[1, 2]],
        [m[2, 0], m[2, 1], m[2, 2]],
    ];

    private static double[,] FromJagged(double[][] m) => new double[,]
    {
        { m[0][0], m[0][1], m[0][2] },
        { m[1][0], m[1][1], m[1][2] },
        { m[2][0], m[2][1], m[2][2] },
    };
}
