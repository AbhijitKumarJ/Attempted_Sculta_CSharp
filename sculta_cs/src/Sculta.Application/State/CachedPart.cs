using System;
using System.Threading;
using Sculta.Kernel.Features;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;

namespace Sculta.Application.State;

public enum PartOverlapVerdict : byte
{
    Clean = 0,
    Overlapping = 1,
    BudgetExceeded = 2,
}

/// <summary>
/// Immutable mesh plus its invariant report and two lazily evaluated, thread-safe
/// overlap cells. Snapshots share the same <see cref="CachedPart"/> reference, so
/// restoring a checkpoint restores warm caches in O(1).
/// </summary>
public sealed class CachedPart
{
    private readonly Lazy<PartOverlapVerdict> _multiShellOverlap;
    private readonly Lazy<PartOverlapVerdict> _selfIntersection;
    private readonly Lazy<MeshFeatures> _features;

    public CachedPart(
        PolyMesh mesh,
        MeshInvariants invariants,
        Func<PolyMesh, PartOverlapVerdict>? overlapEvaluator = null,
        Func<PolyMesh, PartOverlapVerdict>? selfIxEvaluator = null,
        IMeshFeatureExtractor? featureExtractor = null)
    {
        Mesh = mesh ?? throw new ArgumentNullException(nameof(mesh));
        Invariants = invariants ?? throw new ArgumentNullException(nameof(invariants));

        _multiShellOverlap = new Lazy<PartOverlapVerdict>(
            () => overlapEvaluator is not null ? overlapEvaluator(Mesh) : PartOverlapVerdict.Clean,
            LazyThreadSafetyMode.ExecutionAndPublication);

        _selfIntersection = new Lazy<PartOverlapVerdict>(
            () => selfIxEvaluator is not null ? selfIxEvaluator(Mesh) : PartOverlapVerdict.Clean,
            LazyThreadSafetyMode.ExecutionAndPublication);

        IMeshFeatureExtractor extractor = featureExtractor ?? new MeshFeatureExtractor();
        _features = new Lazy<MeshFeatures>(
            () => extractor.Extract(Mesh),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public PolyMesh Mesh { get; }

    public MeshInvariants Invariants { get; }

    public PartOverlapVerdict GetMultiShellOverlap() => _multiShellOverlap.Value;

    public PartOverlapVerdict GetSelfIntersection() => _selfIntersection.Value;

    public bool IsOverlapCached => _multiShellOverlap.IsValueCreated;

    public bool IsSelfIntersectionCached => _selfIntersection.IsValueCreated;

    /// <summary>Lazily compiled CAD facts; pointer-identical across snapshots.</summary>
    public MeshFeatures Features => _features.Value;

    public bool IsFeaturesCached => _features.IsValueCreated;
}
