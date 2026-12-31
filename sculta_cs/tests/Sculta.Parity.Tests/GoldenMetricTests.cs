using System.Collections.Generic;
using System.Text.Json;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Xunit;

namespace Sculta.Parity.Tests;

/// <summary>
/// Regressions in geometry or evaluation show up here before any work package
/// is allowed to land. The expectation tuple is the one defined in
/// docs/07-TEST-AND-PARITY-STRATEGY.md.
/// </summary>
public sealed class GoldenMetricTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (string id in GoldenData.CaseIds)
        {
            yield return [id];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MetricsMatchGoldenBaseline(string caseId)
    {
        JsonElement golden = GoldenData.Case(caseId);
        string script = GoldenData.Script(golden.GetProperty("script").GetString()!);
        string target = golden.GetProperty("target").GetString()!;

        ModelingScene scene = new(new ExecutionPolicy { StrictManifold = true });
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);
        Assert.True(scene.TryGetPartInvariants(target, out MeshInvariants? inv) && inv is not null,
            $"Missing invariants for part '{target}'.");

        JsonElement expected = golden.GetProperty("metrics");
        GoldenData.AssertInt(expected, "verts", inv.Verts);
        GoldenData.AssertInt(expected, "edges", inv.Edges);
        GoldenData.AssertInt(expected, "faces", inv.Faces);
        GoldenData.AssertInt(expected, "tris", inv.Tris);
        GoldenData.AssertBool(expected, "watertight", inv.Watertight);
        GoldenData.AssertInt(expected, "non_manifold_edges", inv.NonManifoldEdges);
        GoldenData.AssertInt(expected, "boundary_edges", inv.BoundaryEdges);
        GoldenData.AssertInt(expected, "genus", inv.Genus);
        GoldenData.AssertBool(expected, "consistent_winding", inv.ConsistentWinding);
        GoldenData.AssertInt(expected, "degenerate_faces", inv.DegenerateFaces);
        GoldenData.AssertInt(expected, "nan_verts", inv.NanVerts);
        GoldenData.AssertInt(expected, "components", inv.Components);
        GoldenData.AssertDouble(expected, "signed_volume", inv.SignedVolume);
        GoldenData.AssertDouble(expected, "volume", inv.Volume);
        GoldenData.AssertDouble(expected, "surface_area", inv.SurfaceArea);
        GoldenData.AssertDoubleArray(expected, "bbox_min", inv.BboxMin);
        GoldenData.AssertDoubleArray(expected, "bbox_max", inv.BboxMax);
        GoldenData.AssertDoubleArray(expected, "size", inv.Size);
    }
}
