using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Sculta.Kernel;

/// <summary>
/// Unseeded, deterministic multiplicative hash helpers for kernel-internal keys
/// (vertex indices, edge keys, grid cells). Never use for untrusted text keys.
/// </summary>
internal static class FastHash
{
    private const ulong Multiplier = 0x9E37_79B9_7F4A_7C15UL;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Absorb(ulong state, ulong word) =>
        unchecked((BitOperations.RotateLeft(state, 26) ^ word) * Multiplier);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Finish(ulong state)
    {
        ulong folded = unchecked((state ^ (state >> 32)) * Multiplier);
        return folded ^ (folded >> 29);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int HashPair(int a, int b)
    {
        ulong s = Absorb(0UL, (uint)a);
        s = Absorb(s, (uint)b);
        return (int)Finish(s);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int HashTriple(long a, long b, long c)
    {
        ulong s = Absorb(0UL, unchecked((ulong)a));
        s = Absorb(s, unchecked((ulong)b));
        s = Absorb(s, unchecked((ulong)c));
        return (int)Finish(s);
    }
}

internal sealed class IntPairComparer : IEqualityComparer<(int A, int B)>
{
    public static readonly IntPairComparer Instance = new();

    public bool Equals((int A, int B) x, (int A, int B) y) => x.A == y.A && x.B == y.B;

    public int GetHashCode((int A, int B) obj) => FastHash.HashPair(obj.A, obj.B);
}

internal sealed class LongTripleComparer : IEqualityComparer<(long A, long B, long C)>
{
    public static readonly LongTripleComparer Instance = new();

    public bool Equals((long A, long B, long C) x, (long A, long B, long C) y) =>
        x.A == y.A && x.B == y.B && x.C == y.C;

    public int GetHashCode((long A, long B, long C) obj) =>
        FastHash.HashTriple(obj.A, obj.B, obj.C);
}
