using System;
using System.Threading;
using Sculta.Application.Observations;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Xunit;

namespace Sculta.Application.Tests;

public sealed class FeatureQueryTests
{
    [Fact]
    public void Features_Are_Lazy_And_Shared_Across_Snapshots()
    {
        int calls = 0;
        var kernel = new KernelServices(features: new CountingExtractor(() => calls++));
        var scene = new ModelingScene(kernel: kernel);
        const string script = "p = box(4, 2, 0.4) | cut(cyl(0.5, 1, segs=24))";
        ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);

        Assert.Equal(0, calls);
        Assert.True(scene.TryGetPartFeatures("p", out MeshFeatures? first));
        Assert.NotNull(first);
        Assert.True(scene.TryGetPartFeatures("p", out MeshFeatures? second));
        Assert.Same(first, second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Features_Query_Appends_Summary_Note()
    {
        var scene = new ModelingScene();
        const string script = "p = box(4, 2, 0.4) | cut(cyl(0.5, 1, segs=24))\nfeatures(p)";
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);

        Assert.True(obs.Ok, obs.Text);
        Assert.Contains("features(p):", obs.Text, StringComparison.Ordinal);
        Assert.Contains("planes(", obs.Text, StringComparison.Ordinal);
    }

    private sealed class CountingExtractor(Action onExtract) : Sculta.Kernel.Features.IMeshFeatureExtractor
    {
        public MeshFeatures Extract(Sculta.Primitives.Topology.PolyMesh mesh)
        {
            onExtract();
            return new Sculta.Kernel.Features.MeshFeatureExtractor().Extract(mesh);
        }
    }
}
