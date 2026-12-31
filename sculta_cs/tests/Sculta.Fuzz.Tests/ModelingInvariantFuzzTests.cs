using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Fuzz.Tests;

public sealed class ModelingInvariantFuzzTests
{
    private static readonly string[] FaceSelectors = ["top", "bottom", "front", "back", "left", "right"];
    private static readonly string[] EdgeSelectors = ["vertical", "top_rim", "outer_rim", "sharp"];
    private static readonly string[] MirrorAxes = ["x", "y", "z"];

    [Fact]
    public void TenThousand_Fuzzed_CurvedTool_Modeling_Operations_Zero_Crashes_Zero_NaNs()
    {
        var rng = new XorShift64Star(0xDEAD_BEEF_CAFE_BABEUL);
        int totalOps = 0;
        int totalOkOps = 0;
        int mutatingSolidChecks = 0;
        int validMutatingSolids = 0;
        int curvedBooleanChecks = 0;
        int validCurvedBooleans = 0;

        for (int episode = 0; episode < 1_000; episode++)
        {
            var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = false });
            string initScript = $"p = {BuildCurvedPrimitive(ref rng, allowRevolve: true)}";
            Observation? initOutcome = TryEvalEpisodeStatement(scene, initScript);
            if (initOutcome is null || !initOutcome.Ok)
            {
                // A cleanly rejected primitive cannot seed an episode.
                continue;
            }

            int opsInEpisode = rng.NextInt(10, 13);
            int checkpointCounter = 0;

            for (int step = 0; step < opsInEpisode; step++)
            {
                totalOps++;
                bool executedMutating = false;
                bool wasCurvedBoolean = false;

                int currentFaces = TryGetFaceCount(scene, "p");
                int opKind = rng.NextInt(0, 12);

                string? script;
                try
                {
                    script = opKind switch
                    {
                        0 or 1 => BuildTranslateRotateScale(ref rng, out executedMutating),
                        2 => BuildExtrudeOrInset(ref rng, currentFaces, isExtrude: true, out executedMutating),
                        3 => BuildExtrudeOrInset(ref rng, currentFaces, isExtrude: false, out executedMutating),
                        4 => BuildBevel(ref rng, currentFaces, out executedMutating),
                        5 => BuildSubsurf(currentFaces, out executedMutating),
                        6 => BuildShell(ref rng, currentFaces, out executedMutating),
                        7 => BuildMirror(ref rng, currentFaces, out executedMutating),
                        8 or 9 => BuildCurvedBoolean(ref rng, currentFaces, out executedMutating, out wasCurvedBoolean),
                        10 => BuildCheckpointOrRollback(scene, ref rng, ref checkpointCounter),
                        _ => BuildUndo(scene),
                    };
                }
                catch (SceneException)
                {
                    // A stale checkpoint after undo is a clean no-op.
                    script = null;
                    executedMutating = false;
                    wasCurvedBoolean = false;
                }

                bool executedSuccessfully = false;
                if (script is not null)
                {
                    Observation? outcome = TryEvalEpisodeStatement(scene, script);
                    if (outcome is { Ok: true })
                    {
                        totalOkOps++;
                        executedSuccessfully = true;
                    }
                }
                else
                {
                    // Checkpoint/rollback/undo and skipped no-ops keep the scene valid.
                    totalOkOps++;
                    executedSuccessfully = true;
                }

                // Every surviving part in the scene must be 100% NaN/Inf-free.
                AssertSceneFinite(scene, episode, step);

                // Honest denominator: a clean kernel rejection did not mutate the
                // part, so it must not inflate the watertightness rate.
                if (executedMutating && executedSuccessfully &&
                    scene.TryGetPartInvariants("p", out MeshInvariants? inv) && inv is not null)
                {
                    mutatingSolidChecks++;
                    bool solidValid = inv.Watertight && inv.NonManifoldEdges == 0 && inv.NonManifoldVerts == 0 && inv.Volume > 0.0;
                    if (solidValid)
                    {
                        validMutatingSolids++;
                    }

                    if (wasCurvedBoolean)
                    {
                        curvedBooleanChecks++;
                        if (solidValid)
                        {
                            validCurvedBooleans++;
                        }
                    }
                }
            }
        }

        Assert.True(totalOps >= 10_000, $"Expected >= 10,000 ops, executed {totalOps}.");
        Assert.True(totalOkOps > 0, "Expected non-zero successful operations.");
        Assert.True(mutatingSolidChecks >= 2_500, $"Honest denominator too small: {mutatingSolidChecks}.");
        Assert.True(curvedBooleanChecks >= 300, $"Expected >= 300 curved-tool boolean checks, got {curvedBooleanChecks}.");

        double mutatingValidRate = (double)validMutatingSolids / mutatingSolidChecks;
        double booleanValidRate = (double)validCurvedBooleans / curvedBooleanChecks;

        Assert.True(mutatingValidRate >= 0.85,
            $"Watertightness on executed mutating ops dropped to {mutatingValidRate:P2} ({validMutatingSolids}/{mutatingSolidChecks}).");
        Assert.True(booleanValidRate >= 0.80,
            $"Watertightness on curved-tool booleans dropped to {booleanValidRate:P2} ({validCurvedBooleans}/{curvedBooleanChecks}).");
    }

    [Fact]
    public void Strict_Transactional_Fuzz_Maintains_100_Percent_Watertightness_Across_500_Ops()
    {
        var rng = new XorShift64Star(0x51A1_C7F0_0000_0500UL);
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });

        Observation init = ScriptEvaluator.Evaluate(scene, "body = box(2.0, 1.6, 1.2)", Dialect.Pipe, strictOverride: true);
        Assert.True(init.Ok, $"Initial strict solid failed: {init.Text}");

        int committed = 0;
        int rolledBack = 0;

        for (int step = 0; step < 500; step++)
        {
            int faces = TryGetFaceCount(scene, "body");
            string script = BuildStrictStep(ref rng, faces);

            bool committedStep = false;
            try
            {
                Observation result = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
                committedStep = result.Ok;
            }
            catch (Exception ex) when (IsCleanLanguageError(ex))
            {
                // Clean strict rejection: the transaction rolled back.
                committedStep = false;
            }

            if (committedStep)
            {
                committed++;
            }
            else
            {
                rolledBack++;
            }

            // Strict transactional guarantee: whether committed or rolled back,
            // 'body' MUST remain 100% watertight, manifold, finite, and positive-volume.
            Assert.True(scene.TryGetPartInvariants("body", out MeshInvariants? inv) && inv is not null,
                $"Step {step}: part 'body' vanished after strict evaluation.");
            Assert.True(inv.Watertight, $"Step {step}: strict mode left open mesh ({script}).");
            Assert.Equal(0, inv.NonManifoldEdges);
            Assert.Equal(0, inv.NonManifoldVerts);
            Assert.Equal(0, inv.NanVerts);
            Assert.True(inv.ConsistentWinding, $"Step {step}: inverted winding leaked past strict gate.");
            Assert.True(inv.Volume > 0.0, $"Step {step}: non-positive volume {inv.Volume}.");
        }

        Assert.True(committed >= 150, $"Expected meaningful strict commits, got {committed} (rollbacks={rolledBack}).");
    }

    [Fact]
    public async Task Seeded_Extreme_Argument_Chains_End_Valid_Or_In_Clean_Error()
    {
        ulong chains = ParseEnvUInt64("SCULTA_FUZZ_CHAINS", 300);
        ulong first = ParseEnvUInt64("SCULTA_FUZZ_FIRST", 1);
        // Mirrors the Rust reference's SCULTA_FUZZ_TIMEOUT watchdog (default 20 s)
        // so a pathological chain is reported with its seed instead of stalling
        // the suite.
        ulong timeoutSeconds = ParseEnvUInt64("SCULTA_FUZZ_TIMEOUT", 20);
        TimeSpan perChainTimeout = TimeSpan.FromSeconds(timeoutSeconds);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        for (ulong seed = first; seed < first + chains; seed++)
        {
            ulong currentSeed = seed;
            Task chainTask = Task.Run(() => RunExtremeChain(currentSeed), cancellationToken);
            try
            {
                await chainTask.WaitAsync(perChainTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                Assert.Fail(
                    $"Extreme fuzz chain seed={currentSeed} exceeded {perChainTimeout.TotalSeconds:F1}s watchdog (possible hang).");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Assert.Fail($"Extreme fuzz chain seed={currentSeed} was cancelled unexpectedly.");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Assert.Fail($"Extreme fuzz chain seed={currentSeed} threw unhandled exception: {ex}");
            }
        }
    }

    private static void RunExtremeChain(ulong seed)
    {
        var rng = new XorShift64Star(seed);
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });

        int chainLen = rng.NextInt(4, 10);
        for (int i = 0; i < chainLen; i++)
        {
            string stmt = BuildExtremeStatement(ref rng, i);
            Observation? obs;
            try
            {
                obs = ScriptEvaluator.Evaluate(scene, stmt, Dialect.Pipe, strictOverride: true);
            }
            catch (Exception ex) when (IsCleanLanguageError(ex))
            {
                // Clean structured error is allowed; the transaction must have
                // restored the previous scene state.
                obs = null;
            }

            // Clean error is allowed; if Ok, EVERY part in the scene must satisfy strict manifold invariants.
            if (obs is not null && obs.Ok)
            {
                foreach (string partName in scene.PartNames)
                {
                    Assert.True(scene.TryGetPartInvariants(partName, out MeshInvariants? inv) && inv is not null);
                    Assert.True(inv.Watertight, $"seed={seed} step={i} ({stmt}): strict accepted open part '{partName}'.");
                    Assert.Equal(0, inv.NonManifoldEdges);
                    Assert.Equal(0, inv.NonManifoldVerts);
                    Assert.Equal(0, inv.NanVerts);
                    Assert.True(inv.ConsistentWinding, $"seed={seed} step={i}: inside-out solid accepted.");
                    Assert.True(double.IsFinite(inv.Volume) && inv.Volume > 0.0,
                        $"seed={seed} step={i}: invalid volume {inv.Volume}.");
                }
            }

            AssertSceneFinite(scene, (int)seed, i);
        }
    }

    private static bool IsCleanLanguageError(Exception ex) =>
        ex is FormatException or ArgumentException or InvalidOperationException or SceneException;

    private static string BuildCurvedPrimitive(ref XorShift64Star rng, bool allowRevolve)
    {
        int choice = rng.NextInt(0, allowRevolve ? 6 : 5);
        return choice switch
        {
            0 => Fmt("box({0}, {1}, {2})", rng.NextDouble(0.4, 2.5), rng.NextDouble(0.4, 2.5), rng.NextDouble(0.4, 2.5)),
            1 => Fmt("cyl({0}, {1}, segs={2})", rng.NextDouble(0.25, 1.2), rng.NextDouble(0.4, 2.4), rng.NextInt(12, 25)),
            2 => Fmt("cone({0}, {1}, {2}, segs={3})", rng.NextDouble(0.3, 1.1), rng.NextDouble(0.0, 0.5), rng.NextDouble(0.4, 2.0), rng.NextInt(12, 25)),
            3 => Fmt("sphere({0}, segs={1})", rng.NextDouble(0.3, 1.1), rng.NextInt(10, 19)),
            4 => Fmt("torus({0}, {1}, segs={2})",
                rng.NextDouble(0.6, 1.3), rng.NextDouble(0.12, 0.35), rng.NextInt(12, 25)),
            _ => Fmt("revolve([(0.15, -0.4), ({0}, -0.1), ({1}, 0.2), (0.15, 0.45)], segs={2})",
                rng.NextDouble(0.35, 0.9), rng.NextDouble(0.25, 0.8), rng.NextInt(12, 21)),
        };
    }

    private static string BuildTranslateRotateScale(ref XorShift64Star rng, out bool executedMutating)
    {
        executedMutating = true;
        return rng.NextInt(0, 3) switch
        {
            0 => Fmt("p = p | move({0}, {1}, {2})", rng.NextDouble(-0.5, 0.5), rng.NextDouble(-0.5, 0.5), rng.NextDouble(-0.5, 0.5)),
            1 => Fmt("p = p | rot({0}, {1}, {2})", rng.NextDouble(-45, 45), rng.NextDouble(-45, 45), rng.NextDouble(-45, 45)),
            _ => Fmt("p = p | scale({0}, {1}, {2})", rng.NextDouble(0.75, 1.35), rng.NextDouble(0.75, 1.35), rng.NextDouble(0.75, 1.35)),
        };
    }

    private static string? BuildExtrudeOrInset(ref XorShift64Star rng, int faces, bool isExtrude, out bool executedMutating)
    {
        if (faces > 280)
        {
            executedMutating = false;
            return null;
        }

        executedMutating = true;
        string sel = rng.Pick<string>(FaceSelectors);
        return isExtrude
            ? Fmt("p = p | extrude({0}, {1})", sel, rng.NextDouble(0.05, 0.35))
            : Fmt("p = p | inset({0}, {1})", sel, rng.NextDouble(0.03, 0.12));
    }

    private static string? BuildBevel(ref XorShift64Star rng, int faces, out bool executedMutating)
    {
        if (faces > 220)
        {
            executedMutating = false;
            return null;
        }

        executedMutating = true;
        string sel = rng.Pick<string>(EdgeSelectors);
        return Fmt("p = p | bevel({0}, {1}, segs={2})", sel, rng.NextDouble(0.02, 0.12), rng.NextInt(1, 3));
    }

    private static string? BuildSubsurf(int faces, out bool executedMutating)
    {
        // Honest denominator: skipped subsurf above 160 faces does NOT count toward valid mutating solids.
        if (faces > 160)
        {
            executedMutating = false;
            return null;
        }

        executedMutating = true;
        return "p = p | subsurf(1)";
    }

    private static string? BuildShell(ref XorShift64Star rng, int faces, out bool executedMutating)
    {
        if (faces > 200)
        {
            executedMutating = false;
            return null;
        }

        executedMutating = true;
        return Fmt("p = p | shell({0})", rng.NextDouble(0.04, 0.15));
    }

    private static string? BuildMirror(ref XorShift64Star rng, int faces, out bool executedMutating)
    {
        if (faces > 240)
        {
            executedMutating = false;
            return null;
        }

        executedMutating = true;
        string axis = rng.Pick<string>(MirrorAxes);
        return $"p = p | mirror({axis})";
    }

    private static string? BuildCurvedBoolean(
        ref XorShift64Star rng,
        int faces,
        out bool executedMutating,
        out bool wasCurvedBoolean)
    {
        if (faces > 600)
        {
            executedMutating = false;
            wasCurvedBoolean = false;
            return null;
        }

        executedMutating = true;
        wasCurvedBoolean = true;

        string tool = BuildCurvedPrimitive(ref rng, allowRevolve: false);
        string op = rng.NextInt(0, 3) switch
        {
            0 => "cut",
            1 => "union",
            _ => "intersect",
        };
        double ox = rng.NextDouble(-0.45, 0.45);
        double oy = rng.NextDouble(-0.45, 0.45);
        double oz = rng.NextDouble(-0.45, 0.45);
        return Fmt("p = p | {0}({1} | move({2}, {3}, {4}))", op, tool, ox, oy, oz);
    }

    private static string? BuildCheckpointOrRollback(ModelingScene scene, ref XorShift64Star rng, ref int checkpointCounter)
    {
        if (checkpointCounter == 0 || rng.NextBool(0.6))
        {
            checkpointCounter++;
            scene.Checkpoint($"cp_{checkpointCounter}");
        }
        else
        {
            int target = rng.NextInt(1, checkpointCounter + 1);
            scene.Rollback($"cp_{target}");
        }

        return null;
    }

    private static string? BuildUndo(ModelingScene scene)
    {
        try
        {
            scene.Undo();
        }
        catch (SceneException)
        {
            // Empty undo stack is a clean no-op for the fuzzer.
        }

        return null;
    }

    private static string BuildStrictStep(ref XorShift64Star rng, int faces)
    {
        if (faces > 320)
        {
            return Fmt("body = {0}", BuildCurvedPrimitive(ref rng, allowRevolve: false));
        }

        return rng.NextInt(0, 7) switch
        {
            0 => Fmt("body = body | cut(cyl({0}, 3.0, segs=16) | move({1}, {2}, 0))",
                rng.NextDouble(0.15, 0.45), rng.NextDouble(-0.5, 0.5), rng.NextDouble(-0.4, 0.4)),
            1 => Fmt("body = body | union(box({0}, {1}, {2}) | move({3}, {4}, {5}))",
                rng.NextDouble(0.4, 1.0), rng.NextDouble(0.4, 1.0), rng.NextDouble(0.4, 1.0),
                rng.NextDouble(-0.5, 0.5), rng.NextDouble(-0.5, 0.5), rng.NextDouble(-0.3, 0.3)),
            2 => Fmt("body = body | bevel(vertical, {0}, segs=1)", rng.NextDouble(0.02, 0.08)),
            3 => Fmt("body = body | extrude(top, {0})", rng.NextDouble(0.05, 0.25)),
            4 => Fmt("body = body | inset(top, {0})", rng.NextDouble(0.02, 0.08)),
            5 => Fmt("body = body | cut(sphere({0}, segs=12) | move({1}, {2}, 0.5))",
                rng.NextDouble(0.25, 0.6), rng.NextDouble(-0.4, 0.4), rng.NextDouble(-0.4, 0.4)),
            _ => Fmt("body = body | move({0}, {1}, {2})",
                rng.NextDouble(-0.2, 0.2), rng.NextDouble(-0.2, 0.2), rng.NextDouble(-0.2, 0.2)),
        };
    }

    private static string BuildExtremeStatement(ref XorShift64Star rng, int step)
    {
        double a = rng.NextExtremeScalar();
        double b = rng.NextExtremeScalar();
        double c = rng.NextExtremeScalar();

        if (step == 0)
        {
            return rng.NextInt(0, 4) switch
            {
                0 => Fmt("x = box({0}, {1}, {2})", a, b, c),
                1 => Fmt("x = cyl({0}, {1}, segs={2})", a, b, rng.NextInt(0, 64)),
                2 => Fmt("x = sphere({0}, segs={1})", a, rng.NextInt(0, 32)),
                _ => Fmt("x = torus({0}, {1}, major_segs={2}, minor_segs={3})", a, b, rng.NextInt(0, 32), rng.NextInt(0, 16)),
            };
        }

        return rng.NextInt(0, 8) switch
        {
            0 => Fmt("x = x | bevel(vertical, {0}, segs={1})", a, rng.NextInt(0, 5)),
            1 => Fmt("x = x | shell({0})", a),
            2 => Fmt("x = x | extrude(top, {0})", a),
            3 => Fmt("x = x | inset(top, {0})", a),
            4 => Fmt("x = x | scale({0}, {1}, {2})", a, b, c),
            5 => Fmt("x = x | cut(cyl({0}, {1}) | move({2}, 0, 0))", a, b, c),
            6 => Fmt("x = x | remesh({0})", a),
            _ => Fmt("x = x | decimate({0})", a),
        };
    }

    private static Observation? TryEvalEpisodeStatement(ModelingScene scene, string script)
    {
        try
        {
            return ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: scene.Policy.StrictManifold);
        }
        catch (Exception ex) when (IsCleanLanguageError(ex))
        {
            // Inset/bevel/shell can reject a request cleanly (for example an
            // inset larger than the face inradius). That is a valid fuzz
            // outcome, not a crash.
            return null;
        }
    }

    private static int TryGetFaceCount(ModelingScene scene, string partName) =>
        scene.TryGetPartInvariants(partName, out MeshInvariants? inv) && inv is not null ? inv.Faces : 0;

    private static void AssertSceneFinite(ModelingScene scene, int episode, int step)
    {
        foreach (string name in scene.PartNames)
        {
            if (scene.TryGetPart(name, out PolyMesh? mesh) && mesh is not null)
            {
                for (int vi = 0; vi < mesh.Vertices.Length; vi++)
                {
                    var v = mesh.Vertices[vi];
                    Assert.True(
                        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z),
                        $"Episode {episode} step {step}: non-finite vertex in '{name}' at index {vi}: ({v.X}, {v.Y}, {v.Z}).");
                }
            }
        }
    }

    private static ulong ParseEnvUInt64(string name, ulong fallback) =>
        ulong.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong parsed) && parsed > 0
            ? parsed
            : fallback;

    private static string Fmt(string format, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, format, args);
}
