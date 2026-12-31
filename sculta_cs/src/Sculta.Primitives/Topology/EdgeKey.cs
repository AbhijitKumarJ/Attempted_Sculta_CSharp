using System.Runtime.CompilerServices;

namespace Sculta.Primitives.Topology;

/// <summary>
/// Bit-packed edge keys supporting zero-dictionary, sort-based manifoldness and
/// opposite-winding verification.
/// <para>
/// Undirected layout: <c>[lo: 32 bits][hi: 32 bits]</c>.<br/>
/// Directed layout: <c>[lo: 33 bits][hi: 32 bits][dir: 1 bit]</c>, so opposite
/// half-edges satisfy <c>(a ^ b) == 1</c>.
/// </para>
/// </summary>
public static class EdgeKey
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Undirected(int a, int b)
    {
        uint u = (uint)a;
        uint v = (uint)b;
        return u < v
            ? ((ulong)u << 32) | v
            : ((ulong)v << 32) | u;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong DirectedPacked(int from, int to)
    {
        uint u = (uint)from;
        uint v = (uint)to;
        return u < v
            ? ((ulong)u << 33) | ((ulong)v << 1)
            : ((ulong)v << 33) | ((ulong)u << 1) | 1UL;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong UndirectedBase(ulong directedPacked) => directedPacked >> 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreOppositeHalfEdges(ulong packedA, ulong packedB) => (packedA ^ packedB) == 1UL;
}

/// <summary>
/// Stack-allocated 8-element buffer mirroring Rust's <c>SmallVec&lt;[T; 8]&gt;</c>
/// for zero-GC convex polygon clipping inside CSG boolean loops.
/// </summary>
[System.Runtime.CompilerServices.InlineArray(8)]
public struct InlineBuffer8<T>
{
    private T _element0;
}
