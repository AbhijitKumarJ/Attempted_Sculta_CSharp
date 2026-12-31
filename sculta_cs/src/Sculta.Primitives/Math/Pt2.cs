using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Sculta.Primitives.Math;

/// <summary>
/// Immutable double-precision 2D point used by planar sketches, offsets, and 2D booleans.
/// </summary>
public readonly record struct Pt2(double X, double Y)
{
    public static Pt2 Zero => new(0.0, 0.0);

    [JsonIgnore]
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

    [JsonIgnore]
    public double LengthSquared
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (X * X) + (Y * Y);
    }

    [JsonIgnore]
    public double Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => System.Math.Sqrt(LengthSquared);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double Dot(Pt2 other) => (X * other.X) + (Y * other.Y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double Cross(Pt2 other) => (X * other.Y) - (Y * other.X);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Pt2 Normalized(double epsilon = 1e-15)
    {
        double len = Length;
        return len > epsilon ? this / len : Zero;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Pt2 Perp() => new(-Y, X);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double DistanceTo(Pt2 other) => (this - other).Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Pt2 Lerp(Pt2 a, Pt2 b, double t) => a + ((b - a) * t);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Pt2 operator +(Pt2 a, Pt2 b) => new(a.X + b.X, a.Y + b.Y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Pt2 operator -(Pt2 a, Pt2 b) => new(a.X - b.X, a.Y - b.Y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Pt2 operator -(Pt2 p) => new(-p.X, -p.Y);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Pt2 operator *(Pt2 p, double s) => new(p.X * s, p.Y * s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Pt2 operator *(double s, Pt2 p) => new(p.X * s, p.Y * s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Pt2 operator /(Pt2 p, double s) => new(p.X / s, p.Y / s);

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"({X:G6}, {Y:G6})");
}
