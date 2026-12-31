using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Primitives.Diagnostics;
using Xunit;

namespace Sculta.Language.Tests;

public sealed class Sculta060LanguageTests
{
    [Fact]
    public void GbnfAndNewSpecTopics_AreExposed()
    {
        string gbnf = SpecCatalog.SpecPipeGbnf;
        Assert.Contains("if", gbnf);
        Assert.Contains("or-expr", gbnf);
        Assert.Contains("imprint", gbnf);

        Assert.Contains("fillet2d", SpecCatalog.GetTopic("patterns"));
        Assert.Contains("cbore_hole", SpecCatalog.GetTopic("stdlib"));
        Assert.Contains("200,000", SpecCatalog.GetTopic("limits"));
        Assert.Contains("smooth_add", SpecCatalog.GetTopic("deform"));
        Assert.Contains("rect2d", SpecCatalog.GetTopic("curves"));
        Assert.Contains("repair(", SpecCatalog.GetTopic("remesh"));
        Assert.Contains("swing_clear", SpecCatalog.GetTopic("scene"));
    }

    [Fact]
    public void ConditionalsLogicComparisonsIndexingAndFilteredComprehensions_Work()
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        string script = """
            units("mm")
            use_tall = 1
            h = 30 if (use_tall == 1 and not (2 > 5)) else 10
            pts = [(i * 10, j * 10) for i in range(3) for j in range(3) if (i + j) % 2 == 0]
            first_x = pts[0][0]
            part = box(20, 20, h, z0=0)
            assert size_z(part) == 30, "expected height 30"
            assert grounded(part, z=0), "part must sit on floor"
            assert first_x == 0
            """;
        var obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);
        Assert.True(scene.TryGetPartInvariants("part", out MeshInvariants? inv) && inv is not null);
        Assert.True(inv.PassesStrictGate);
        Assert.Equal(30.0, inv.Size[2], 6);
    }

    [Fact]
    public void AssertFailure_RollsBackTransactionCleanly()
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        var okObs = ScriptEvaluator.Evaluate(scene, "a = box(10, 10, 10, z0=0)", Dialect.Pipe);
        Assert.True(okObs.Ok);

        var ex = Assert.Throws<Sculta.Application.Sessions.SceneException>(() =>
            ScriptEvaluator.Evaluate(
                scene,
                "b = box(10, 10, 10, z0=50)\nassert grounded(b, z=0), \"b is floating\"",
                Dialect.Pipe,
                strictOverride: true));
        Assert.True(ScriptEvaluator.IsInvariantViolation(ex));
        Assert.Contains("b is floating", ex.Message);
        Assert.Single(scene.PartNames);
    }

    [Fact]
    public void Sketch2DPipe_SmoothBoolean_Shear_And_Repair_WorkEndToEnd()
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        string script = """
            units("mm")
            plate = rect2d(40, 24)
              | fillet2d(4, segs=4)
              | cut2d(slot2d(18, 6))
              | extrude2d(0, 6)
            slanted = box(10, 10, 20, z0=0) | deform("shear", axis=z, factor=0.3)
            healed = box(10, 10, 10, z0=0) | repair()
            blended = box(2, 2, 2) | smooth_add(cyl(0.6, 3, segs=24), 0.25, voxel_size=0.14)
            assert volume(plate) > 0
            assert volume(slanted) > 0
            assert volume(healed) > 0
            assert volume(blended) > 8
            """;
        var obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);
        Assert.Equal(4, scene.PartNames.Count);
    }
}
