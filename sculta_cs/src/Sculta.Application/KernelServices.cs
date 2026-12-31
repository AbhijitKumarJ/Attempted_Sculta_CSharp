using System;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Curves;
using Sculta.Kernel.Deform;
using Sculta.Kernel.Features;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Operations;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Remesh;
using Sculta.Kernel.Selectors;
using Sculta.Kernel.Spatial;
using Sculta.Kernel.Uv;

namespace Sculta.Application;

/// <summary>
/// Composition root for the stateless kernel services consumed by the
/// application and language layers. Injecting this bundle keeps
/// <see cref="Sessions.ModelingScene"/> cheap to construct and easy to test.
/// </summary>
public sealed class KernelServices
{
    public KernelServices(
        IPrimitiveFactory? primitives = null,
        IInvariantVerifier? invariants = null,
        ISpatialQueryService? spatial = null,
        IBooleanEngine? boolean = null,
        ICraftsmanshipLinter? linter = null,
        ISelectorResolver? selectors = null,
        IMeshOperationService? operations = null,
        ICurveService? curves = null,
        IMeshDeformationService? deform = null,
        IRemeshService? remesh = null,
        IUvAndDecimationService? uv = null,
        IMeshFeatureExtractor? features = null)
    {
        Primitives = primitives ?? new PrimitiveFactory();
        Invariants = invariants ?? new MeshInvariantsVerifier();
        Spatial = spatial ?? new SpatialQueryService();
        Boolean = boolean ?? new CsgBooleanEngine(Invariants);
        Linter = linter ?? new CraftsmanshipLinter(Spatial);
        Selectors = selectors ?? new SelectorResolver();
        Operations = operations ?? new MeshOperationService(Selectors, Boolean);
        Curves = curves ?? new CurveService();
        Deform = deform ?? new MeshDeformationService();
        Remesh = remesh ?? new RemeshService();
        Uv = uv ?? new UvAndDecimationService();
        Features = features ?? new MeshFeatureExtractor();
    }

    public IPrimitiveFactory Primitives { get; }

    public IInvariantVerifier Invariants { get; }

    public ISpatialQueryService Spatial { get; }

    public IBooleanEngine Boolean { get; }

    public ICraftsmanshipLinter Linter { get; }

    public ISelectorResolver Selectors { get; }

    public IMeshOperationService Operations { get; }

    public ICurveService Curves { get; }

    public IMeshDeformationService Deform { get; }

    public IRemeshService Remesh { get; }

    public IUvAndDecimationService Uv { get; }

    public IMeshFeatureExtractor Features { get; }

    public static KernelServices CreateDefault() => new();
}
