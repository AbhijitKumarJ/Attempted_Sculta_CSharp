using System;
using System.Collections.Immutable;
using Sculta.Primitives.Units;

namespace Sculta.Application.State;

/// <summary>
/// Complete versioned scene state in persistent sorted dictionaries. Every
/// mutation produces a new snapshot that shares untouched nodes with the old one.
/// </summary>
public sealed record SceneSnapshot(
    ImmutableSortedDictionary<string, CachedPart> Parts,
    ImmutableSortedDictionary<string, string> PartGroups,
    ImmutableSortedDictionary<string, ImmutableArray<SceneInstance>> Instances,
    ImmutableSortedDictionary<string, double> Scalars,
    string? LastModified,
    uint OpCounter,
    LengthUnit Unit,
    bool BooleanApproximate = false)
{
    public static SceneSnapshot Empty { get; } = new(
        Parts: ImmutableSortedDictionary.Create<string, CachedPart>(StringComparer.Ordinal),
        PartGroups: ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal),
        Instances: ImmutableSortedDictionary.Create<string, ImmutableArray<SceneInstance>>(StringComparer.Ordinal),
        Scalars: ImmutableSortedDictionary.Create<string, double>(StringComparer.Ordinal),
        LastModified: null,
        OpCounter: 0,
        Unit: LengthUnit.Meter);
}
