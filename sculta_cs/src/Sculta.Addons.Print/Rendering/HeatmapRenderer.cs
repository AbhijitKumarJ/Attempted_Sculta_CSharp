using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using Sculta.Addons.Print.Dfm;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Units;
using Sculta.Kernel.Rendering;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Topology;

namespace Sculta.Addons.Print.Rendering;

/// <summary>
/// 5-slot diagnostic severity palette mapped 1-to-1 from <see cref="FaceSeverity"/> (0..4)
/// onto <see cref="PolyMesh.Materials"/> and face <c>MaterialId</c>.
/// </summary>
public static class HeatmapPalette
{
    public const string OkName = "dfm_ok";
    public const string BedContactName = "dfm_bed_contact";
    public const string BridgeName = "dfm_bridge";
    public const string WarningName = "dfm_warning";
    public const string CriticalName = "dfm_critical";

    public static readonly ImmutableArray<MaterialDescriptor> Materials =
    [
        // 0: Ok — cool light neutral gray-green
        Slot(OkName, 0.72f, 0.80f, 0.74f, 0.65f),
        // 1: BedContact — clear cobalt blue
        Slot(BedContactName, 0.20f, 0.48f, 0.88f, 0.55f),
        // 2: Bridge — cyan-teal
        Slot(BridgeName, 0.14f, 0.74f, 0.78f, 0.55f),
        // 3: Warning — vivid amber
        Slot(WarningName, 0.96f, 0.68f, 0.14f, 0.50f),
        // 4: Critical — high-contrast signal red
        Slot(CriticalName, 0.92f, 0.18f, 0.16f, 0.45f),
    ];

    private static MaterialDescriptor Slot(string name, float r, float g, float b, float roughness) =>
        new()
        {
            Name = name,
            Color = new ColorRgba(r, g, b, 1.0f),
            Metallic = 0.05f,
            Roughness = roughness,
        };
}

public static class HeatmapRenderer
{
    private static readonly SoftwareRenderer CoreRenderer = new();

    /// <summary>
    /// Clones <paramref name="mesh"/>, replaces its material table with the 5-slot DFM severity palette,
    /// and assigns each face's <c>MaterialId</c> from <paramref name="faceSeverities"/>
    /// (defaulting trailing faces to <see cref="FaceSeverity.Ok"/> if shorter).
    /// </summary>
    public static PolyMesh BuildHeatmapMesh(PolyMesh mesh, IReadOnlyList<FaceSeverity> faceSeverities)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(faceSeverities);

        var builder = new PolyMeshBuilder(mesh.Vertices.Length, mesh.Faces.Length)
        {
            SmoothAngleDeg = mesh.SmoothAngleDeg,
            WeightedNormals = mesh.WeightedNormals,
        };

        foreach (Sculta.Primitives.Math.Vec3 vertex in mesh.Vertices)
        {
            builder.AddVertex(vertex);
        }

        foreach (MaterialDescriptor material in HeatmapPalette.Materials)
        {
            builder.AddMaterial(material);
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            FaceSeverity sev = fi < faceSeverities.Count ? faceSeverities[fi] : FaceSeverity.Ok;
            Face face = mesh.Faces[fi];
            ushort materialId = (ushort)sev;

            if (face.HasUvs)
            {
                string? firstTag = face.Tags.IsDefaultOrEmpty ? null : face.Tags[0];
                builder.AddFace(
                    face.VertexIndices.AsSpan(),
                    face.OpId,
                    firstTag,
                    materialId,
                    face.Lineage,
                    face.Uvs);
            }
            else
            {
                builder.AddFaceWithTags(
                    face.VertexIndices,
                    face.OpId,
                    face.Tags,
                    materialId,
                    face.Lineage);
            }
        }

        return builder.Build();
    }

    /// <summary>
    /// Merges all parts of <paramref name="geometry"/> in deterministic sorted part-name order,
    /// matching <see cref="DfmAuditor.Audit"/> face ordering.
    /// </summary>
    public static PolyMesh MergeGeometryForHeatmap(LoadedGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return PrintInputLoader.MergeParts(geometry.PartsMm);
    }

    /// <summary>
    /// Renders a 2x2 diagnostic heatmap PNG (Front, Right, Top, Iso).
    /// <paramref name="size"/> must be > 0 and is clamped to [128, 2048] by <see cref="SoftwareRenderer"/>.
    /// </summary>
    public static byte[] RenderHeatmapPng(
        PolyMesh mesh,
        IReadOnlyList<FaceSeverity> faceSeverities,
        int size = 512)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(faceSeverities);

        if (size <= 0)
        {
            throw new PrintException(PrintErrorKind.Render, "Heatmap PNG size must be > 0.");
        }

        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw new PrintException(PrintErrorKind.Render, "Cannot render heatmap for an empty mesh.");
        }

        PrintUnitBridge.ValidateMeshFinite(mesh);

        if (faceSeverities.Count != mesh.Faces.Length)
        {
            throw new PrintException(
                PrintErrorKind.Render,
                $"face_severities length ({faceSeverities.Count}) does not match mesh face count ({mesh.Faces.Length}).");
        }

        PolyMesh diag = BuildHeatmapMesh(mesh, faceSeverities);
        try
        {
            return CoreRenderer.RenderQuadPng(diag, size);
        }
        catch (Exception ex) when (ex is not PrintException)
        {
            throw new PrintException(PrintErrorKind.Render, $"Failed to rasterize heatmap PNG: {ex.Message}", ex);
        }
    }

    public static byte[] RenderReportHeatmapPng(PolyMesh mesh, DfmReport report, int size = 512)
    {
        ArgumentNullException.ThrowIfNull(report);
        return RenderHeatmapPng(mesh, report.FaceSeverities, size);
    }

    public static byte[] RenderGeometryHeatmapPng(LoadedGeometry geometry, DfmReport report, int size = 512)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(report);
        PolyMesh merged = MergeGeometryForHeatmap(geometry);
        return RenderHeatmapPng(merged, report.FaceSeverities, size);
    }
}
