using System;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Exporters;

public readonly record struct TrsTransform(
    Vec3 Translation,
    double Qx,
    double Qy,
    double Qz,
    double Qw,
    Vec3 Scale)
{
    public static TrsTransform Identity => new(Vec3.Zero, 0.0, 0.0, 0.0, 1.0, new Vec3(1.0, 1.0, 1.0));

    public bool IsIdentityTranslation =>
        Math.Abs(Translation.X) <= 1e-9 &&
        Math.Abs(Translation.Y) <= 1e-9 &&
        Math.Abs(Translation.Z) <= 1e-9;

    public bool IsIdentityRotation =>
        Math.Abs(Qx) <= 1e-9 &&
        Math.Abs(Qy) <= 1e-9 &&
        Math.Abs(Qz) <= 1e-9 &&
        Math.Abs(Math.Abs(Qw) - 1.0) <= 1e-9;

    public bool IsIdentityScale =>
        Math.Abs(Scale.X - 1.0) <= 1e-9 &&
        Math.Abs(Scale.Y - 1.0) <= 1e-9 &&
        Math.Abs(Scale.Z - 1.0) <= 1e-9;

    public bool HasNonUniformScale =>
        Math.Abs(Scale.X - Scale.Y) > 1e-5 ||
        Math.Abs(Scale.Y - Scale.Z) > 1e-5 ||
        Math.Abs(Scale.X - Scale.Z) > 1e-5;

    /// <summary>
    /// Converts a Z-up model-unit TRS into glTF Y-up metres using C(x, y, z) = (x, z, -y).
    /// Because det(C) = +1, conjugation maps:
    ///   t' = scale * (tx, tz, -ty), q' = (qx, qz, -qy, qw), s' = (sx, sz, sy).
    /// </summary>
    public TrsTransform ToGltfSpace(bool yup, double metersPerUnit)
    {
        if (!yup)
        {
            return new TrsTransform(
                new Vec3(Translation.X * metersPerUnit, Translation.Y * metersPerUnit, Translation.Z * metersPerUnit),
                Qx, Qy, Qz, Qw,
                Scale);
        }

        return new TrsTransform(
            new Vec3(Translation.X * metersPerUnit, Translation.Z * metersPerUnit, -Translation.Y * metersPerUnit),
            Qx, Qz, -Qy, Qw,
            new Vec3(Scale.X, Scale.Z, Scale.Y));
    }

    public Vec3 Apply(Vec3 p)
    {
        // Scale in prototype local frame
        double sx = p.X * Scale.X;
        double sy = p.Y * Scale.Y;
        double sz = p.Z * Scale.Z;

        // Rotate by unit quaternion q = (Qx, Qy, Qz, Qw): v' = v + 2 * qv x (qv x v + qw * v)
        double tx = 2.0 * (Qy * sz - Qz * sy);
        double ty = 2.0 * (Qz * sx - Qx * sz);
        double tz = 2.0 * (Qx * sy - Qy * sx);

        double rx = sx + Qw * tx + (Qy * tz - Qz * ty);
        double ry = sy + Qw * ty + (Qz * tx - Qx * tz);
        double rz = sz + Qw * tz + (Qx * ty - Qy * tx);

        return new Vec3(rx + Translation.X, ry + Translation.Y, rz + Translation.Z);
    }

    public static TrsTransform Compose(in TrsTransform outer, in TrsTransform inner)
    {
        // Exact composition when outer is uniform or identity; used for explicit inst() transforms.
        Vec3 t = outer.Apply(inner.Translation);
        Vec3 s = new(outer.Scale.X * inner.Scale.X, outer.Scale.Y * inner.Scale.Y, outer.Scale.Z * inner.Scale.Z);

        double qw = outer.Qw * inner.Qw - outer.Qx * inner.Qx - outer.Qy * inner.Qy - outer.Qz * inner.Qz;
        double qx = outer.Qw * inner.Qx + outer.Qx * inner.Qw + outer.Qy * inner.Qz - outer.Qz * inner.Qy;
        double qy = outer.Qw * inner.Qy - outer.Qx * inner.Qz + outer.Qy * inner.Qw + outer.Qz * inner.Qx;
        double qz = outer.Qw * inner.Qz + outer.Qx * inner.Qy - outer.Qy * inner.Qx + outer.Qz * inner.Qw;

        double len = Math.Sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
        if (len > 1e-15)
        {
            double inv = 1.0 / len;
            qx *= inv;
            qy *= inv;
            qz *= inv;
            qw *= inv;
        }
        else
        {
            qx = 0.0;
            qy = 0.0;
            qz = 0.0;
            qw = 1.0;
        }

        return new TrsTransform(t, qx, qy, qz, qw, s);
    }
}

public sealed record SceneExportNode(
    string Name,
    PolyMesh Mesh,
    string? GroupPath = null,
    TrsTransform? ExplicitTransform = null);

public sealed record GlbSceneOptions(
    bool Yup = true,
    bool AllowGpuInstancing = true,
    bool PreserveNodeNames = false,
    bool Deduplicate = true,
    bool BooleanApproximate = false)
{
    public static GlbSceneOptions Default { get; } = new();
}

