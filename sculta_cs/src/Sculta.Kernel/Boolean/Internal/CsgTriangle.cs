using System.Collections.Immutable;
using Sculta.Primitives.Analytic;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Boolean.Internal;

/// <summary>
/// A single oriented triangle carrying the material, tag, lineage, and
/// optional analytic surface reference that must survive the boolean pipeline.
/// </summary>
internal readonly record struct CsgTriangle(
    Vec3 A,
    Vec3 B,
    Vec3 C,
    LineageId Lineage,
    uint OpId,
    ushort MaterialId,
    ImmutableArray<string> Tags,
    bool FromTool,
    SurfaceRef? Surface = null)
{
    public Aabb Bounds => new(
        Vec3.Min(A, Vec3.Min(B, C)),
        Vec3.Max(A, Vec3.Max(B, C)));

    public Vec3 Centroid => (A + B + C) * (1.0 / 3.0);

    public Vec3 Normal => (B - A).Cross(C - A).Normalized();

    public double Area => 0.5 * (B - A).Cross(C - A).Length;

    public CsgTriangle Flipped() => this with { B = C, C = B, Surface = Surface?.Flipped() };
}
