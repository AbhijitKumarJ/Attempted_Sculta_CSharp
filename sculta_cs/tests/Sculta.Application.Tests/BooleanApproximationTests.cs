using System;
using System.Text.Json;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Application.Tests;

public sealed class BooleanApproximationTests
{
    // All 8 upstream CSG scripts (including bracket_agent) now solve with zero
    // tool nudges under --strict --no-nudges, so these contract tests mark a
    // solid via WithBooleanApproximate() directly to exercise reporting,
    // strict rejection/rollback, lint findings, and GLB extras deterministically.
    private static PolyMesh MakeNudgedBox(ModelingScene scene) =>
        scene.Kernel.Primitives.CreateBox(2.0, 2.0, 1.0).WithBooleanApproximate();

    [Fact]
    public void Permissive_Session_Reports_Nudge_And_Marks_Glb()
    {
        var scene = new ModelingScene(new ExecutionPolicy
        {
            StrictManifold = true,
            RejectBooleanNudges = false,
        });

        scene.PutPart("flange", MakeNudgedBox(scene));
        Assert.True(BooleanApproximation.IsApproximate(scene.GetPart("flange")));

        byte[] glb = scene.ExportPartBytes("glb", "flange");
        int jsonLength = BitConverter.ToInt32(glb, 12);
        using JsonDocument json = JsonDocument.Parse(new ReadOnlyMemory<byte>(glb, 20, jsonLength));
        JsonElement extras = json.RootElement.GetProperty("asset").GetProperty("extras");
        Assert.True(extras.GetProperty("boolean_approximate").GetBoolean());
    }

    [Fact]
    public void Strict_Session_Rejects_When_Policy_Opts_In()
    {
        var scene = new ModelingScene(new ExecutionPolicy
        {
            StrictManifold = true,
            RejectBooleanNudges = true,
        });

        SceneException ex = Assert.Throws<SceneException>(
            () => scene.PutPart("flange", MakeNudgedBox(scene)));
        Assert.Contains(BooleanApproximation.Code, ex.Message, StringComparison.Ordinal);
        Assert.Empty(scene.PartNames);
    }

    [Fact]
    public void Lint_Reports_Approximation_On_Scene()
    {
        var scene = new ModelingScene(new ExecutionPolicy { RejectBooleanNudges = false });
        scene.PutPart("flange", MakeNudgedBox(scene));

        var lint = scene.Lint();
        Assert.Contains(lint.Findings, f => f.Code == BooleanApproximation.Code && f.Part == "scene");
        Assert.False(lint.Clean);
        Assert.True(lint.HasWarnings);
    }
}
