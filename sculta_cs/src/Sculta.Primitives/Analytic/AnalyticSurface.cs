using System;
using Sculta.Primitives.Math;

namespace Sculta.Primitives.Analytic;

/// <summary>
/// Reference from a <see cref="Topology.Face"/> to an
/// <see cref="AnalyticSurface"/> entry on its owning mesh.
/// </summary>
public readonly record struct SurfaceRef(uint Id, bool SameSense)
{
    public SurfaceRef Flipped() => new(Id, !SameSense);
}

public enum AnalyticSurfaceKind : byte
{
    Plane = 0,
    Cylinder = 1,
    Cone = 2,
    Sphere = 3,
    Torus = 4,
}

/// <summary>
/// Exact implicit/parametric surface primitive aligned with ISO 10303-21 (STEP
/// AP214). Port of <c>sculta-core/src/analytic.rs</c>.
/// </summary>
public sealed record AnalyticSurface(
    AnalyticSurfaceKind Kind,
    Vec3 Origin,
    Vec3 Axis,
    Vec3 RefDir,
    double Radius,
    double Secondary)
{
    /// <summary>
    /// Minimum radial segment count for a revolved/cylindrical primitive to be
    /// tagged as a curved analytic quadric.
    /// </summary>
    public const int MinAnalyticCurvedSegs = 16;

    /// <summary>For <see cref="AnalyticSurfaceKind.Cone"/>, stores base radius.</summary>
    public double BaseRadius => Radius;

    /// <summary>For <see cref="AnalyticSurfaceKind.Cone"/>, stores semi-angle in radians.</summary>
    public double SemiAngle => Secondary;

    /// <summary>For <see cref="AnalyticSurfaceKind.Torus"/>, stores major radius.</summary>
    public double MajorRadius => Radius;

    /// <summary>For <see cref="AnalyticSurfaceKind.Torus"/>, stores minor radius.</summary>
    public double MinorRadius => Secondary;

    /// <summary>Deterministic unit vector orthogonal to unit <paramref name="axis"/>.</summary>
    public static Vec3 OrthoRefDir(Vec3 axis, Vec3? preferred = null)
    {
        if (preferred is Vec3 p)
        {
            Vec3 proj = p - (axis * p.Dot(axis));
            if (proj.LengthSquared > 1e-18)
            {
                return proj.Normalized();
            }
        }

        Vec3 fallback = System.Math.Abs(axis.X) < 0.9 ? Vec3.UnitX : Vec3.UnitY;
        return fallback.Cross(axis).Normalized();
    }

    public static AnalyticSurface Plane(Vec3 origin, Vec3 normal)
    {
        Vec3 n = normal.Normalized();
        return new(AnalyticSurfaceKind.Plane, origin, n, OrthoRefDir(n), 0.0, 0.0);
    }

    public static AnalyticSurface Cylinder(Vec3 origin, Vec3 axis, double radius)
    {
        Vec3 a = axis.Normalized();
        return new(AnalyticSurfaceKind.Cylinder, origin, a, OrthoRefDir(a, Vec3.UnitX), radius, 0.0);
    }

    public static AnalyticSurface Cone(Vec3 origin, Vec3 axis, double baseRadius, double semiAngle)
    {
        Vec3 a = axis.Normalized();
        double clampedAngle = System.Math.Clamp(semiAngle, 1e-7, (System.Math.PI * 0.5) - 1e-7);
        return new(
            AnalyticSurfaceKind.Cone,
            origin,
            a,
            OrthoRefDir(a, Vec3.UnitX),
            System.Math.Max(0.0, baseRadius),
            clampedAngle);
    }

    public static AnalyticSurface Sphere(Vec3 center, double radius) =>
        new(AnalyticSurfaceKind.Sphere, center, Vec3.UnitZ, Vec3.UnitX, radius, 0.0);

    public static AnalyticSurface Torus(Vec3 center, Vec3 axis, double majorRadius, double minorRadius)
    {
        Vec3 a = axis.Normalized();
        return new(AnalyticSurfaceKind.Torus, center, a, OrthoRefDir(a, Vec3.UnitX), majorRadius, minorRadius);
    }

    public bool IsValid => Kind switch
    {
        AnalyticSurfaceKind.Plane =>
            Origin.IsFinite && Axis.IsFinite && RefDir.IsFinite &&
            Axis.LengthSquared > 0.5 && RefDir.LengthSquared > 0.5,
        AnalyticSurfaceKind.Cylinder =>
            Origin.IsFinite && Axis.IsFinite && RefDir.IsFinite &&
            Axis.LengthSquared > 0.5 && double.IsFinite(Radius) && Radius > 1e-9,
        AnalyticSurfaceKind.Cone =>
            Origin.IsFinite && Axis.IsFinite && RefDir.IsFinite &&
            Axis.LengthSquared > 0.5 &&
            double.IsFinite(Radius) && Radius >= 0.0 &&
            double.IsFinite(Secondary) && Secondary > 1e-7 && Secondary < (System.Math.PI * 0.5) - 1e-7,
        AnalyticSurfaceKind.Sphere =>
            Origin.IsFinite && Axis.IsFinite && RefDir.IsFinite &&
            double.IsFinite(Radius) && Radius > 1e-9,
        AnalyticSurfaceKind.Torus =>
            Origin.IsFinite && Axis.IsFinite && RefDir.IsFinite &&
            double.IsFinite(Radius) && double.IsFinite(Secondary) &&
            Secondary > 1e-9 && Radius > Secondary + 1e-9,
        _ => false,
    };

    public double SignedDistance(Vec3 p)
    {
        switch (Kind)
        {
            case AnalyticSurfaceKind.Plane:
                return (p - Origin).Dot(Axis);
            case AnalyticSurfaceKind.Cylinder:
            {
                Vec3 d = p - Origin;
                Vec3 radial = d - (Axis * d.Dot(Axis));
                return radial.Length - Radius;
            }
            case AnalyticSurfaceKind.Cone:
            {
                Vec3 d = p - Origin;
                double z = d.Dot(Axis);
                double radial = (d - (Axis * z)).Length;
                (double sa, double ca) = System.Math.SinCos(Secondary);
                return ((radial - Radius) * ca) - (z * sa);
            }
            case AnalyticSurfaceKind.Sphere:
                return (p - Origin).Length - Radius;
            case AnalyticSurfaceKind.Torus:
            {
                Vec3 d = p - Origin;
                double z = d.Dot(Axis);
                double rxy = (d - (Axis * z)).Length;
                double dr = rxy - Radius;
                return System.Math.Sqrt((dr * dr) + (z * z)) - Secondary;
            }
            default:
                return double.NaN;
        }
    }

    public Vec3 UnitNormal(Vec3 p)
    {
        switch (Kind)
        {
            case AnalyticSurfaceKind.Plane:
                return Axis;
            case AnalyticSurfaceKind.Cylinder:
            {
                Vec3 d = p - Origin;
                Vec3 radial = d - (Axis * d.Dot(Axis));
                return radial.LengthSquared > 1e-24 ? radial.Normalized() : RefDir;
            }
            case AnalyticSurfaceKind.Cone:
            {
                Vec3 d = p - Origin;
                Vec3 radial = d - (Axis * d.Dot(Axis));
                Vec3 er = radial.LengthSquared > 1e-24 ? radial.Normalized() : RefDir;
                (double sa, double ca) = System.Math.SinCos(Secondary);
                return ((er * ca) - (Axis * sa)).Normalized();
            }
            case AnalyticSurfaceKind.Sphere:
            {
                Vec3 d = p - Origin;
                return d.LengthSquared > 1e-24 ? d.Normalized() : Axis;
            }
            case AnalyticSurfaceKind.Torus:
            {
                Vec3 d = p - Origin;
                double z = d.Dot(Axis);
                Vec3 radial = d - (Axis * z);
                Vec3 er = radial.LengthSquared > 1e-24 ? radial.Normalized() : RefDir;
                Vec3 tubeCenter = Origin + (er * Radius);
                Vec3 toP = p - tubeCenter;
                return toP.LengthSquared > 1e-24 ? toP.Normalized() : er;
            }
            default:
                return Vec3.UnitZ;
        }
    }

    public Vec3 OrientedNormal(Vec3 p, bool sameSense)
    {
        Vec3 n = UnitNormal(p);
        return sameSense ? n : -n;
    }

    public Vec3 ProjectPoint(Vec3 p) => p - (UnitNormal(p) * SignedDistance(p));

    public AnalyticSurface Translated(Vec3 delta) => this with { Origin = Origin + delta };

    /// <summary>
    /// Transforms this surface by an affine transform; returns <c>null</c> when
    /// a non-uniform scale or shear turns a circular quadric into an
    /// unsupported surface so callers can demote just those faces to facets.
    /// </summary>
    public AnalyticSurface? Transformed(in Transform3D t)
    {
        Vec3 c0 = new(t.M00, t.M10, t.M20);
        Vec3 c1 = new(t.M01, t.M11, t.M21);
        Vec3 c2 = new(t.M02, t.M12, t.M22);
        double s0 = c0.Length;
        double s1 = c1.Length;
        double s2 = c2.Length;
        double maxS = System.Math.Max(s0, System.Math.Max(s1, s2));
        if (!double.IsFinite(maxS) || s0 < 1e-12 || s1 < 1e-12 || s2 < 1e-12)
        {
            return null;
        }

        // Check column orthogonality (no shear).
        double o01 = System.Math.Abs(c0.Dot(c1)) / (s0 * s1);
        double o12 = System.Math.Abs(c1.Dot(c2)) / (s1 * s2);
        double o02 = System.Math.Abs(c0.Dot(c2)) / (s0 * s2);
        if (o01 > 1e-7 || o12 > 1e-7 || o02 > 1e-7)
        {
            return null;
        }

        Vec3 newOrigin = t.TransformPoint(Origin);
        bool isUniform = System.Math.Abs(s0 - s1) <= 1e-9 * maxS &&
                         System.Math.Abs(s1 - s2) <= 1e-9 * maxS;

        if (Kind == AnalyticSurfaceKind.Plane)
        {
            // Covariant normal transform via cofactor transpose (handles non-uniform scale & reflections).
            Vec3 n = new(
                ((t.M11 * t.M22) - (t.M12 * t.M21)) * Axis.X + ((t.M12 * t.M20) - (t.M10 * t.M22)) * Axis.Y + ((t.M10 * t.M21) - (t.M11 * t.M20)) * Axis.Z,
                ((t.M02 * t.M21) - (t.M01 * t.M22)) * Axis.X + ((t.M00 * t.M22) - (t.M02 * t.M20)) * Axis.Y + ((t.M01 * t.M20) - (t.M00 * t.M21)) * Axis.Z,
                ((t.M01 * t.M12) - (t.M02 * t.M11)) * Axis.X + ((t.M02 * t.M10) - (t.M00 * t.M12)) * Axis.Y + ((t.M00 * t.M11) - (t.M01 * t.M10)) * Axis.Z);
            if (n.LengthSquared < 1e-24)
            {
                return null;
            }

            if (t.Determinant < 0.0)
            {
                n = -n;
            }

            n = n.Normalized();
            return new(Kind, newOrigin, n, OrthoRefDir(n, t.TransformVector(RefDir)), 0.0, 0.0);
        }

        if (!isUniform)
        {
            return null;
        }

        Vec3 newAxis = t.TransformVector(Axis).Normalized();
        Vec3 newRef = OrthoRefDir(newAxis, t.TransformVector(RefDir));
        return Kind switch
        {
            AnalyticSurfaceKind.Cylinder => new(Kind, newOrigin, newAxis, newRef, Radius * s0, 0.0),
            AnalyticSurfaceKind.Cone => new(Kind, newOrigin, newAxis, newRef, Radius * s0, Secondary),
            AnalyticSurfaceKind.Sphere => new(Kind, newOrigin, newAxis, newRef, Radius * s0, 0.0),
            AnalyticSurfaceKind.Torus => new(Kind, newOrigin, newAxis, newRef, Radius * s0, Secondary * s0),
            _ => null,
        };
    }

    public bool SameOrientedPlane(bool sameSenseA, AnalyticSurface other, bool sameSenseB, double distTol)
    {
        if (Kind != AnalyticSurfaceKind.Plane || other.Kind != AnalyticSurfaceKind.Plane)
        {
            return false;
        }

        Vec3 effA = sameSenseA ? Axis : -Axis;
        Vec3 effB = sameSenseB ? other.Axis : -other.Axis;
        return effA.Dot(effB) > 1.0 - 1e-8 &&
               System.Math.Abs((other.Origin - Origin).Dot(effA)) <= distTol;
    }

    public bool SameOrientedQuadric(bool sameSenseA, AnalyticSurface other, bool sameSenseB, double distTol)
    {
        if (sameSenseA != sameSenseB || Kind != other.Kind)
        {
            return false;
        }

        switch (Kind)
        {
            case AnalyticSurfaceKind.Cylinder:
            {
                Vec3 d = other.Origin - Origin;
                Vec3 perp = d - (Axis * d.Dot(Axis));
                return System.Math.Abs(Axis.Dot(other.Axis)) > 1.0 - 1e-8 &&
                       System.Math.Abs(Radius - other.Radius) <= distTol &&
                       perp.Length <= distTol;
            }
            case AnalyticSurfaceKind.Sphere:
                return (Origin - other.Origin).Length <= distTol &&
                       System.Math.Abs(Radius - other.Radius) <= distTol;
            case AnalyticSurfaceKind.Torus:
                return (Origin - other.Origin).Length <= distTol &&
                       System.Math.Abs(Axis.Dot(other.Axis)) > 1.0 - 1e-8 &&
                       System.Math.Abs(Radius - other.Radius) <= distTol &&
                       System.Math.Abs(Secondary - other.Secondary) <= distTol;
            default:
                return false;
        }
    }
}

/// <summary>
/// Newton-Raphson and Levenberg-Marquardt solvers for lifting polyhedral
/// corners and edges onto exact analytic surface intersections.
/// </summary>
public static class AnalyticSolvers
{
    public static bool TrySolve3x3(
        double a00, double a01, double a02,
        double a10, double a11, double a12,
        double a20, double a21, double a22,
        double b0, double b1, double b2,
        out Vec3 x)
    {
        Span<double> m = stackalloc double[9]
        {
            a00, a01, a02,
            a10, a11, a12,
            a20, a21, a22
        };
        Span<double> b = stackalloc double[3] { b0, b1, b2 };

        for (int col = 0; col < 3; col++)
        {
            int pivot = col;
            double maxAbs = System.Math.Abs(m[(col * 3) + col]);
            for (int row = col + 1; row < 3; row++)
            {
                double v = System.Math.Abs(m[(row * 3) + col]);
                if (v > maxAbs)
                {
                    maxAbs = v;
                    pivot = row;
                }
            }

            if (!double.IsFinite(maxAbs) || maxAbs < 1e-12)
            {
                x = Vec3.Zero;
                return false;
            }

            if (pivot != col)
            {
                for (int k = 0; k < 3; k++)
                {
                    (m[(col * 3) + k], m[(pivot * 3) + k]) = (m[(pivot * 3) + k], m[(col * 3) + k]);
                }

                (b[col], b[pivot]) = (b[pivot], b[col]);
            }

            double diag = m[(col * 3) + col];
            for (int row = col + 1; row < 3; row++)
            {
                double factor = m[(row * 3) + col] / diag;
                m[(row * 3) + col] = 0.0;
                for (int k = col + 1; k < 3; k++)
                {
                    m[(row * 3) + k] -= factor * m[(col * 3) + k];
                }

                b[row] -= factor * b[col];
            }
        }

        Span<double> sol = stackalloc double[3];
        for (int row = 2; row >= 0; row--)
        {
            double sum = b[row];
            for (int k = row + 1; k < 3; k++)
            {
                sum -= m[(row * 3) + k] * sol[k];
            }

            sol[row] = sum / m[(row * 3) + row];
            if (!double.IsFinite(sol[row]))
            {
                x = Vec3.Zero;
                return false;
            }
        }

        x = new Vec3(sol[0], sol[1], sol[2]);
        return true;
    }

    public static Vec3? Snap3Surfaces(
        AnalyticSurface s0,
        AnalyticSurface s1,
        AnalyticSurface s2,
        Vec3 seed,
        double maxDisp)
    {
        Vec3 p = seed;
        for (int iter = 0; iter < 10; iter++)
        {
            double f0 = s0.SignedDistance(p);
            double f1 = s1.SignedDistance(p);
            double f2 = s2.SignedDistance(p);
            double err = System.Math.Max(System.Math.Abs(f0), System.Math.Max(System.Math.Abs(f1), System.Math.Abs(f2)));
            if (err < 1e-12)
            {
                return (p - seed).Length <= maxDisp ? p : null;
            }

            Vec3 g0 = s0.UnitNormal(p);
            Vec3 g1 = s1.UnitNormal(p);
            Vec3 g2 = s2.UnitNormal(p);
            if (System.Math.Abs(g0.Dot(g1.Cross(g2))) < 1e-6)
            {
                return null;
            }

            if (!TrySolve3x3(
                    g0.X, g0.Y, g0.Z,
                    g1.X, g1.Y, g1.Z,
                    g2.X, g2.Y, g2.Z,
                    -f0, -f1, -f2,
                    out Vec3 dp))
            {
                return null;
            }

            double dpLen = dp.Length;
            if (!double.IsFinite(dpLen) || dpLen > maxDisp * 4.0)
            {
                return null;
            }

            p += dp;
            if ((p - seed).Length > maxDisp * 2.0)
            {
                return null;
            }

            if (dpLen < 1e-13)
            {
                break;
            }
        }

        double finalErr = System.Math.Max(
            System.Math.Abs(s0.SignedDistance(p)),
            System.Math.Max(System.Math.Abs(s1.SignedDistance(p)), System.Math.Abs(s2.SignedDistance(p))));
        return finalErr < 1e-10 && (p - seed).Length <= maxDisp ? p : null;
    }

    public static Vec3 Project2Surfaces(
        AnalyticSurface sa,
        AnalyticSurface sb,
        Vec3 seed,
        double maxDisp)
    {
        Vec3 p = seed;
        for (int iter = 0; iter < 12; iter++)
        {
            double fa = sa.SignedDistance(p);
            double fb = sb.SignedDistance(p);
            double err = System.Math.Max(System.Math.Abs(fa), System.Math.Abs(fb));
            if (err < 1e-12)
            {
                break;
            }

            Vec3 ga = sa.UnitNormal(p);
            Vec3 gb = sb.UnitNormal(p);
            double a00 = ga.Dot(ga);
            double a01 = ga.Dot(gb);
            double a11 = gb.Dot(gb);
            double crossSq = ga.Cross(gb).LengthSquared;
            double lambda = crossSq < 1e-6 ? 1e-5 : 0.0;
            double m00 = a00 + lambda;
            double m11 = a11 + lambda;
            double det = (m00 * m11) - (a01 * a01);
            if (!double.IsFinite(det) || System.Math.Abs(det) < 1e-18)
            {
                break;
            }

            double invDet = 1.0 / det;
            double y0 = ((m11 * -fa) - (a01 * -fb)) * invDet;
            double y1 = ((-a01 * -fa) + (m00 * -fb)) * invDet;
            Vec3 dp = (ga * y0) + (gb * y1);
            double dpLen = dp.Length;
            if (!double.IsFinite(dpLen))
            {
                break;
            }

            if (dpLen > maxDisp)
            {
                dp *= maxDisp / dpLen;
            }

            Vec3 cand = p + dp;
            if ((cand - seed).Length > maxDisp * 1.5)
            {
                break;
            }

            double candErr = System.Math.Max(System.Math.Abs(sa.SignedDistance(cand)), System.Math.Abs(sb.SignedDistance(cand)));
            if (candErr <= err + 1e-13)
            {
                p = cand;
                if (dpLen < 1e-13)
                {
                    break;
                }
            }
            else
            {
                Vec3 half = p + (dp * 0.5);
                double halfErr = System.Math.Max(System.Math.Abs(sa.SignedDistance(half)), System.Math.Abs(sb.SignedDistance(half)));
                if (halfErr < err)
                {
                    p = half;
                }
                else
                {
                    break;
                }
            }
        }

        return p;
    }

    public static Vec3 IntersectionTangent(
        AnalyticSurface sa,
        AnalyticSurface sb,
        Vec3 p,
        Vec3 chordHint)
    {
        Vec3 hint = chordHint.LengthSquared > 1e-24 ? chordHint.Normalized() : Vec3.UnitX;
        Vec3 t = sa.UnitNormal(p).Cross(sb.UnitNormal(p));
        double tl = t.Length;
        if (tl > 1e-4)
        {
            Vec3 dir = t / tl;
            return dir.Dot(hint) >= 0.0 ? dir : -dir;
        }

        return hint;
    }
}
