using System;

namespace Sculta.Primitives.Topology;

/// <summary>
/// Monotonic face identity that survives operations, so semantic references do
/// not depend on vertex or face indices.
/// </summary>
public readonly record struct LineageId(ulong Value) : IComparable<LineageId>
{
    public static LineageId None => new(0);

    public bool IsAssigned => Value != 0;

    public int CompareTo(LineageId other) => Value.CompareTo(other.Value);

    public static bool operator <(LineageId left, LineageId right) => left.Value < right.Value;
    public static bool operator <=(LineageId left, LineageId right) => left.Value <= right.Value;
    public static bool operator >(LineageId left, LineageId right) => left.Value > right.Value;
    public static bool operator >=(LineageId left, LineageId right) => left.Value >= right.Value;

    public override string ToString() => $"L{Value}";
}
