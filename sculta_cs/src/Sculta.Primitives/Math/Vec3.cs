using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Sculta.Primitives.Math;

/// <summary>
/// Immutable double-precision 3D vector used for all kernel geometry.
/// </summary>
public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 Zero => new(0.0, 0.0, 0.0);
    public static Vec3 One => new(1.0, 1.0, 1.0);
    public static Vec3 UnitX => new(1.0, 0.0, 0.0);
    public static Vec3 UnitY => new(0.0, 1.0, 0.0);
    public static Vec3 UnitZ => new(0.0, 0.0, 1.0);

    [JsonIgnore]
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    [JsonIgnore]
    public double LengthSquared
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (X * X) + (Y * Y) + (Z * Z);
    }

    [JsonIgnore]
    public double Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => System.Math.Sqrt(LengthSquared);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double Component(Axis axis) => axis switch
    {
        Axis.X => X,
        Axis.Y => Y,
        Axis.Z => Z,
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "Unknown axis.")
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3 WithComponent(Axis axis, double value) => axis switch
    {
        Axis.X => new(value, Y, Z),
        Axis.Y => new(X, value, Z),
        Axis.Z => new(X, Y, value),
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "Unknown axis.")
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double Dot(Vec3 other) => (X * other.X) + (Y * other.Y) + (Z * other.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3 Cross(Vec3 other) => new(
        (Y * other.Z) - (Z * other.Y),
        (Z * other.X) - (X * other.Z),
        (X * other.Y) - (Y * other.X));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3 Normalized(double epsilon = 1e-15)
    {
        double length = Length;
        return length > epsilon ? this / length : Zero;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double DistanceTo(Vec3 other) => (this - other).Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double DistanceSquaredTo(Vec3 other) => (this - other).LengthSquared;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3 Abs() => new(System.Math.Abs(X), System.Math.Abs(Y), System.Math.Abs(Z));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3 Clamp(Vec3 min, Vec3 max) => new(
        System.Math.Clamp(X, min.X, max.X),
        System.Math.Clamp(Y, min.Y, max.Y),
        System.Math.Clamp(Z, min.Z, max.Z));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 Min(Vec3 a, Vec3 b) => new(
        System.Math.Min(a.X, b.X),
        System.Math.Min(a.Y, b.Y),
        System.Math.Min(a.Z, b.Z));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 Max(Vec3 a, Vec3 b) => new(
        System.Math.Max(a.X, b.X),
        System.Math.Max(a.Y, b.Y),
        System.Math.Max(a.Z, b.Z));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 Lerp(Vec3 a, Vec3 b, double t) => a + ((b - a) * t);

    /// <summary>
    /// Transform a surface normal by the inverse-transpose of a diagonal scale <paramref name="scale"/>
    /// and renormalize. Near-zero scale components (<c>|s_i| &lt;= 1e-12</c>) leave that component unchanged;
    /// if the resulting vector is near-zero, returns <c>this</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3 ScaledNormal(Vec3 scale)
    {
        var cof = new Vec3(
            System.Math.Abs(scale.X) > 1e-12 ? X / scale.X : X,
            System.Math.Abs(scale.Y) > 1e-12 ? Y / scale.Y : Y,
            System.Math.Abs(scale.Z) > 1e-12 ? Z / scale.Z : Z);
        return cof.LengthSquared > 1e-18 ? cof.Normalized() : this;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double[] ToArray() => [X, Y, Z];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 operator -(Vec3 v) => new(-v.X, -v.Y, -v.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 operator *(Vec3 v, double scalar) => new(v.X * scalar, v.Y * scalar, v.Z * scalar);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 operator *(double scalar, Vec3 v) => new(v.X * scalar, v.Y * scalar, v.Z * scalar);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3 operator /(Vec3 v, double scalar) => new(v.X / scalar, v.Y / scalar, v.Z / scalar);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"({X:G6}, {Y:G6}, {Z:G6})");
}
