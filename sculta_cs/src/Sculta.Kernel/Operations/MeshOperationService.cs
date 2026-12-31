using System;
using System.Collections.Immutable;
using System.Linq;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Operations.Internal;
using Sculta.Kernel.Selectors;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Rendering;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations;

/// <summary>Public facade over <see cref="IMeshOperationService"/> workers.</summary>
public sealed class MeshOperationService : IMeshOperationService
{
    private readonly ISelectorResolver _selectors;
    private readonly IBooleanEngine _booleanEngine;

    public MeshOperationService(ISelectorResolver selectors, IBooleanEngine booleanEngine)
    {
        _selectors = selectors ?? throw new ArgumentNullException(nameof(selectors));
        _booleanEngine = booleanEngine ?? throw new ArgumentNullException(nameof(booleanEngine));
    }

    public PolyMesh Extrude(
        PolyMesh mesh,
        FaceSelector selector,
        double distance,
        Vec3? direction = null,
        uint opId = 0) =>
        ExtrudeAndInsetWorker.Extrude(mesh, selector, distance, direction, opId, _selectors, _booleanEngine);

    public PolyMesh Inset(
        PolyMesh mesh,
        FaceSelector selector,
        double amount,
        double depth = 0.0,
        uint opId = 0) =>
        ExtrudeAndInsetWorker.Inset(mesh, selector, amount, depth, opId, _selectors);

    public BevelResult Bevel(
        PolyMesh mesh,
        EdgeSelector selector,
        double width,
        int segments = 1,
        uint opId = 0) =>
        BevelWorker.Bevel(mesh, selector, width, segments, opId, _selectors);

    public PolyMesh SubdivideCatmullClark(
        PolyMesh mesh,
        int levels = 1,
        bool preserveCreases = false,
        double creaseAngleDeg = 45.0,
        uint opId = 0) =>
        CatmullClarkWorker.Subdivide(mesh, levels, preserveCreases, creaseAngleDeg, opId);

    public PolyMesh Shell(PolyMesh mesh, double thickness, bool openTop = true, uint opId = 0) =>
        ShellAndSolidifyWorker.Shell(mesh, thickness, openTop, opId, _booleanEngine);

    public PolyMesh Solidify(
        PolyMesh mesh,
        double thickness,
        double offset = -1.0,
        bool openTop = false,
        uint opId = 0) =>
        ShellAndSolidifyWorker.Solidify(mesh, thickness, offset, openTop, opId);

    public PolyMesh Mirror(PolyMesh mesh, Axis axis, bool unionWithOriginal = true, uint opId = 0) =>
        PatternAndPlacementWorker.Mirror(mesh, axis, unionWithOriginal, opId, _booleanEngine);

    public PolyMesh PatternLinear(
        PolyMesh mesh,
        int count,
        Vec3 step,
        bool unionOverlapping = true,
        int maxFaces = 0,
        uint opId = 0) =>
        PatternAndPlacementWorker.PatternLinear(
            mesh, count, step, unionOverlapping, maxFaces, opId, _booleanEngine);

    public PolyMesh PatternRadial(
        PolyMesh mesh,
        int count,
        double radius = 0.0,
        Axis axis = Axis.Z,
        bool unionOverlapping = true,
        int maxFaces = 0,
        uint opId = 0) =>
        PatternAndPlacementWorker.PatternRadial(
            mesh, count, radius, axis, unionOverlapping, maxFaces, opId, _booleanEngine);

    public PolyMesh Align(PolyMesh mesh, Axis axis, AlignMode mode, double targetValue) =>
        PatternAndPlacementWorker.Align(mesh, axis, mode, targetValue);

    public PolyMesh AlignZ0(PolyMesh mesh, double z0 = 0.0) =>
        PatternAndPlacementWorker.Align(mesh, Axis.Z, AlignMode.Min, z0);

    public PolyMesh PlaceOn(PolyMesh mesh, PolyMesh baseMesh, double gap = 0.0) =>
        PatternAndPlacementWorker.PlaceOn(mesh, baseMesh, gap);

    public PolyMesh ApplyMaterial(PolyMesh mesh, MaterialDescriptor material, FaceSelector? selector = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(material);

        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(mesh);
        ushort materialId = ushort.MaxValue;
        for (int i = 0; i < builder.MaterialCount; i++)
        {
            if (Equals(mesh.Materials[i], material))
            {
                materialId = (ushort)i;
                break;
            }
        }

        if (materialId == ushort.MaxValue)
        {
            materialId = builder.AddMaterial(material);
        }

        ImmutableArray<int> selected = selector is null
            ? [.. Enumerable.Range(0, mesh.Faces.Length)]
            : _selectors.SelectFaces(mesh, selector);

        for (int i = 0; i < selected.Length; i++)
        {
            builder.SetFaceMaterial(selected[i], materialId);
        }

        return builder.Build();
    }

    public PolyMesh SmoothNormals(PolyMesh mesh, double angleDeg = 35.0, bool weighted = true)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(mesh);
        builder.SmoothAngleDeg = double.IsFinite(angleDeg) ? Math.Clamp(angleDeg, 0.0, 180.0) : 35.0;
        builder.WeightedNormals = weighted;
        return builder.Build();
    }

    public PolyMesh FlatNormals(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(mesh);
        builder.SmoothAngleDeg = null;
        builder.WeightedNormals = false;
        return builder.Build();
    }

    public PolyMesh Tangents(PolyMesh mesh, TangentMode mode, uint opId = 0)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(mode);
        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(mesh);
        builder.RenderMeta = mesh.RenderMeta with { Tangents = mode };
        return builder.Build();
    }

    public PolyMesh VColor(PolyMesh mesh, VColorParams parameters, uint opId = 0)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(parameters);

        if (parameters.Ambient is < 0.0 or > 1.0 || parameters.Ao is < 0.0 or > 1.0 || parameters.Steps == 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(parameters),
                "vcolor requires ambient/ao in [0,1] and steps != 1.");
        }

        ImmutableArray<int> selected = parameters.Selector is null
            ? [.. Enumerable.Range(0, mesh.Faces.Length)]
            : _selectors.SelectFaces(mesh, parameters.Selector);
        var selectedMask = new bool[mesh.Faces.Length];
        for (int i = 0; i < selected.Length; i++)
        {
            if ((uint)selected[i] < (uint)selectedMask.Length)
            {
                selectedMask[selected[i]] = true;
            }
        }

        ColorRgba baseColor = parameters.Color ?? new ColorRgba(1f, 1f, 1f, 1f);
        Vec3 sun = parameters.Sun is { } s && s.LengthSquared > 1e-18 ? s.Normalized() : Vec3.Zero;
        Vec3 shadow = parameters.Shadow is { } sh && sh.LengthSquared > 1e-18 ? sh.Normalized() : Vec3.Zero;

        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(mesh);
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            if (!selectedMask[f])
            {
                continue;
            }

            Face face = mesh.Faces[f];
            ImmutableArray<int> corners = face.VertexIndices;
            var colors = ImmutableArray.CreateBuilder<ColorRgba>(corners.Length);
            Vec3 normal = mesh.ComputeFaceNormal(f);
            for (int c = 0; c < corners.Length; c++)
            {
                Vec3 p = mesh.Vertices[corners[c]];
                colors.Add(Shade(p, normal, baseColor, parameters, sun, shadow));
            }

            builder.SetFaceColors(f, colors.MoveToImmutable());
        }

        return builder.Build();
    }

    public PolyMesh AddDecalAnchor(PolyMesh mesh, DecalAnchor anchor, uint opId = 0)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(anchor);

        var anchors = ImmutableArray.CreateBuilder<DecalAnchor>(mesh.RenderMeta.DecalAnchors.Length + 1);
        foreach (DecalAnchor existing in mesh.RenderMeta.DecalAnchors)
        {
            if (!string.Equals(existing.Name, anchor.Name, StringComparison.Ordinal))
            {
                anchors.Add(existing);
            }
        }

        anchors.Add(anchor);
        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(mesh);
        builder.RenderMeta = mesh.RenderMeta with { DecalAnchors = anchors.ToImmutable() };
        return builder.Build();
    }

    public PolyMesh SetPivot(PolyMesh mesh, Pivot pivot)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(pivot);
        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(mesh);
        builder.RenderMeta = mesh.RenderMeta with { Pivot = pivot };
        return builder.Build();
    }

    private static ColorRgba Shade(
        Vec3 point,
        Vec3 normal,
        ColorRgba baseColor,
        VColorParams p,
        Vec3 sun,
        Vec3 shadow)
    {
        double shade = 1.0;
        if (p.Low is { } lo && p.High is { } hi)
        {
            double loValue = Component(lo, p.Axis);
            double hiValue = Component(hi, p.Axis);
            double span = hiValue - loValue;
            double t = span > 1e-12 ? (Component(point, p.Axis) - loValue) / span : 0.0;
            shade = p.Ambient + ((1.0 - p.Ambient) * Math.Clamp(t, 0.0, 1.0));
        }

        if (sun.LengthSquared > 1e-18)
        {
            double d = normal.Dot(sun);
            if (p.Steps >= 2)
            {
                double bands = p.Steps - 1;
                d = Math.Round(d * bands) / bands;
            }

            shade *= p.Ambient + ((1.0 - p.Ambient) * Math.Clamp((d + 1.0) * 0.5, 0.0, 1.0));
        }

        if (p.Ao > 0.0 && shadow.LengthSquared > 1e-18)
        {
            double down = normal.Dot(shadow);
            shade *= 1.0 - (p.Ao * Math.Clamp((-down + 1.0) * 0.5, 0.0, 1.0));
        }

        shade = Math.Clamp(shade, 0.0, 1.0);
        float f = (float)shade;
        return new ColorRgba(
            baseColor.R * f,
            baseColor.G * f,
            baseColor.B * f,
            baseColor.A);
    }

    private static double Component(Vec3 v, Axis axis) => axis switch
    {
        Axis.X => v.X,
        Axis.Y => v.Y,
        _ => v.Z,
    };
}
