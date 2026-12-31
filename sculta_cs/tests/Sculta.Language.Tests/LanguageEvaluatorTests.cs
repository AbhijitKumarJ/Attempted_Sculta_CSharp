using System;
using System.Text.RegularExpressions;
using Sculta.Application.Observations;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Language.Pipe;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.Language.Tests;

public sealed class LanguageEvaluatorTests
{
    [Theory]
    [InlineData("p = box(1,2,3)")]
    [InlineData("p = box(2)")]
    [InlineData("p = cyl(1,2,16)")]
    [InlineData("p = cyl(1,2,segs=6,axis=x)")]
    [InlineData("p = cone(1,0.5,2)")]
    [InlineData("p = sphere(1)")]
    [InlineData("p = icosphere(1)")]
    [InlineData("p = icosphere(1, subdiv=3)")]
    [InlineData("p = icosphere(1, level=2) | move(1,2,3)")]
    [InlineData("p = torus(2,0.5)")]
    [InlineData("p = pipe(1,0.8,2)")]
    [InlineData("p = revolve([(0,0),(1,0),(0.5,1),(0,1)], segs=32)")]
    [InlineData("p = tube([(0,0,0),(1,0,0),(1,1,0)], r=0.08)")]
    [InlineData("p = extrude2d([(0,0),(1,0),(1,1),(0,1)], 0, 1)")]
    [InlineData("p = box(1,1,1) | move(1,2,3) | rot(0,0,45) | scale(2,2,2)")]
    [InlineData("p = box(1,1,1) | move((1,2,3))")]
    [InlineData("p = box(1,1,1) | shell(0.1, open_top=true)")]
    [InlineData("p = box(2,2,1) | inset(top, 0.2, depth=-0.2)")]
    [InlineData("p = box(2,2,1) | extrude(top, 0.5)")]
    [InlineData("p = box(1,1,1) | bevel(vertical, 0.1, segs=2)")]
    [InlineData("p = box(1,1,1) | bevel(edges=between(top,sides), w=0.01)")]
    [InlineData("p = box(1,1,1) | tangents()")]
    [InlineData("p = box(1,1,1) | tangents(mode=radial, origin=(0,0,0), axis=(0,0,1))")]
    [InlineData("p = box(1,1,1) | vcolor(color=(0.5,0.5,0.5))")]
    [InlineData("p = box(1,1,1) | bake_color(color=(1,0,0), low=(0,0,-1), high=(0,0,1))")]
    [InlineData("p = box(1,1,1) | pivot(base)")]
    [InlineData("p = box(1,1,1) | pivot((1,2,3))")]
    [InlineData("p = box(1,1,1) | decal_anchor(\"label\", size=(0.5,0.25), at=(0,0,0.5))")]
    [InlineData("p = box(1,1,1) | mirror(x)")]
    [InlineData("p = box(1,1,1) | array(3, (2,0,0))")]
    [InlineData("p = box(1,1,1) | radial(4, r=2)")]
    [InlineData("p = box(1,1,1) | align(z, min, 0)")]
    [InlineData("p = box(2,2,2) | cut(cyl(0.5,3))")]
    [InlineData("p = cut(box(2,2,2), cyl(0.5,3))")]
    [InlineData("p = box(1,1,1) | subsurf(1)")]
    [InlineData("p = box(1,1,1) | mat(\"steel\", color=(0.5,0.5,0.5))")]
    [InlineData("p = text3d(\"AB-12\", height=0.5, depth=0.1)")]
    [InlineData("p = sheet([[(-1,-1,0),(1,-1,0)],[(-1,1,0),(1,1,0)]], t=0.1)")]
    public void Pipe_ValidSpecForms_EvaluateStrictlyWatertight(string script)
    {
        var scene = new ModelingScene();
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);
        Assert.True(obs.Parts["p"].Watertight);
        Assert.Equal(0, obs.Parts["p"].NonManifoldEdges);
    }

    [Theory]
    [InlineData("p = icosphere(1, subdiv=6)", "81920 faces", "exceeds max subdiv 5")]
    [InlineData("p = icosphere(1, subdiv=2.5)", "whole numbers", "subdivision levels")]
    [InlineData("p = icosphere(0)", "positive radius", "icosphere")]
    public void Pipe_Icosphere_Rejects_Invalid_Arguments(string script, string expected1, string expected2)
    {
        var scene = new ModelingScene();
        FormatException ex = Assert.Throws<FormatException>(
            () => ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true));
        Assert.Contains(expected1, ex.Message, StringComparison.Ordinal);
        Assert.Contains(expected2, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Spec_Catalog_Documents_Icosphere()
    {
        Assert.Contains("icosphere(r,subdiv=1)", SpecCatalog.SpecPipe, StringComparison.Ordinal);
    }

    [Fact]
    public void Pipe_WrappedSheet_IsWatertightGenusOneMantle()
    {
        var scene = new ModelingScene();
        const string script = """
        p = sheet([
          [(1,0,0),(0,1,0),(-1,0,0),(0,-1,0)],
          [(1,0,1),(0,1,1),(-1,0,1),(0,-1,1)]
        ], t=0.12, closed=true)
        """;

        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);
        Assert.True(obs.Parts["p"].Watertight);
        Assert.Equal(1, obs.Parts["p"].Genus);
    }

    [Fact]
    public void Pipe_UnknownNamesAndKwargs_EmitSingleLineErrorScent()
    {
        var scene = new ModelingScene();

        Exception ex1 = Assert.Throws<FormatException>(() => ScriptEvaluator.Evaluate(scene, "p = bx(1,1,1)"));
        Assert.Contains("unknown function 'bx'", ex1.Message, StringComparison.Ordinal);
        Assert.Contains("did you mean 'box'", ex1.Message, StringComparison.Ordinal);
        Assert.Contains("accepted:", ex1.Message, StringComparison.Ordinal);

        Exception ex2 = Assert.Throws<FormatException>(() => ScriptEvaluator.Evaluate(scene, "p = box(1,1,1) | bevell(all, 0.1)"));
        Assert.Contains("unknown pipeline op 'bevell'", ex2.Message, StringComparison.Ordinal);
        Assert.Contains("did you mean 'bevel'", ex2.Message, StringComparison.Ordinal);
        Assert.Contains("accepted:", ex2.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', ex2.Message);

        Exception ex3 = Assert.Throws<FormatException>(() => ScriptEvaluator.Evaluate(scene, "p = box(1,1,1, foo=3)"));
        Assert.Contains("box()", ex3.Message, StringComparison.Ordinal);
        Assert.Contains("unknown keyword argument 'foo'", ex3.Message, StringComparison.Ordinal);
        Assert.Contains("valid:", ex3.Message, StringComparison.Ordinal);

        Exception ex4 = Assert.Throws<FormatException>(() => ScriptEvaluator.Evaluate(scene, "p = box(\"a\",1,1)"));
        Assert.Contains("box()", ex4.Message, StringComparison.Ordinal);
        Assert.Contains("expected number", ex4.Message, StringComparison.Ordinal);

        Exception ex5 = Assert.Throws<FormatException>(() => ScriptEvaluator.Evaluate(scene, "p = cyl(1)"));
        Assert.Contains("cyl()", ex5.Message, StringComparison.Ordinal);
        Assert.Contains("missing argument 'h'", ex5.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pipe_MacrosComprehensionsPersistentScalarsLocalsAndSceneGraph_WorkEndToEnd()
    {
        var scene = new ModelingScene();

        // Turn 1: units, persistent scalar, macro, comprehension, _tmp local, multi-line pipe, group & inst
        const string turn1 = """
        units("mm")
        pitch = 20
        def stud(r, h=10) = cyl(r, h, segs=16) | align_z0(0)
        _cutter = cyl(3, 20, segs=16)
        plate = box(60, 40, 6, z0=0)
          | bevel(vertical, 3, segs=2)
          | cut(_cutter, at=[(pitch * (i - 1), 0, 0) for i in range(3)])
          | group("frame/base")
        _pin = stud(2.5)
        inst(_pin, at=[(-20, 12, 6), (20, 12, 6)], group="frame/pins", name="pin")
        """;

        Observation obs1 = ScriptEvaluator.Evaluate(scene, turn1);
        Assert.True(obs1.Ok, obs1.Text);
        Assert.Equal(LengthUnit.Millimeter, scene.Unit);
        Assert.Single(scene.PartNames); // _cutter and _pin stay local
        Assert.Equal("plate", scene.PartNames[0]);
        Assert.Equal(3, obs1.Parts["plate"].Genus); // 3 through-holes
        Assert.Equal("frame/base", scene.GetPartGroup("plate"));
        Assert.Contains("instances: 2", obs1.Text, StringComparison.Ordinal);

        // Turn 2: persistent scalar `pitch` survives across eval calls; del() removes parts cleanly
        Observation obs2 = ScriptEvaluator.Evaluate(scene, "cap = box(pitch, pitch, 4, z0=6)");
        Assert.True(obs2.Ok);
        Assert.InRange(obs2.Parts["cap"].Volume, 20 * 20 * 4 - 1.0, 20 * 20 * 4 + 1.0);

        // Failure mid-script rolls back cleanly (transactional ACID)
        Assert.Throws<FormatException>(() =>
            ScriptEvaluator.Evaluate(scene, "pitch = 999\ntemp = box(1,1,1)\nbad = unknown_fn()"));
        Assert.True(scene.TryGetScalar("pitch", out double p) && p == 20.0);
        Assert.False(scene.TryGetPart("temp", out _));
    }

    [Fact]
    public void CompactDsl_EvaluatesFlangeWithBatchedCutsAndUnits()
    {
        var scene = new ModelingScene();
        const string dsl = """
        units mm
        new f box 40 20 4
        bev f vertical 2 2
        sub f cyl 5 10 24 @ 0 0 0
        sub f cyl 2.5 10 16 @ -14 -5 0, 14 5 0
        """;

        Observation obs = ScriptEvaluator.Evaluate(scene, dsl, Dialect.Compact);
        Assert.True(obs.Ok, obs.Text);
        Assert.Equal(LengthUnit.Millimeter, scene.Unit);
        Assert.Equal(3, obs.Parts["f"].Genus);
    }

    [Fact]
    public void CompactDsl_ArcAndTubePrimitives_AreWatertight()
    {
        var scene = new ModelingScene();
        const string dsl = """
        new a arc 0 0 0 10 5 -90 90 0.5 16
        new t tube 0.2 0,0,0 1,0,0 1,1,0
        """;

        Observation obs = ScriptEvaluator.Evaluate(scene, dsl, Dialect.Compact, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);
        Assert.True(obs.Parts["a"].Watertight);
        Assert.True(obs.Parts["t"].Watertight);
    }

    [Fact]
    public void CompactDsl_Ico_Matches_Pipe_And_Rejects_Invalid_Levels()
    {
        var pipeScene = new ModelingScene();
        Observation pipe = ScriptEvaluator.Evaluate(
            pipeScene, "p = icosphere(2, subdiv=3)", Dialect.Pipe, strictOverride: true);

        var compactScene = new ModelingScene();
        Observation compact = ScriptEvaluator.Evaluate(
            compactScene, "new p ico 2 3", Dialect.Compact, strictOverride: true);

        Assert.True(pipe.Ok, pipe.Text);
        Assert.True(compact.Ok, compact.Text);
        Assert.Equal(pipe.Parts["p"].Faces, compact.Parts["p"].Faces);
        Assert.Equal(1280, compact.Parts["p"].Faces);

        foreach (string bad in new[] { "new p ico 2 -1", "new p ico 2 1.5", "new p ico 2 6" })
        {
            var scene = new ModelingScene();
            Assert.Throws<FormatException>(() => ScriptEvaluator.Evaluate(
                scene, bad, Dialect.Compact, strictOverride: true));
        }
    }

    [Theory]
    [InlineData("v = -7 // 2", -4.0)]
    [InlineData("v = 7 // -2", -4.0)]
    [InlineData("v = -7 // -2", 3.0)]
    [InlineData("v = -1 % 3", 2.0)]
    [InlineData("v = 1 % -3", -2.0)]
    [InlineData("v = round(2.5)", 3.0)]
    [InlineData("v = round(-2.5)", -3.0)]
    [InlineData("v = min(5, 2, 9)", 2.0)]
    [InlineData("v = max(5, 2, 9)", 9.0)]
    [InlineData("v = clamp(12, 0, 10)", 10.0)]
    [InlineData("v = pow(2, 8)", 256.0)]
    [InlineData("v = len([1, 2, 3])", 3.0)]
    [InlineData("v = sum([1, 2, 3])", 6.0)]
    [InlineData("v = len(\"tile_\" + 2)", 6.0)]
    [InlineData("v = len([1, 2] + [3])", 3.0)]
    [InlineData("v = rand(0, 0)", 0.6524484863740322)]
    public void ExpressionMaths_0_4_7_Semantics(string script, double expected)
    {
        var scene = new ModelingScene();
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);
        Assert.True(scene.TryGetScalar("v", out double actual));

        if (script.Contains("rand(") || script.Contains("len(\"tile_"))
        {
            Assert.Equal(expected, actual, 12);
        }
        else
        {
            Assert.Equal(expected, actual, 9);
        }
    }

    [Theory]
    [InlineData("v = 1 // 0")]
    [InlineData("v = 1 % 0")]
    [InlineData("v = pow(-8, 1/3)")]
    [InlineData("v = clamp(3, 10, 2)")]
    [InlineData("v = rand(0.5, 0)")]
    public void ExpressionMaths_Reject_Invalid_Arguments(string script)
    {
        var scene = new ModelingScene();
        Assert.Throws<FormatException>(() =>
            ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true));
    }

    [Fact]
    public void NewBuiltins_AreReservedAndNamedInSpec()
    {
        foreach (string name in new[] { "clamp", "pow", "rand", "len", "sum", "floor", "ceil", "round", "min", "max" })
        {
            Assert.Contains(name, PipeEvaluator.BuiltinFunctionNames);
        }
        Assert.Contains("//", SpecCatalog.SpecPipe, StringComparison.Ordinal);
        Assert.Contains("%", SpecCatalog.SpecPipe, StringComparison.Ordinal);
    }

    [Fact]
    public void EmbeddedGbnf_PipeOpsMirrorEvaluatorAndTopicsResolve()
    {
        string gbnf = SpecCatalog.SpecPipeGbnf;
        Assert.Contains("root", gbnf, StringComparison.Ordinal);

        // Extract every quoted op from the `pipe-op ::= ...` rule in sculta_pipe.gbnf
        Match ruleMatch = Regex.Match(gbnf, @"pipe-op\s*::=([\s\S]*?)(?:\n[a-z]+\s*::=|\z)");
        Assert.True(ruleMatch.Success, "Could not locate pipe-op rule in embedded sculta_pipe.gbnf.");

        MatchCollection ops = Regex.Matches(ruleMatch.Groups[1].Value, "\"([a-z0-9_]+)\"");
        Assert.NotEmpty(ops);
        foreach (Match m in ops)
        {
            string op = m.Groups[1].Value;
            Assert.Contains(op, PipeEvaluator.PipeOpNames);
        }

        // Verify all 5 progressive on-demand topics resolve cleanly
        foreach (string topic in new[] { "deform", "curves", "uv", "remesh", "scene" })
        {
            Assert.False(string.IsNullOrWhiteSpace(SpecCatalog.GetTopic(topic)));
        }

        Assert.Throws<ArgumentException>(() => SpecCatalog.GetTopic("nonexistent"));
    }
}

