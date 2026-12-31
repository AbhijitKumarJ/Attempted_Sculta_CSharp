using System;
using System.Runtime.CompilerServices;

namespace Sculta.Primitives.Math;

/// <summary>
/// Immutable double-precision affine 3x4 transform (3x3 linear matrix + translation).
/// Matches Sculta's right-handed, Z-up coordinate conventions.
/// </summary>
public readonly record struct Transform3D(
    double M00, double M01, double M02,
    double M10, double M11, double M12,
    double M20, double M21, double M22,
    Vec3 Translation)
{
    public static Transform3D Identity => new(
        1.0, 0.0, 0.0,
        0.0, 1.0, 0.0,
        0.0, 0.0, 1.0,
        Vec3.Zero);

    public double Determinant =>
        (M00 * ((M11 * M22) - (M12 * M21))) -
        (M01 * ((M10 * M22) - (M12 * M20))) +
        (M02 * ((M10 * M21) - (M11 * M20)));

    public bool FlipsOrientation => Determinant < 0.0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3 TransformPoint(Vec3 p) => new(
        (M00 * p.X) + (M01 * p.Y) + (M02 * p.Z) + Translation.X,
        (M10 * p.X) + (M11 * p.Y) + (M12 * p.Z) + Translation.Y,
        (M20 * p.X) + (M21 * p.Y) + (M22 * p.Z) + Translation.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3 TransformVector(Vec3 v) => new(
        (M00 * v.X) + (M01 * v.Y) + (M02 * v.Z),
        (M10 * v.X) + (M11 * v.Y) + (M12 * v.Z),
        (M20 * v.X) + (M21 * v.Y) + (M22 * v.Z));

    public static Transform3D FromTranslation(Vec3 offset) => Identity with { Translation = offset };

    public static Transform3D FromScale(double sx, double sy, double sz) => new(
        sx, 0.0, 0.0,
        0.0, sy, 0.0,
        0.0, 0.0, sz,
        Vec3.Zero);

    public static Transform3D FromScale(Vec3 scale) => FromScale(scale.X, scale.Y, scale.Z);

    public static Transform3D FromAxisAngle(Axis axis, double radians)
    {
        double c = System.Math.Cos(radians);
        double s = System.Math.Sin(radians);
        return axis switch
        {
            Axis.X => new(1, 0, 0, 0, c, -s, 0, s, c, Vec3.Zero),
            Axis.Y => new(c, 0, s, 0, 1, 0, -s, 0, c, Vec3.Zero),
            Axis.Z => new(c, -s, 0, s, c, 0, 0, 0, 1, Vec3.Zero),
            _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "Unknown axis.")
        };
    }

    public static Transform3D FromEulerDegreesXyz(double rxDeg, double ryDeg, double rzDeg)
    {
        const double DegToRad = System.Math.PI / 180.0;
        return Compose(
            FromAxisAngle(Axis.Z, rzDeg * DegToRad),
            Compose(
                FromAxisAngle(Axis.Y, ryDeg * DegToRad),
                FromAxisAngle(Axis.X, rxDeg * DegToRad)));
    }

    /// <summary>
    /// Returns <paramref name="outer"/> ∘ <paramref name="inner"/>: the result applies
    /// <paramref name="inner"/> first, then <paramref name="outer"/>.
    /// </summary>
    public static Transform3D Compose(Transform3D outer, Transform3D inner) => new(
        (outer.M00 * inner.M00) + (outer.M01 * inner.M10) + (outer.M02 * inner.M20),
        (outer.M00 * inner.M01) + (outer.M01 * inner.M11) + (outer.M02 * inner.M21),
        (outer.M00 * inner.M02) + (outer.M01 * inner.M12) + (outer.M02 * inner.M22),

        (outer.M10 * inner.M00) + (outer.M11 * inner.M10) + (outer.M12 * inner.M20),
        (outer.M10 * inner.M01) + (outer.M11 * inner.M11) + (outer.M12 * inner.M21),
        (outer.M10 * inner.M02) + (outer.M11 * inner.M12) + (outer.M12 * inner.M22),

        (outer.M20 * inner.M00) + (outer.M21 * inner.M10) + (outer.M22 * inner.M20),
        (outer.M20 * inner.M01) + (outer.M21 * inner.M11) + (outer.M22 * inner.M21),
        (outer.M20 * inner.M02) + (outer.M21 * inner.M12) + (outer.M22 * inner.M22),

        outer.TransformPoint(inner.Translation));
}
