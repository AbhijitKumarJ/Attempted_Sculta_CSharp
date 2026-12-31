using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sculta.Application.Observations;
using Sculta.Application.Sessions;
using Sculta.Application.State;
using Sculta.Language.Compact;
using Sculta.Language.Pipe;
using Sculta.Primitives.Diagnostics;

namespace Sculta.Language;

public static class ScriptEvaluator
{
    public static Observation Evaluate(
        ModelingScene scene,
        string source,
        Dialect dialect = Dialect.Pipe,
        bool? strictOverride = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        source ??= string.Empty;

        SortedDictionary<string, MeshInvariants> prevInvariants = scene.SnapshotInvariantsMap();
        bool prevStrict = scene.Policy.StrictManifold;
        if (strictOverride is bool s)
        {
            scene.Policy.StrictManifold = s;
        }

        SceneTransaction tx = scene.BeginTransaction();
        long startTicks = Stopwatch.GetTimestamp();

        try
        {
            if (dialect == Dialect.Compact)
            {
                CompactEvaluator.Evaluate(scene, source);
            }
            else
            {
                PipeEvaluator.Evaluate(scene, source);
            }

            scene.CommitTransaction(tx);
            double elapsedMs = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;
            Observation obs = scene.Observe(elapsedMs, prevInvariants);

            // Clear per-eval transient notes/warnings after rendering into Observation
            _ = scene.TakeNotes();
            _ = scene.TakeWarnings();
            return obs;
        }
        catch
        {
            scene.AbortTransaction(tx);
            throw;
        }
        finally
        {
            scene.Policy.StrictManifold = prevStrict;
        }
    }

    public static bool IsInvariantViolation(Exception ex) =>
        ex is SceneException se && se.Kind == SceneErrorKind.InvariantViolation;
}

