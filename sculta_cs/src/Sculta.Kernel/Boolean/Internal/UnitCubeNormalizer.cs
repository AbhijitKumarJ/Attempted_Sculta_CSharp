using Sculta.Primitives.Math;

namespace Sculta.Kernel.Boolean.Internal;

/// <summary>
/// Maps the combined operand AABB uniformly into <c>[-1, 1]^3</c> so split and
/// weld tolerances behave identically at any user modeling scale.
/// </summary>
internal readonly record struct UnitCubeNormalizer(Vec3 Center, double Scale)
{
    public static UnitCubeNormalizer FromBounds(Aabb combinedBounds)
    {
        if (!combinedBounds.IsValid)
        {
            return new UnitCubeNormalizer(Vec3.Zero, 1.0);
        }

        Vec3 size = combinedBounds.Size;
        double maxExtent = System.Math.Max(size.X, System.Math.Max(size.Y, size.Z));
        double scale = maxExtent > 1e-12 ? 2.0 / maxExtent : 1.0;
        return new UnitCubeNormalizer(combinedBounds.Center, scale);
    }

    public Vec3 ToUnit(Vec3 world) => (world - Center) * Scale;

    public Vec3 ToWorld(Vec3 unit) => (unit / Scale) + Center;
}
