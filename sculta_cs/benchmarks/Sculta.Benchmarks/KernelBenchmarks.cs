using System;
using BenchmarkDotNet.Attributes;
using Sculta.Application;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;

namespace Sculta.Benchmarks;

[MemoryDiagnoser]
[RankColumn]
public class KernelBenchmarks
{
    private KernelServices _kernel = null!;
    private PolyMesh _flangeMesh = null!;
    private PolyMesh _subdivTarget = null!;
    private PolyMesh _remeshTarget = null!;
    private PolyMesh _uvTarget = null!;

    [GlobalSetup]
    public void Setup()
    {
        _kernel = KernelServices.CreateDefault();
        _flangeMesh = EvalMesh(BenchmarkCatalog.PerfBenchSuite[1].Script, "flange");
        _subdivTarget = EvalMesh("m = cyl(0.75, 1.6, segs=16) | shell(0.08)", "m");
        _remeshTarget = EvalMesh(
            "b = box(2.0, 1.2, 0.4) | union(box(0.4, 1.2, 1.4) | move(-0.8, 0, 0.5))",
            "b");
        _uvTarget = EvalMesh(
            "p = box(2.4, 1.8, 1.2) | bevel(vertical, 0.18, segs=2) | cut(cyl(0.4, 3.0, segs=24))",
            "p");
    }

    [Benchmark(Description = "CSG: 5-Hole Flange (Sequential)")]
    public MeshInvariants CsgFlangeSequential() =>
        EvalInvariants(_kernel, BenchmarkCatalog.PerfBenchSuite[0].Script, "flange");

    [Benchmark(Description = "CSG: 5-Hole Flange (Batch at=[...])")]
    public MeshInvariants CsgFlangeBatch() =>
        EvalInvariants(_kernel, BenchmarkCatalog.PerfBenchSuite[1].Script, "flange");

    [Benchmark(Description = "CSG: Pipe Tee (Union + Dual Bore Cut)")]
    public MeshInvariants CsgPipeTee() =>
        EvalInvariants(_kernel, BenchmarkCatalog.PerfBenchSuite[2].Script, "tee");

    [Benchmark(Description = "Ops: Bevel + Inset + Extrude + Cut Housing")]
    public MeshInvariants BevelHousing() =>
        EvalInvariants(_kernel, BenchmarkCatalog.PerfBenchSuite[4].Script, "housing");

    [Benchmark(Description = "Ops: Catmull-Clark Subsurf(2)")]
    public int CatmullClarkSubsurf2() =>
        _kernel.Operations.SubdivideCatmullClark(_subdivTarget, levels: 2).Faces.Length;

    [Benchmark(Description = "Remesh: Jordan-Curve Surface Nets Voxelizer")]
    public int SurfaceNetsRemesh() =>
        _kernel.Remesh.RemeshVoxel(_remeshTarget, voxelSize: 0.11).Faces.Length;

    [Benchmark(Description = "UV: int4 Bandit + CSR Jacobi-PCG LSCM Unwrap")]
    public int LscmUvUnwrap() =>
        _kernel.Uv.UnwrapLscm(_uvTarget).Stats.Charts;

    [Benchmark(Description = "LOD: QEM Decimation (Link Condition)")]
    public int QemDecimateFlange() =>
        _kernel.Uv.Decimate(_flangeMesh, targetRatio: 0.5).Faces.Length;

    [Benchmark(Description = "Invariants: Single-Pass HalfEdge + DSU + Pinch")]
    public MeshInvariants VerifyInvariants() =>
        _kernel.Invariants.Compute(_flangeMesh);

    private static PolyMesh EvalMesh(string script, string part)
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        if (!obs.Ok || !scene.TryGetPart(part, out PolyMesh? mesh) || mesh is null)
        {
            throw new InvalidOperationException(obs.Text);
        }

        return mesh;
    }

    private static MeshInvariants EvalInvariants(KernelServices kernel, string script, string part)
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true }, kernel);
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        if (!obs.Ok ||
            !scene.TryGetPartInvariants(part, out MeshInvariants? inv) ||
            inv is null)
        {
            throw new InvalidOperationException(obs.Text);
        }

        return inv;
    }
}
