using System;
using System.Runtime.CompilerServices;

namespace Sculta.Primitives.Math;

/// <summary>
/// Axis-aligned bounding box. <see cref="Empty"/> is the identity for
/// <see cref="Include(Vec3)"/> and <see cref="Union(Aabb)"/>.
/// </summary>
public readonly record struct Aabb(Vec3 Min, Vec3 Max)
{
    public static Aabb Empty => new(
        new(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity),
        new(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity));

    public bool IsValid =>
        Min.IsFinite && Max.IsFinite &&
        Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z;

    public Vec3 Size => IsValid ? Max - Min : Vec3.Zero;
    public Vec3 Center => IsValid ? (Min + Max) * 0.5 : Vec3.Zero;
    public double Diagonal => Size.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Aabb Include(Vec3 point) => new(Vec3.Min(Min, point), Vec3.Max(Max, point));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Aabb Union(Aabb other) => !other.IsValid
        ? this
        : !IsValid
            ? other
            : new(Vec3.Min(Min, other.Min), Vec3.Max(Max, other.Max));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Aabb Expand(double margin) => !IsValid
        ? Empty
        : new(
            new(Min.X - margin, Min.Y - margin, Min.Z - margin),
            new(Max.X + margin, Max.Y + margin, Max.Z + margin));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersects(Aabb other, double tolerance = 0.0) =>
        IsValid && other.IsValid &&
        Min.X <= other.Max.X + tolerance && Max.X >= other.Min.X - tolerance &&
        Min.Y <= other.Max.Y + tolerance && Max.Y >= other.Min.Y - tolerance &&
        Min.Z <= other.Max.Z + tolerance && Max.Z >= other.Min.Z - tolerance;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(Vec3 point, double tolerance = 0.0) =>
        IsValid &&
        point.X >= Min.X - tolerance && point.X <= Max.X + tolerance &&
        point.Y >= Min.Y - tolerance && point.Y <= Max.Y + tolerance &&
        point.Z >= Min.Z - tolerance && point.Z <= Max.Z + tolerance;

    public static Aabb FromPoints(ReadOnlySpan<Vec3> points)
    {
        Aabb box = Empty;
        for (int i = 0; i < points.Length; i++)
        {
            box = box.Include(points[i]);
        }
        return box;
    }
}
