using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Sculta.Application.Sessions;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Cad.SpatialProbe;

/// <summary>Classified geometric surface kind at a probed 3D point.</summary>
public enum ProbedSurfaceType
{
    Plane,
    Cylinder,
    Cone,
    Sphere,
    Torus,
    Freeform,
}

/// <summary>Classified geometric surface at a probed point.</summary>
public sealed record ProbedSurfaceKind(
    ProbedSurfaceType Kind,
    double[]? Normal = null,
    double? Diameter = null,
    double? Radius = null,
    double[]? Axis = null,
    double[]? Origin = null,
    double[]? Center = null,
    double[]? Apex = null,
    double? HalfAngleDeg = null,
    double? MajorDiameter = null,
    double? MinorDiameter = null,
    bool? ConcaveBore = null,
    bool? Concave = null);

/// <summary>Result of probing the closest surface to a 3D query point.</summary>
public sealed record SurfaceProbeResult(
    string Part,
    int FaceIndex,
    string? FaceTag,
    double[] QueryPoint,
    double[] ClosestPoint,
    double Distance,
    double[] Normal,
    ProbedSurfaceKind Surface);

/// <summary>
/// A named surface anchor ("Named Spot") attached to a model feature so rebuilds
/// can verify whether the underlying surface stayed attached.
/// </summary>
public sealed record NamedAnchor(
    string Name,
    string? Part,
    double[] Point,
    double[]? ExpectedNormal = null);

public enum AnchorStatus
{
    OnSurface,
    Drifted,
    Detached,
}

/// <summary>Verification result for one <see cref="NamedAnchor"/> against a rebuilt scene.</summary>
public sealed record AnchorCheckResult(
    string Name,
    AnchorStatus Status,
    string? Part,
    double Displacement,
    double? NormalAngleDeg,
    double[]? ClosestPoint,
    ProbedSurfaceKind? Surface,
    string Message);

/// <summary>
/// Spatial grounding for CAD assemblies: point-at-the-part analytic surface
/// probing and persistent Named Spot anchor verification across rebuilds.
/// Port of <c>sculta-cad/src/spatial.rs</c>.
/// </summary>
public static class SpatialProbeService
{
    public static SurfaceProbeResult ProbeSceneSurface(
        ModelingScene scene,
        double[] queryPoint,
        string? partFilter = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(queryPoint);

        SurfaceProbeResult? best = null;
        foreach (string name in scene.PartNames)
        {
            if (partFilter is not null && !string.Equals(name, partFilter, StringComparison.Ordinal))
            {
                continue;
            }

            if (!scene.TryGetPart(name, out PolyMesh? mesh) || mesh is null || mesh.Faces.Length == 0)
            {
                continue;
            }

            SurfaceProbeResult hit = ProbeMeshSurface(name, mesh, queryPoint);
            if (best is null || hit.Distance < best.Distance)
            {
                best = hit;
            }
        }

        return best ?? throw CadException.InvalidGeometry(
            partFilter is not null
                ? $"part '{partFilter}' not found or has no faces"
                : "scene has no faces to probe");
    }

    public static SurfaceProbeResult ProbeMeshSurface(
        string partName,
        PolyMesh mesh,
        double[] queryPoint)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(queryPoint);
        if (queryPoint.Length != 3)
        {
            throw CadException.InvalidOption("query point must have exactly 3 coordinates [x, y, z]");
        }

        if (mesh.Faces.Length == 0)
        {
            throw CadException.InvalidGeometry($"part '{partName}' has no faces");
        }

        var q = new Vec3(queryPoint[0], queryPoint[1], queryPoint[2]);
        double bestDistSq = double.PositiveInfinity;
        int bestFace = 0;
        Vec3 bestPt = Vec3.Zero;

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            ImmutableArray<int> verts = mesh.Faces[fi].VertexIndices;
            if (verts.Length < 3)
            {
                continue;
            }

            Vec3 p0 = mesh.Vertices[verts[0]];
            for (int k = 1; k < verts.Length - 1; k++)
            {
                Vec3 p1 = mesh.Vertices[verts[k]];
                Vec3 p2 = mesh.Vertices[verts[k + 1]];
                Vec3 c = ClosestPointOnTriangle(q, p0, p1, p2);
                double d2 = (q - c).LengthSquared;
                if (d2 < bestDistSq)
                {
                    bestDistSq = d2;
                    bestFace = fi;
                    bestPt = c;
                }
            }
        }

        if (!double.IsFinite(bestDistSq))
        {
            throw CadException.InvalidGeometry($"part '{partName}' contains only degenerate faces");
        }

        Vec3 n = mesh.ComputeFaceNormal(bestFace);
        Vec3 nUnit = n.LengthSquared > 1e-24 ? n.Normalized() : Vec3.UnitZ;
        ProbedSurfaceKind surface = ClassifyFaceSurface(mesh, bestFace, nUnit);
        ImmutableArray<string> tags = mesh.Faces[bestFace].Tags;
        string? faceTag = !tags.IsDefaultOrEmpty ? tags[0] : null;

        return new SurfaceProbeResult(
            partName,
            bestFace,
            faceTag,
            [queryPoint[0], queryPoint[1], queryPoint[2]],
            [bestPt.X, bestPt.Y, bestPt.Z],
            Math.Sqrt(bestDistSq),
            [nUnit.X, nUnit.Y, nUnit.Z],
            surface);
    }

    public static ImmutableArray<AnchorCheckResult> VerifyAnchors(
        ModelingScene scene,
        IReadOnlyList<NamedAnchor> anchors,
        double posTol = 0.25,
        double detachTol = 5.0,
        double normalTolDeg = 10.0)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(anchors);

        var results = ImmutableArray.CreateBuilder<AnchorCheckResult>(anchors.Count);
        for (int i = 0; i < anchors.Count; i++)
        {
            NamedAnchor a = anchors[i];
            SurfaceProbeResult hit;
            try
            {
                hit = ProbeSceneSurface(scene, a.Point, a.Part);
            }
            catch (CadException ex)
            {
                results.Add(new AnchorCheckResult(
                    a.Name,
                    AnchorStatus.Detached,
                    a.Part,
                    double.PositiveInfinity,
                    null,
                    null,
                    null,
                    $"anchor '{a.Name}' detached: {ex.Message}"));
                continue;
            }

            double? normalAngle = null;
            if (a.ExpectedNormal is { Length: 3 } en)
            {
                Vec3 aN = new Vec3(en[0], en[1], en[2]).Normalized();
                Vec3 bN = new Vec3(hit.Normal[0], hit.Normal[1], hit.Normal[2]).Normalized();
                double cos = Math.Clamp(aN.Dot(bN), -1.0, 1.0);
                normalAngle = Math.Acos(cos) * (180.0 / Math.PI);
            }

            bool normalOk = !normalAngle.HasValue || normalAngle.Value <= normalTolDeg;
            AnchorStatus status;
            string message;
            if (hit.Distance > detachTol)
            {
                status = AnchorStatus.Detached;
                message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"anchor '{a.Name}' is {hit.Distance:F2} units away from nearest surface on '{hit.Part}'");
            }
            else if (hit.Distance > posTol || !normalOk)
            {
                status = AnchorStatus.Drifted;
                string tilt = normalAngle.HasValue
                    ? string.Create(CultureInfo.InvariantCulture, $" (normal tilt {normalAngle.Value:F1} deg)")
                    : string.Empty;
                message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"anchor '{a.Name}' drifted {hit.Distance:F2} units{tilt} on '{hit.Part}'");
            }
            else
            {
                status = AnchorStatus.OnSurface;
                message = $"anchor '{a.Name}' remains attached to '{hit.Part}'";
            }

            results.Add(new AnchorCheckResult(
                a.Name,
                status,
                hit.Part,
                hit.Distance,
                normalAngle,
                hit.ClosestPoint,
                hit.Surface,
                message));
        }

        return results.MoveToImmutable();
    }

    private static ProbedSurfaceKind ClassifyFaceSurface(PolyMesh mesh, int faceIdx, Vec3 fallbackNormal)
    {
        if (mesh.Faces[faceIdx].Surface is SurfaceRef sref &&
            !mesh.Surfaces.IsDefaultOrEmpty &&
            sref.Id < (uint)mesh.Surfaces.Length)
        {
            AnalyticSurface surf = mesh.Surfaces[(int)sref.Id];
            switch (surf.Kind)
            {
                case AnalyticSurfaceKind.Plane:
                {
                    Vec3 n = sref.SameSense ? surf.Axis : -surf.Axis;
                    return new ProbedSurfaceKind(
                        ProbedSurfaceType.Plane,
                        Normal: [n.X, n.Y, n.Z]);
                }
                case AnalyticSurfaceKind.Cylinder:
                    return new ProbedSurfaceKind(
                        ProbedSurfaceType.Cylinder,
                        Diameter: surf.Radius * 2.0,
                        Radius: surf.Radius,
                        Axis: [surf.Axis.X, surf.Axis.Y, surf.Axis.Z],
                        Origin: [surf.Origin.X, surf.Origin.Y, surf.Origin.Z],
                        ConcaveBore: !sref.SameSense);
                case AnalyticSurfaceKind.Cone:
                {
                    double tanA = Math.Tan(surf.SemiAngle);
                    Vec3 apex = Math.Abs(tanA) > 1e-12
                        ? surf.Origin - surf.Axis * (surf.BaseRadius / tanA)
                        : surf.Origin;
                    return new ProbedSurfaceKind(
                        ProbedSurfaceType.Cone,
                        Apex: [apex.X, apex.Y, apex.Z],
                        Axis: [surf.Axis.X, surf.Axis.Y, surf.Axis.Z],
                        HalfAngleDeg: surf.SemiAngle * (180.0 / Math.PI),
                        Concave: !sref.SameSense);
                }
                case AnalyticSurfaceKind.Sphere:
                    return new ProbedSurfaceKind(
                        ProbedSurfaceType.Sphere,
                        Center: [surf.Origin.X, surf.Origin.Y, surf.Origin.Z],
                        Diameter: surf.Radius * 2.0,
                        Radius: surf.Radius,
                        Concave: !sref.SameSense);
                case AnalyticSurfaceKind.Torus:
                    return new ProbedSurfaceKind(
                        ProbedSurfaceType.Torus,
                        Center: [surf.Origin.X, surf.Origin.Y, surf.Origin.Z],
                        Axis: [surf.Axis.X, surf.Axis.Y, surf.Axis.Z],
                        MajorDiameter: surf.MajorRadius * 2.0,
                        MinorDiameter: surf.MinorRadius * 2.0,
                        Concave: !sref.SameSense);
            }
        }

        return new ProbedSurfaceKind(
            ProbedSurfaceType.Freeform,
            Normal: [fallbackNormal.X, fallbackNormal.Y, fallbackNormal.Z]);
    }

    private static Vec3 ClosestPointOnTriangle(Vec3 p, Vec3 a, Vec3 b, Vec3 c)
    {
        Vec3 ab = b - a;
        Vec3 ac = c - a;
        Vec3 ap = p - a;
        double d1 = ab.Dot(ap);
        double d2 = ac.Dot(ap);
        if (d1 <= 0.0 && d2 <= 0.0)
        {
            return a;
        }

        Vec3 bp = p - b;
        double d3 = ab.Dot(bp);
        double d4 = ac.Dot(bp);
        if (d3 >= 0.0 && d4 <= d3)
        {
            return b;
        }

        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0.0 && d1 >= 0.0 && d3 <= 0.0)
        {
            double v = d1 / (d1 - d3);
            return a + ab * v;
        }

        Vec3 cp = p - c;
        double d5 = ab.Dot(cp);
        double d6 = ac.Dot(cp);
        if (d6 >= 0.0 && d5 <= d6)
        {
            return c;
        }

        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0.0 && d2 >= 0.0 && d6 <= 0.0)
        {
            double w = d2 / (d2 - d6);
            return a + ac * w;
        }

        double va = d3 * d6 - d5 * d4;
        if (va <= 0.0 && (d4 - d3) >= 0.0 && (d5 - d6) >= 0.0)
        {
            double w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            return b + (c - b) * w;
        }

        double denom = 1.0 / (va + vb + vc);
        double vv = vb * denom;
        double ww = vc * denom;
        return a + ab * vv + ac * ww;
    }
}
