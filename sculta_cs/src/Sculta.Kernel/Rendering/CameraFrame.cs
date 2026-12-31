using System;
using Sculta.Primitives.Math;

namespace Sculta.Kernel.Rendering;

/// <summary>
/// Explicit camera frame in Sculta's right-handed Z-up coordinates. Supply
/// exactly one of <see cref="OrthoHeight"/> (positive) or
/// <see cref="FovYDegrees"/> (strictly inside <c>(0, 180)</c>).
/// Port of <c>sculta-core/src/render/camera.rs</c>.
/// </summary>
public sealed record CameraFrame(
    Vec3 Eye,
    Vec3 Target,
    Vec3 Up,
    int Width,
    int Height,
    double? OrthoHeight = null,
    double? FovYDegrees = null)
{
    public const int MinDimension = 1;
    public const int MaxDimension = 2048;

    public void Validate()
    {
        if (Width < MinDimension || Width > MaxDimension ||
            Height < MinDimension || Height > MaxDimension)
        {
            throw new ArgumentException("camera width and height must each be in 1..=2048");
        }

        if (!Eye.IsFinite || !Target.IsFinite || !Up.IsFinite)
        {
            throw new ArgumentException("eye, target and up must define a finite camera frame");
        }

        Vec3 direction = Target - Eye;
        if (!double.IsFinite(direction.Length) || direction.LengthSquared < 1e-24)
        {
            throw new ArgumentException("eye, target and up must define a finite camera frame");
        }

        Vec3 fwd = direction.Normalized();
        Vec3 right = fwd.Cross(Up.Normalized());
        if (right.LengthSquared < 0.99 * 0.99 && right.Normalized().LengthSquared < 0.99)
        {
            throw new ArgumentException("eye, target and up must define a finite camera frame");
        }

        bool validOrtho = OrthoHeight is double oh &&
                          double.IsFinite(oh) && oh > 0.0 &&
                          FovYDegrees is null;
        bool validPersp = FovYDegrees is double fov &&
                          double.IsFinite(fov) && fov > 0.0 && fov < 180.0 &&
                          OrthoHeight is null;

        if (!validOrtho && !validPersp)
        {
            throw new ArgumentException(
                "supply one positive ortho_height or fov_y_degrees in (0, 180)");
        }
    }
}

/// <summary>Diagnostic studio render mode (upstream <c>RenderMode</c>).</summary>
public enum RenderMode : byte
{
    Shaded = 0,
    Section = 1,
    Wire = 2,
    Scale = 3,
}

/// <summary>Optional preview flags for studio PNG renders.</summary>
public sealed record PreviewOptions(
    bool Transparent = false,
    bool Labels = true,
    bool AlternateIso = false,
    RenderMode Mode = RenderMode.Shaded)
{
    public static PreviewOptions Default { get; } = new();
}
