using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Sculta.Application.Sessions;
using Sculta.Kernel.Features;
using Sculta.Kernel.Invariants;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Cad.CncDfm;

public enum CncMachine
{
    ThreeAxis,
    FiveAxis,
    Lathe,
}

public enum CncMaterial
{
    Alu6061,
    Steel304,
    Brass360,
    Delrin,
}

public sealed record CncOptions(
    CncMachine Machine = CncMachine.ThreeAxis,
    CncMaterial Material = CncMaterial.Alu6061,
    double MinEndmillRadiusMm = 1.0,
    double ScaleToMm = 1.0)
{
    public static CncOptions Default { get; } = new();
}

public enum CncCheckStatus
{
    Pass,
    Warn,
    Fail,
}

public sealed record CncCheck(string Id, CncCheckStatus Status, string Summary, string? Hint);

public sealed record CncReport(
    string PartName,
    CncMachine Machine,
    CncMaterial Material,
    CncCheckStatus Overall,
    double[] SizeMm,
    int BoreCount,
    int EstimatedSetups,
    ImmutableArray<CncCheck> Checks);

/// <summary>
/// Subtractive / CNC machinability DFM auditor powered by <see cref="AnalyticSurface"/>
/// tags and <see cref="MeshFeatureExtractor"/>. Runs 6 deterministic checks across
/// 3 machines (<c>3axis</c>/<c>5axis</c>/<c>lathe</c>) and 4 materials
/// (<c>alu6061</c>/<c>steel304</c>/<c>brass360</c>/<c>delrin</c>).
/// Port of <c>sculta-cad/src/cnc_dfm.rs</c>.
/// </summary>
public static class CncDfmAuditor
{
    private static readonly MeshInvariantsVerifier Verifier = new();
    private static readonly MeshFeatureExtractor FeatureExtractor = new();

    private static readonly double[] TapDrillsMm =
        [1.6, 2.05, 2.5, 3.3, 4.2, 5.0, 6.8, 8.5, 10.2, 12.0];

    public static CncMachine ParseMachine(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw CadException.InvalidOption("unknown CNC machine '' (use 3axis, 5axis, or lathe)");
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "3axis" or "3-axis" or "vmc" or "mill" => CncMachine.ThreeAxis,
            "5axis" or "5-axis" or "trunnion" => CncMachine.FiveAxis,
            "lathe" or "turning" or "swiss" => CncMachine.Lathe,
            _ => throw CadException.InvalidOption($"unknown CNC machine '{value}' (use 3axis, 5axis, or lathe)"),
        };
    }

    public static string MachineLabel(CncMachine machine) => machine switch
    {
        CncMachine.ThreeAxis => "3-axis VMC",
        CncMachine.FiveAxis => "5-axis Mill",
        CncMachine.Lathe => "CNC Lathe",
        _ => "3-axis VMC",
    };

    public static CncMaterial ParseMaterial(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw CadException.InvalidOption("unknown CNC material '' (use alu6061, steel304, brass360, or delrin)");
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "alu6061" or "al6061" or "aluminum" or "aluminium" => CncMaterial.Alu6061,
            "steel304" or "steel" or "ss304" => CncMaterial.Steel304,
            "brass360" or "brass" => CncMaterial.Brass360,
            "delrin" or "pom" or "acetal" or "plastic" => CncMaterial.Delrin,
            _ => throw CadException.InvalidOption($"unknown CNC material '{value}' (use alu6061, steel304, brass360, or delrin)"),
        };
    }

    public static double MinWallMm(CncMaterial material) => material switch
    {
        CncMaterial.Steel304 => 0.5,
        CncMaterial.Alu6061 or CncMaterial.Brass360 => 0.8,
        CncMaterial.Delrin => 1.5,
        _ => 0.8,
    };

    public static CncReport AuditMesh(string partName, PolyMesh mesh, CncOptions opts)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(opts);

        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw CadException.InvalidGeometry($"cannot run CNC DFM on empty mesh '{partName}'");
        }

        PolyMesh scaled = mesh;
        if (double.IsFinite(opts.ScaleToMm) && opts.ScaleToMm > 0.0 && Math.Abs(opts.ScaleToMm - 1.0) > 1e-12)
        {
            scaled = mesh.Transform(Transform3D.FromScale(opts.ScaleToMm, opts.ScaleToMm, opts.ScaleToMm));
        }

        MeshInvariants inv = Verifier.Compute(scaled);
        MeshFeatures feats = FeatureExtractor.Extract(scaled);
        var checks = ImmutableArray.CreateBuilder<CncCheck>(6);

        // 1. Watertight solid
        checks.Add(inv.PassesStrictGate
            ? new CncCheck(
                "watertight_solid",
                CncCheckStatus.Pass,
                string.Create(CultureInfo.InvariantCulture, $"closed manifold solid (V={scaled.Vertices.Length}, F={scaled.Faces.Length})"),
                null)
            : new CncCheck(
                "watertight_solid",
                CncCheckStatus.Fail,
                string.Create(CultureInfo.InvariantCulture, $"non-watertight mesh (boundary={inv.BoundaryEdges}, non_manifold={inv.NonManifoldEdges})"),
                "CAM toolpaths require a watertight closed solid; repair open seams first"));

        // 2. Bore L/D depth ratio (use analytic concave cylinders when available, supplemented by MeshFeatures bores).
        var bores = CollectBores(scaled, feats);
        double maxLd = 0.0;
        string worstBoreDesc = string.Empty;
        foreach (BoreInfo b in bores)
        {
            if (b.Diameter > 1e-6)
            {
                double ld = b.Height / b.Diameter;
                if (ld > maxLd)
                {
                    maxLd = ld;
                    worstBoreDesc = string.Create(
                        CultureInfo.InvariantCulture,
                        $"O{b.Diameter:F2}mm x {b.Height:F2}mm deep (L/D={ld:F1})");
                }
            }
        }

        if (bores.Count == 0)
        {
            checks.Add(new CncCheck("bore_depth_ratio", CncCheckStatus.Pass, "no drilled bores detected", null));
        }
        else if (maxLd <= 4.0)
        {
            checks.Add(new CncCheck(
                "bore_depth_ratio",
                CncCheckStatus.Pass,
                string.Create(CultureInfo.InvariantCulture, $"{bores.Count} bore(s), max L/D={maxLd:F2} ({worstBoreDesc})"),
                null));
        }
        else if (maxLd <= 8.0)
        {
            checks.Add(new CncCheck(
                "bore_depth_ratio",
                CncCheckStatus.Warn,
                $"deep bore detected: {worstBoreDesc}",
                "L/D > 4 requires peck drilling or parabolic flute drills; keep <= 4x where possible"));
        }
        else
        {
            checks.Add(new CncCheck(
                "bore_depth_ratio",
                CncCheckStatus.Fail,
                $"excessive bore aspect ratio: {worstBoreDesc}",
                "widen bore diameter, reduce depth, or drill from both sides"));
        }

        // 3. Internal concave corner radii
        double? minConcaveR = MinConcaveFilletRadius(scaled);
        int sharpConcaveEdges = CountSharpConcaveInternalEdges(scaled);
        if (minConcaveR.HasValue)
        {
            double r = minConcaveR.Value;
            if (r + 1e-4 >= opts.MinEndmillRadiusMm)
            {
                checks.Add(new CncCheck(
                    "internal_corner_radius",
                    CncCheckStatus.Pass,
                    string.Create(CultureInfo.InvariantCulture, $"smallest internal concave fillet R={r:F2}mm >= min tool R={opts.MinEndmillRadiusMm:F2}mm"),
                    null));
            }
            else
            {
                checks.Add(new CncCheck(
                    "internal_corner_radius",
                    CncCheckStatus.Warn,
                    string.Create(CultureInfo.InvariantCulture, $"tight internal fillet R={r:F2}mm < target endmill R={opts.MinEndmillRadiusMm:F2}mm"),
                    string.Create(CultureInfo.InvariantCulture, $"increase internal corner radius to >= {opts.MinEndmillRadiusMm:F2}mm or use a smaller micro-endmill")));
            }
        }
        else if (sharpConcaveEdges > 0 && opts.Machine != CncMachine.Lathe)
        {
            checks.Add(new CncCheck(
                "internal_corner_radius",
                CncCheckStatus.Warn,
                string.Create(CultureInfo.InvariantCulture, $"{sharpConcaveEdges} sharp internal concave edge(s) with R=0mm detected"),
                string.Create(CultureInfo.InvariantCulture, $"add vertical pocket fillets R >= {opts.MinEndmillRadiusMm:F2}mm (or dogbone relief) because rotating endmills cannot cut sharp 90 deg internal corners")));
        }
        else
        {
            checks.Add(new CncCheck("internal_corner_radius", CncCheckStatus.Pass, "no tight or sharp internal pocket corners detected", null));
        }

        // 4. Thin-wall CNC chatter risk
        double minWallReq = MinWallMm(opts.Material);
        if (feats.WallThickness is WallThicknessReport wt)
        {
            if (wt.P01 < minWallReq * 0.7)
            {
                checks.Add(new CncCheck(
                    "thin_wall_chatter",
                    CncCheckStatus.Fail,
                    string.Create(CultureInfo.InvariantCulture, $"wall_p01={wt.P01:F2}mm (min={wt.Min:F2}mm) is below {opts.Material} CNC minimum {minWallReq:F2}mm"),
                    string.Create(CultureInfo.InvariantCulture, $"thicken walls to >= {minWallReq:F2}mm to avoid deflection and machining chatter")));
            }
            else if (wt.P01 < minWallReq)
            {
                checks.Add(new CncCheck(
                    "thin_wall_chatter",
                    CncCheckStatus.Warn,
                    string.Create(CultureInfo.InvariantCulture, $"thin wall_p01={wt.P01:F2}mm approaches {opts.Material} floor {minWallReq:F2}mm"),
                    string.Create(CultureInfo.InvariantCulture, $"target >= {minWallReq:F2}mm wall thickness for rigid milling")));
            }
            else
            {
                checks.Add(new CncCheck(
                    "thin_wall_chatter",
                    CncCheckStatus.Pass,
                    string.Create(CultureInfo.InvariantCulture, $"wall_p01={wt.P01:F2}mm (med={wt.Median:F2}mm) >= {opts.Material} floor {minWallReq:F2}mm"),
                    null));
            }
        }
        else
        {
            checks.Add(new CncCheck("thin_wall_chatter", CncCheckStatus.Pass, "wall thickness check skipped (insufficient opposing faces)", null));
        }

        // 5. Standard metric drill size check
        var nonStd = new List<string>();
        foreach (BoreInfo b in bores)
        {
            if (!IsStandardMetricDrill(b.Diameter))
            {
                nonStd.Add(string.Create(CultureInfo.InvariantCulture, $"O{b.Diameter:F3}mm"));
            }
        }

        if (nonStd.Count == 0)
        {
            checks.Add(new CncCheck(
                "standard_drill_size",
                CncCheckStatus.Pass,
                bores.Count == 0
                    ? "no bores to check"
                    : string.Create(CultureInfo.InvariantCulture, $"all {bores.Count} bore(s) match standard metric drill/ream sizes"),
                null));
        }
        else
        {
            checks.Add(new CncCheck(
                "standard_drill_size",
                CncCheckStatus.Warn,
                $"non-standard bore diameter(s): {string.Join(", ", nonStd)}",
                "use standard 0.5mm/1.0mm drill increments or plan helical interpolation / boring bar"));
        }

        // 6. Setup / approach-axis count
        int approachAxes = CountDistinctBoreAxes(bores);
        int estimatedSetups = opts.Machine switch
        {
            CncMachine.FiveAxis => Math.Max(1, approachAxes > 3 ? 2 : 1),
            _ => Math.Max(1, approachAxes),
        };
        if (estimatedSetups <= 2)
        {
            checks.Add(new CncCheck(
                "setup_accessibility",
                CncCheckStatus.Pass,
                string.Create(CultureInfo.InvariantCulture, $"{estimatedSetups} estimated setup(s) on {MachineLabel(opts.Machine)} ({approachAxes} bore axis/axes)"),
                null));
        }
        else
        {
            checks.Add(new CncCheck(
                "setup_accessibility",
                CncCheckStatus.Warn,
                string.Create(CultureInfo.InvariantCulture, $"{estimatedSetups} setups required on {MachineLabel(opts.Machine)} ({approachAxes} distinct bore axes)"),
                "align features to fewer orthogonal faces or switch to 5-axis indexing"));
        }

        ImmutableArray<CncCheck> builtChecks = checks.MoveToImmutable();
        CncCheckStatus overall = CncCheckStatus.Pass;
        foreach (CncCheck c in builtChecks)
        {
            if (c.Status == CncCheckStatus.Fail)
            {
                overall = CncCheckStatus.Fail;
                break;
            }

            if (c.Status == CncCheckStatus.Warn)
            {
                overall = CncCheckStatus.Warn;
            }
        }

        return new CncReport(
            partName,
            opts.Machine,
            opts.Material,
            overall,
            feats.Size,
            bores.Count,
            estimatedSetups,
            builtChecks);
    }

    public static ImmutableArray<CncReport> AuditScene(ModelingScene scene, CncOptions opts)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(opts);

        CncOptions resolved = opts;
        if (Math.Abs(opts.ScaleToMm - 1.0) <= 1e-12 && scene.Unit != LengthUnit.Millimeter)
        {
            resolved = opts with { ScaleToMm = scene.Unit.MetersPerUnit * 1000.0 };
        }

        var reports = ImmutableArray.CreateBuilder<CncReport>();
        foreach (string name in scene.PartNames)
        {
            if (scene.TryGetPart(name, out PolyMesh? part) &&
                part is not null &&
                part.Vertices.Length > 0 &&
                part.Faces.Length > 0)
            {
                reports.Add(AuditMesh(name, part, resolved));
            }
        }

        if (reports.Count == 0)
        {
            throw CadException.InvalidGeometry("scene contains no parts");
        }

        return reports.ToImmutable();
    }

    private readonly record struct BoreInfo(double Diameter, double Height, Vec3 Axis);

    private static List<BoreInfo> CollectBores(PolyMesh mesh, MeshFeatures feats)
    {
        var bores = new List<BoreInfo>();

        // Prefer exact analytic concave cylindrical surfaces (matches sculta-cad's AnalyticSurface path).
        if (!mesh.Surfaces.IsDefaultOrEmpty)
        {
            var bySurface = new SortedDictionary<uint, (double MinZ, double MaxZ, AnalyticSurface Surf)>();
            for (int fi = 0; fi < mesh.Faces.Length; fi++)
            {
                Face f = mesh.Faces[fi];
                if (f.Surface is not SurfaceRef sr || sr.SameSense || sr.Id >= (uint)mesh.Surfaces.Length)
                {
                    continue;
                }

                AnalyticSurface surf = mesh.Surfaces[(int)sr.Id];
                if (surf.Kind != AnalyticSurfaceKind.Cylinder || surf.Radius <= 1e-6)
                {
                    continue;
                }

                double zMin = double.PositiveInfinity;
                double zMax = double.NegativeInfinity;
                foreach (int vi in f.VertexIndices)
                {
                    double z = (mesh.Vertices[vi] - surf.Origin).Dot(surf.Axis);
                    if (z < zMin) zMin = z;
                    if (z > zMax) zMax = z;
                }

                if (bySurface.TryGetValue(sr.Id, out var prev))
                {
                    bySurface[sr.Id] = (Math.Min(prev.MinZ, zMin), Math.Max(prev.MaxZ, zMax), surf);
                }
                else
                {
                    bySurface[sr.Id] = (zMin, zMax, surf);
                }
            }

            foreach (var entry in bySurface.Values)
            {
                double h = entry.MaxZ - entry.MinZ;
                if (h > 1e-6)
                {
                    bores.Add(new BoreInfo(entry.Surf.Radius * 2.0, h, entry.Surf.Axis.Normalized()));
                }
            }
        }

        if (bores.Count > 0)
        {
            return bores;
        }

        foreach (CylindricalFeature c in feats.Cylinders)
        {
            if (string.Equals(c.Kind, "bore", StringComparison.Ordinal))
            {
                bores.Add(new BoreInfo(c.Diameter, c.Height, new Vec3(c.Axis[0], c.Axis[1], c.Axis[2]).Normalized()));
            }
        }

        return bores;
    }

    private static double? MinConcaveFilletRadius(PolyMesh mesh)
    {
        if (mesh.Surfaces.IsDefaultOrEmpty)
        {
            return null;
        }

        double? best = null;
        for (int i = 0; i < mesh.Faces.Length; i++)
        {
            if (mesh.Faces[i].Surface is not SurfaceRef sr || sr.SameSense || sr.Id >= (uint)mesh.Surfaces.Length)
            {
                continue;
            }

            AnalyticSurface surf = mesh.Surfaces[(int)sr.Id];
            if (surf.Kind == AnalyticSurfaceKind.Cylinder && double.IsFinite(surf.Radius) && surf.Radius > 1e-6)
            {
                best = best.HasValue ? Math.Min(best.Value, surf.Radius) : surf.Radius;
            }
        }

        return best;
    }

    private static int CountSharpConcaveInternalEdges(PolyMesh mesh)
    {
        var edgeFaces = new SortedDictionary<(int A, int B), List<int>>();
        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> fv = mesh.Faces[fi].VertexIndices;
            for (int k = 0; k < fv.Length; k++)
            {
                int u = fv[k];
                int v = fv[(k + 1) % fv.Length];
                (int A, int B) key = u < v ? (u, v) : (v, u);
                if (!edgeFaces.TryGetValue(key, out List<int>? list))
                {
                    list = new List<int>(2);
                    edgeFaces[key] = list;
                }

                list.Add(fi);
            }
        }

        int count = 0;
        foreach (KeyValuePair<(int A, int B), List<int>> kv in edgeFaces)
        {
            if (kv.Value.Count != 2)
            {
                continue;
            }

            int f0 = kv.Value[0];
            int f1 = kv.Value[1];
            if (!IsPlaneOrUntagged(mesh, f0) || !IsPlaneOrUntagged(mesh, f1))
            {
                continue;
            }

            Vec3 n0 = mesh.ComputeFaceNormal(f0);
            Vec3 n1 = mesh.ComputeFaceNormal(f1);
            if (n0.Dot(n1) > 0.35)
            {
                continue;
            }

            Vec3 mid = (mesh.Vertices[kv.Key.A] + mesh.Vertices[kv.Key.B]) * 0.5;
            Vec3 c1 = mesh.ComputeFaceCentroid(f1);
            if ((c1 - mid).Dot(n0) > 1e-4)
            {
                count++;
            }
        }

        return count;
    }

    private static bool IsPlaneOrUntagged(PolyMesh mesh, int faceIdx)
    {
        if (mesh.Faces[faceIdx].Surface is not SurfaceRef sr ||
            mesh.Surfaces.IsDefaultOrEmpty ||
            sr.Id >= (uint)mesh.Surfaces.Length)
        {
            return true;
        }

        return mesh.Surfaces[(int)sr.Id].Kind == AnalyticSurfaceKind.Plane;
    }

    private static bool IsStandardMetricDrill(double diameterMm)
    {
        if (!double.IsFinite(diameterMm) || diameterMm <= 0.0)
        {
            return false;
        }

        double step = diameterMm <= 25.0 ? 0.5 : 1.0;
        double nearest = Math.Round(diameterMm / step, MidpointRounding.AwayFromZero) * step;
        if (Math.Abs(diameterMm - nearest) <= 0.02)
        {
            return true;
        }

        for (int i = 0; i < TapDrillsMm.Length; i++)
        {
            if (Math.Abs(diameterMm - TapDrillsMm[i]) <= 0.03)
            {
                return true;
            }
        }

        return false;
    }

    private static int CountDistinctBoreAxes(List<BoreInfo> bores)
    {
        var axes = new List<Vec3>();
        foreach (BoreInfo b in bores)
        {
            Vec3 a = b.Axis;
            bool seen = false;
            for (int i = 0; i < axes.Count; i++)
            {
                if (Math.Abs(axes[i].Dot(a)) > 0.995)
                {
                    seen = true;
                    break;
                }
            }

            if (!seen)
            {
                axes.Add(a);
            }
        }

        return axes.Count;
    }
}
