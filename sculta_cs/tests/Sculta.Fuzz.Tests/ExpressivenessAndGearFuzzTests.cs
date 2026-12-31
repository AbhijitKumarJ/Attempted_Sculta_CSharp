using System;
using System.Globalization;
using Sculta.Application;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Fuzz.Tests;

public sealed class ExpressivenessAndGearFuzzTests
{
    private readonly KernelServices _kernel = KernelServices.CreateDefault();

    [Fact]
    public void TwoHundred_Randomized_Involute_Spur_Gears_Are_Watertight()
    {
        var rng = new XorShift64Star(0x6EA8_0200_1234_5678UL);

        for (int i = 0; i < 200; i++)
        {
            int teeth = rng.NextInt(4, 201);
            double module = rng.NextDouble(0.02, 0.25);
            double height = rng.NextDouble(0.05, 0.6);
            double pressureAngle = rng.Pick<double>([14.5, 20.0, 25.0]);
            double rootRadius = Math.Max(0.01, (teeth * module * 0.5) - (1.25 * module));
            double bore = rng.NextBool(0.65) ? rootRadius * rng.NextDouble(0.15, 0.55) : 0.0;

            string script = bore > 0.005
                ? Fmt("g = gear(teeth={0}, module={1}, height={2}, pressure_angle={3}, bore={4})",
                    teeth, module, height, pressureAngle, bore)
                : Fmt("g = gear(teeth={0}, module={1}, height={2}, pressure_angle={3})",
                    teeth, module, height, pressureAngle);

            var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
            Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);

            Assert.True(obs.Ok, $"Gear #{i} failed ({script}): {obs.Text}");
            Assert.True(scene.TryGetPartInvariants("g", out MeshInvariants? inv) && inv is not null);
            Assert.True(inv.Watertight, $"Gear #{i} not watertight ({script}).");
            Assert.Equal(0, inv.NonManifoldEdges);
            Assert.Equal(0, inv.NonManifoldVerts);
            Assert.Equal(0, inv.NanVerts);
            Assert.True(inv.Volume > 0.0);
        }
    }

    [Fact]
    public void Fifty_Randomized_Meshing_Gear_Pairs_Are_CollisionFree_With_Positive_Clearance()
    {
        var rng = new XorShift64Star(0x6EA8_BA18_0000_0050UL);

        for (int i = 0; i < 50; i++)
        {
            int z1 = rng.NextInt(10, 49);
            int z2 = rng.NextInt(10, 49);
            double module = rng.NextDouble(0.05, 0.2);
            double height = rng.NextDouble(0.1, 0.4);
            double centerDist = (module * (z1 + z2) * 0.5) + (module * 0.04);

            // Even z2 aligns a tooth space onto the -X meshing axis after a half-pitch rotation.
            double phaseDeg = (z2 % 2 == 0) ? (180.0 / z2) : 0.0;

            string script = Fmt("""
                g1 = gear(teeth={0}, module={1}, height={2})
                g2 = gear(teeth={3}, module={1}, height={2}) | rot(0, 0, {4}) | move({5}, 0, 0)
                """, z1, module, height, z2, phaseDeg, centerDist);

            var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
            Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
            Assert.True(obs.Ok, $"Meshing pair #{i} (z1={z1}, z2={z2}) failed: {obs.Text}");

            Assert.True(scene.TryGetPart("g1", out PolyMesh? m1) && m1 is not null);
            Assert.True(scene.TryGetPart("g2", out PolyMesh? m2) && m2 is not null);

            ClearanceReport clr = _kernel.Spatial.ComputeClearance(m1, m2);
            Assert.False(clr.Intersecting, $"Meshing pair #{i} (z1={z1}, z2={z2}) collided at dist={centerDist:F4}.");
            Assert.True(clr.MinDistance > 0.0, $"Meshing pair #{i} expected positive clearance, got {clr.MinDistance}.");
        }
    }

    [Fact]
    public void FiveHundred_Parser_Macro_Comprehension_And_CompactDsl_Fuzz_Episodes_Zero_Unhandled_Exceptions()
    {
        var rng = new XorShift64Star(0xFA85_E800_0500_0001UL);
        string[] garbageTokens = ["|", "(", ")", "[", "]", "=", ",", "@", "def", "for", "in", "range", "box", "cyl", "cut", "???", "1e999", "-0", "\"unterminated"];

        for (int ep = 0; ep < 500; ep++)
        {
            var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
            Dialect dialect = (ep % 5 == 0) ? Dialect.Compact : Dialect.Pipe;

            string script = (ep % 6) switch
            {
                0 => BuildValidMacroAndComprehension(ref rng),
                1 => BuildScalarTxScript(ref rng),
                2 => BuildCompactDslScript(ref rng),
                3 => BuildCorruptTokenSoup(ref rng, garbageTokens),
                4 => BuildDeeplyNestedExpression(ref rng),
                _ => BuildMalformedMacroOrSelector(ref rng),
            };

            // Must return a clean structured observation (Ok or structured error), NEVER throw an unhandled exception.
            Observation? obs = null;
            try
            {
                obs = ScriptEvaluator.Evaluate(scene, script, dialect, strictOverride: true);
            }
            catch (Exception ex) when (IsCleanLanguageError(ex))
            {
                // Expected structured language/kernel rejection.
            }

            Assert.True(obs is null || obs.Text is not null);

            foreach (string part in scene.PartNames)
            {
                Assert.True(scene.TryGetPartInvariants(part, out MeshInvariants? inv) && inv is not null);
                Assert.Equal(0, inv.NanVerts);
                Assert.True(inv.Watertight);
            }
        }
    }

    private static bool IsCleanLanguageError(Exception ex) =>
        ex is FormatException or ArgumentException or InvalidOperationException or SceneException;

    private static string BuildValidMacroAndComprehension(ref XorShift64Star rng)
    {
        int n = rng.NextInt(2, 6);
        double span = rng.NextDouble(0.4, 1.2);
        return Fmt("""
            w = {0}
            def hole(k) = cyl(0.12, 1.0, segs=12)
            plate = box(w, 1.4, 0.3) | cut(hole(0), at=[(i * 0.35 - 0.5, 0, 0) for i in range({1})])
            """, span + 1.5, n);
    }

    private static string BuildScalarTxScript(ref XorShift64Star rng)
    {
        double s = rng.NextDouble(0.5, 2.5);
        return Fmt("""
            s = {0}
            _tmp = cyl(s * 0.2, s * 2.0)
            part = box(s, s, s * 0.5) | cut(_tmp)
            """, s);
    }

    private static string BuildCompactDslScript(ref XorShift64Star rng)
    {
        double w = rng.NextDouble(1.0, 3.0);
        double r = rng.NextDouble(0.15, 0.35);
        return Fmt("""
            new p box {0} 1.5 0.4
            sub p cyl {1} 1.0 @ -0.4 0 0, 0.4 0 0
            """, w, r);
    }

    private static string BuildCorruptTokenSoup(ref XorShift64Star rng, string[] tokens)
    {
        int len = rng.NextInt(3, 24);
        var parts = new string[len];
        for (int i = 0; i < len; i++)
        {
            parts[i] = rng.Pick<string>(tokens);
        }

        return string.Join(' ', parts);
    }

    private static string BuildDeeplyNestedExpression(ref XorShift64Star rng)
    {
        int depth = rng.NextInt(4, 24);
        return "x = " + new string('(', depth) + "1 + 2" + new string(')', depth) + "\np = box(x, 1, 1)";
    }

    private static string BuildMalformedMacroOrSelector(ref XorShift64Star rng) =>
        rng.NextInt(0, 3) switch
        {
            0 => "def rec(n): rec(n + 1)\np = rec(1)",
            1 => "p = box(2, 2, 2) | bevel(nonexistent_selector, 0.1)",
            _ => "p = [box(1, 1, 1) for i in range(64)]",
        };

    private static string Fmt(string format, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, format, args);
}
