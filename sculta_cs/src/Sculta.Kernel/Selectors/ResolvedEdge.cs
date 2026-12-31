using System;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Selectors;

/// <summary>
/// Canonical undirected mesh edge (VertexA &lt; VertexB) with incident face
/// metadata. Boundary edges have <see cref="FaceB"/> = -1.
/// </summary>
public readonly record struct ResolvedEdge(
    int VertexA,
    int VertexB,
    int FaceA,
    int FaceB,
    double DihedralDegrees) : IComparable<ResolvedEdge>
{
    public bool IsBoundary => FaceB < 0;

    public ulong Key => EdgeKey.Undirected(VertexA, VertexB);

    public int CompareTo(ResolvedEdge other) => Key.CompareTo(other.Key);

    public static bool operator <(ResolvedEdge left, ResolvedEdge right) => left.Key < right.Key;
    public static bool operator <=(ResolvedEdge left, ResolvedEdge right) => left.Key <= right.Key;
    public static bool operator >(ResolvedEdge left, ResolvedEdge right) => left.Key > right.Key;
    public static bool operator >=(ResolvedEdge left, ResolvedEdge right) => left.Key >= right.Key;
}
