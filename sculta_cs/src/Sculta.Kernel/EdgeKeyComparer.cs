using System.Collections.Generic;

namespace Sculta.Kernel;

/// <summary>
/// Equality comparer for bit-packed edge keys produced by
/// <c>EdgeKey.Undirected</c> and <c>EdgeKey.DirectedPacked</c>.
/// <para>
/// The default <see cref="ulong"/> hash is the XOR of the packed vertex halves.
/// Grid-like vertex numbering (remeshed or subdivided meshes) makes that hash
/// collapse onto a small range of buckets, turning hash lookups quadratic.
/// SplitMix64 finalization distributes the high vertex bits into the bucket
/// index while equality stays exact.
/// </para>
/// </summary>
internal sealed class EdgeKeyComparer : IEqualityComparer<ulong>
{
    public static EdgeKeyComparer Instance { get; } = new();

    private EdgeKeyComparer()
    {
    }

    public bool Equals(ulong x, ulong y) => x == y;

    public int GetHashCode(ulong key)
    {
        ulong z = key + 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (int)z;
    }
}
