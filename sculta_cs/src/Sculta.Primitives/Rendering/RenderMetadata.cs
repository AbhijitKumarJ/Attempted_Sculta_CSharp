using System;
using System.Collections.Immutable;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Selectors;

namespace Sculta.Primitives.Rendering;

/// <summary>How glTF tangent data should be synthesised for a part.</summary>
public enum TangentKind : byte
{
    Mikk = 0,
    Radial = 1,
}

/// <summary>
/// Immutable tangent-generation directive. Mikk uses corner UV derivatives;
/// Radial derives tangents from a revolution axis and origin.
/// </summary>
public sealed record TangentMode(TangentKind Kind, Vec3 Origin, Vec3 Axis)
{
    public static TangentMode Mikk { get; } = new(TangentKind.Mikk, Vec3.Zero, Vec3.UnitZ);

    public static TangentMode Radial(Vec3 origin, Vec3 axis)
    {
        if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y) || !double.IsFinite(origin.Z) ||
            !double.IsFinite(axis.X) || !double.IsFinite(axis.Y) || !double.IsFinite(axis.Z) ||
            axis.LengthSquared <= 1e-18)
        {
            throw new ArgumentException("radial tangents require a finite, non-zero axis.", nameof(axis));
        }

        return new TangentMode(TangentKind.Radial, origin, axis.Normalized());
    }
}

/// <summary>Which point becomes the local origin when a part is exported.</summary>
public enum PivotKind : byte
{
    Origin = 0,
    Center = 1,
    Base = 2,
    Point = 3,
}

/// <summary>Immutable export pivot. A point pivot applies to exactly one part.</summary>
public sealed record Pivot(PivotKind Kind, Vec3 Point)
{
    public static Pivot Origin { get; } = new(PivotKind.Origin, Vec3.Zero);
    public static Pivot Center { get; } = new(PivotKind.Center, Vec3.Zero);
    public static Pivot Base { get; } = new(PivotKind.Base, Vec3.Zero);

    public static Pivot At(Vec3 point) => new(PivotKind.Point, point);

    public static Pivot Parse(string name) => name.Trim().ToLowerInvariant() switch
    {
        "origin" or "world" => Origin,
        "center" or "centre" => Center,
        "base" or "bottom" => Base,
        _ => throw new ArgumentException($"unknown pivot '{name}' (valid: origin, center, base).", nameof(name)),
    };

    /// <summary>Resolves this pivot to model-space coordinates for the given bounds.</summary>
    public Vec3 Resolve(Aabb bounds)
    {
        if (!bounds.IsValid)
        {
            return Vec3.Zero;
        }

        return Kind switch
        {
            PivotKind.Center => bounds.Center,
            PivotKind.Base => new Vec3(bounds.Center.X, bounds.Center.Y, bounds.Min.Z),
            PivotKind.Point => Point,
            _ => Vec3.Zero,
        };
    }
}

/// <summary>A named decal placement frame attached to a part.</summary>
public sealed record DecalAnchor(
    string Name,
    Vec3 Origin,
    Vec3 Normal,
    Vec3 Up,
    Vec3 Size)
{
    /// <summary>Right-handed tangent axis: up x normal.</summary>
    public Vec3 Right => Up.Cross(Normal).Normalized();

    public static DecalAnchor Create(
        string name,
        Vec3 origin,
        Vec3 normal,
        Vec3 up,
        Vec3 size)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("decal anchor requires a non-empty name.", nameof(name));
        }

        if (!IsFinite(origin) || !IsFinite(normal) || !IsFinite(up) || !IsFinite(size) ||
            normal.LengthSquared <= 1e-12 || size.X <= 1e-9 || size.Y <= 1e-9 || size.Z <= 1e-9)
        {
            throw new ArgumentException("decal anchor requires finite, non-degenerate vectors.", nameof(size));
        }

        Vec3 n = normal.Normalized();
        Vec3 projected = up - n * up.Dot(n);
        if (projected.LengthSquared <= 1e-18)
        {
            throw new ArgumentException("decal anchor 'up' must not be parallel to 'normal'.", nameof(up));
        }

        return new DecalAnchor(name, origin, n, projected.Normalized(), size);
    }

    private static bool IsFinite(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

/// <summary>Per-part rendering metadata; immutable and pointer-stable across snapshots.</summary>
public sealed record MeshRenderMeta(
    TangentMode? Tangents,
    Pivot? Pivot,
    ImmutableArray<DecalAnchor> DecalAnchors)
{
    public static MeshRenderMeta Empty { get; } =
        new(null, null, ImmutableArray<DecalAnchor>.Empty);
}

/// <summary>Parameters for baking display vertex colours onto face corners.</summary>
public sealed record VColorParams(
    ColorRgba? Color = null,
    Vec3? Low = null,
    Vec3? High = null,
    Axis Axis = Axis.Z,
    Vec3? Sun = null,
    Vec3? Shadow = null,
    double Ambient = 0.35,
    int Steps = 0,
    double Ao = 0.0,
    FaceSelector? Selector = null,
    bool Multiply = false);
