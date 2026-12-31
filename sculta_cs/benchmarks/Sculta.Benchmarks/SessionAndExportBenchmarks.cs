using System;
using BenchmarkDotNet.Attributes;
using Sculta.Application;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.IO.Exporters;
using Sculta.Language;
using Sculta.Primitives.Topology;

namespace Sculta.Benchmarks;

[MemoryDiagnoser]
[RankColumn]
public class SessionAndExportBenchmarks
{
    private const string EditScript = "guard_rail = guard_rail | move(0, 0, 0.05)";

    private KernelServices _kernel = null!;
    private ModelingScene _assemblyScene = null!;
    private PolyMesh _flangeMesh = null!;

    [GlobalSetup]
    public void Setup()
    {
        _kernel = KernelServices.CreateDefault();
        _assemblyScene = new ModelingScene(new ExecutionPolicy { StrictManifold = true }, _kernel);
        Observation obs = ScriptEvaluator.Evaluate(
            _assemblyScene,
            BenchmarkCatalog.TenPartAssemblySessionScript,
            Dialect.Pipe,
            strictOverride: true);

        if (!obs.Ok)
        {
            throw new InvalidOperationException(obs.Text);
        }

        var single = new ModelingScene(new ExecutionPolicy { StrictManifold = true }, _kernel);
        Observation flangeObs = ScriptEvaluator.Evaluate(
            single,
            BenchmarkCatalog.PerfBenchSuite[1].Script,
            Dialect.Pipe,
            strictOverride: true);
        if (!flangeObs.Ok || !single.TryGetPart("flange", out PolyMesh? flange) || flange is null)
        {
            throw new InvalidOperationException(flangeObs.Text);
        }

        _flangeMesh = flange;
    }

    [Benchmark(Description = "Render: 512x512 4-View Studio PNG (SSAO + Deflate)")]
    public int RenderQuadStudioPng() =>
        _assemblyScene.RenderPngBytes(size: 512, view: "quad", scene: true).Length;

    [Benchmark(Description = "Render: 1200x900 Dimensioned SVG Blueprint")]
    public int DraftSvgBlueprint() =>
        _assemblyScene.RenderBlueprintSvg(scene: true).Length;

    [Benchmark(Description = "Export: Multi-Part glTF 2.0 (.glb)")]
    public int ExportSceneGlb() =>
        _assemblyScene.ExportSceneBytes("glb").Length;

    [Benchmark(Description = "Export: Faceted AP214 (.step)")]
    public int ExportFlangeStep() =>
        StepExporter.ExportBytes(_flangeMesh, _assemblyScene.Unit).Length;

    [Benchmark(Description = "Export: Core 3MF (.3mf)")]
    public int ExportFlangeThreeMf() =>
        ThreeMfExporter.ExportBytes(_flangeMesh, _assemblyScene.Unit).Length;

    [Benchmark(Description = "Lint: Layer A Craftsmanship + BVH Contact Graph")]
    public int LayerACraftsmanshipLint() =>
        _assemblyScene.Lint().Contacts.Length;

    [Benchmark(Description = "Session: 10-Part Build + Incremental Edit + GLB")]
    public int FullTenPartSessionBuildAndExport()
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true }, _kernel);
        Observation build = ScriptEvaluator.Evaluate(
            scene,
            BenchmarkCatalog.TenPartAssemblySessionScript,
            Dialect.Pipe,
            strictOverride: true);
        if (!build.Ok)
        {
            throw new InvalidOperationException(build.Text);
        }

        Observation edit = ScriptEvaluator.Evaluate(
            scene,
            EditScript,
            Dialect.Pipe,
            strictOverride: true);
        if (!edit.Ok)
        {
            throw new InvalidOperationException(edit.Text);
        }

        return scene.ExportSceneBytes("glb").Length;
    }
}
