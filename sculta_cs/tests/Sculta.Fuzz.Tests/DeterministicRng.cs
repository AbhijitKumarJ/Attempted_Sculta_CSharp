using System;
using Sculta.Primitives.Math;

namespace Sculta.Fuzz.Tests;

internal struct XorShift64Star
{
    private ulong _state;

    public XorShift64Star(ulong seed)
    {
        ulong mixed = seed ^ 0x9E37_79B9_7F4A_7C15UL;
        _state = mixed == 0 ? 0xDEAD_BEEF_CAFE_BABEUL : mixed;
    }

    public ulong NextUInt64()
    {
        ulong x = _state;
        x ^= x >> 12;
        x ^= x << 25;
        x ^= x >> 27;
        _state = x;
        return unchecked(x * 0x2545_F491_4F6C_DD1DUL);
    }

    public int NextInt(int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            return minInclusive;
        }

        ulong span = (ulong)(maxExclusive - minInclusive);
        return minInclusive + (int)(NextUInt64() % span);
    }

    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    public double NextDouble(double minInclusive, double maxInclusive) =>
        minInclusive + ((maxInclusive - minInclusive) * NextDouble());

    public bool NextBool(double trueProbability = 0.5) => NextDouble() < trueProbability;

    public T Pick<T>(ReadOnlySpan<T> items) => items[NextInt(0, items.Length)];

    public Vec3 NextVec3(double min, double max) =>
        new(NextDouble(min, max), NextDouble(min, max), NextDouble(min, max));

    /// <summary>
    /// Samples extreme, boundary, near-zero, and degenerate scalars for soak-chain testing.
    /// </summary>
    public double NextExtremeScalar() => NextInt(0, 14) switch
    {
        0 => 0.0,
        1 => -0.0,
        2 => 1e-9,
        3 => -1e-6,
        4 => 1e-4,
        5 => 1e-3,
        6 => 1e4,
        7 => -500.0,
        8 => double.NaN,
        9 => double.PositiveInfinity,
        10 => double.NegativeInfinity,
        11 => 0.0005,
        12 => 2.5,
        _ => NextDouble(0.05, 5.0),
    };
}
