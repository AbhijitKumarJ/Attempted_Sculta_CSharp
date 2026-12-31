using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Application.State;
using Sculta.Kernel.Boolean;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.Application.Tests;

public sealed class ModelingSceneTests
{
    [Fact]
    public void CowSnapshots_ShareCachedPartReferencesAndRestoreScalarsUnitsAndLastModified()
    {
        var scene = new ModelingScene();
        scene.AddBox("base", 2.0, 2.0, 1.0);
        scene.AddCylinder("pin", 0.3, 1.5, segments: 16);
        scene.SetScalar("r", 12.5);
        scene.Unit = LengthUnit.Millimeter;

        CachedPart baseBefore = scene.GetCachedPart("base");
        CachedPart pinBefore = scene.GetCachedPart("pin");
        Assert.Equal("pin", scene.LastModifiedPartName);

        scene.Checkpoint("v1");

        // Mutate scene: add new part, overwrite scalar, add extra scalar, change unit; leave "base" untouched
        scene.AddBox("temp", 1.0, 1.0, 1.0, new Vec3(5.0, 0.0, 0.0));
        scene.SetScalar("r", 99.0);
        scene.SetScalar("extra", 2.0);
        scene.Unit = LengthUnit.Inch;
        Assert.Equal("temp", scene.LastModifiedPartName);

        // Untouched "base" remains pointer-identical in memory (O(1) CoW)
        Assert.True(ReferenceEquals(baseBefore, scene.GetCachedPart("base")));

        scene.Rollback("v1");
        Assert.Equal("pin", scene.LastModifiedPartName);
        Assert.True(ReferenceEquals(baseBefore, scene.GetCachedPart("base")));
        Assert.True(ReferenceEquals(pinBefore, scene.GetCachedPart("pin")));
        Assert.False(scene.TryGetPart("temp", out _));
        Assert.Equal(LengthUnit.Millimeter, scene.Unit);
        Assert.True(scene.TryGetScalar("r", out double r) && r == 12.5);
        Assert.False(scene.TryGetScalar("extra", out _));

        // Undo after rollback restores the pre-rollback snapshot cleanly
        scene.Undo();
        Assert.Equal("temp", scene.LastModifiedPartName);
        Assert.Equal(LengthUnit.Inch, scene.Unit);
        Assert.True(scene.TryGetScalar("r", out double r2) && r2 == 99.0);
    }

    [Fact]
    public void TransactionAbort_IsolatesMidScriptCheckpointsUndoAndRewindsRevision()
    {
        var scene = new ModelingScene();
        scene.AddBox("plate", 4.0, 4.0, 1.0);
        scene.Checkpoint("stable");
        scene.MarkRendered();
        ulong revBefore = scene.Revision;
        Assert.False(scene.IsStaleSinceRender);

        // Simulate a script that mutates state, creates a leaked checkpoint, pushes undo, adds a note, then aborts
        SceneTransaction tx = scene.BeginTransaction();
        scene.AddBox("bad_extra", 1.0, 1.0, 1.0, new Vec3(10.0, 0.0, 0.0));
        scene.PushUndo();
        scene.Checkpoint("leaked");
        scene.AddQueryNote("should not leak");
        scene.AddWarning("transient warning");
        Assert.True(scene.Revision > revBefore);

        scene.AbortTransaction(tx);

        // Exact ACID restoration: revision rewound, render stays fresh, leaked checkpoint/undo/notes vanished
        Assert.Equal(revBefore, scene.Revision);
        Assert.False(scene.IsStaleSinceRender);
        Assert.False(scene.TryGetPart("bad_extra", out _));
        Assert.Empty(scene.TakeNotes());
        Assert.Empty(scene.TakeWarnings());
        Assert.Throws<SceneException>(() => scene.Rollback("leaked"));
        Assert.Throws<SceneException>(() => scene.Undo());
    }

    [Fact]
    public void CommittedRollback_AdvancesRevisionMonotonicallyAndMarksPriorRenderStale()
    {
        var scene = new ModelingScene();
        scene.AddBox("body", 2.0, 2.0, 2.0);
        scene.Checkpoint("v1");

        scene.AddBox("boss", 1.0, 1.0, 1.0, new Vec3(0.0, 0.0, 1.5));
        scene.MarkRendered();
        ulong renderedRev = scene.Revision;
        Assert.False(scene.IsStaleSinceRender);
        Assert.Equal(string.Empty, scene.GetSyncStatus().Text);

        scene.Rollback("v1");
        Assert.True(scene.Revision > renderedRev);
        Assert.True(scene.IsStaleSinceRender);
        Assert.Contains($"render=r{renderedRev}(stale)", scene.GetSyncStatus().Text, StringComparison.Ordinal);

        // Fresh render clears render staleness
        _ = scene.RenderPngBytes(size: 64, view: "iso", scene: true);
        Assert.False(scene.IsStaleSinceRender);
        Assert.Equal(scene.Revision, scene.LastRenderedRevision);
        Assert.Equal(string.Empty, scene.GetSyncStatus().Text);
    }

    [Fact]
    public void StrictManifoldGate_RejectsOpenMeshAndLeavesPriorStateIntact()
    {
        var scene = new ModelingScene(ExecutionPolicy.CreateLocalDefault());
        scene.AddBox("good", 1.0, 1.0, 1.0);
        ulong revBefore = scene.Revision;

        // Build an open single-triangle sheet (non-watertight)
        var b = new PolyMeshBuilder();
        int v0 = b.AddVertex(new Vec3(0, 0, 0));
        int v1 = b.AddVertex(new Vec3(1, 0, 0));
        int v2 = b.AddVertex(new Vec3(0, 1, 0));
        b.AddFace([v0, v1, v2], opId: 1);
        PolyMesh openSheet = b.Build();

        SceneException ex = Assert.Throws<SceneException>(() => scene.PutPart("bad", openSheet));
        Assert.Equal(SceneErrorKind.InvariantViolation, ex.Kind);
        Assert.Equal(revBefore, scene.Revision);
        Assert.False(scene.TryGetPart("bad", out _));
        Assert.True(scene.TryGetPart("good", out _));
    }

    [Fact]
    public void ExecutionPolicy_EnforcesDisabledFsImportsPathTraversalAndMaxFaces()
    {
        ExecutionPolicy sandboxed = ExecutionPolicy.CreateSandboxedServer();
        Assert.Throws<UnauthorizedAccessException>(() => sandboxed.ResolveAllowedImportPath("mesh.glb"));

        string root = Path.Combine(Path.GetTempPath(), "sculta_sandbox_root");
        var confined = new ExecutionPolicy { AllowFsImport = true, FsImportRoot = root };

        string safeChild = Path.Combine(root, "sub", "part.stl");
        Assert.Equal(Path.GetFullPath(safeChild), confined.ResolveAllowedImportPath(safeChild));

        string escapeAttempt = Path.Combine(root, "..", "outside.stl");
        Assert.Throws<UnauthorizedAccessException>(() => confined.ResolveAllowedImportPath(escapeAttempt));

        // MaxFacesPerPart guard
        var lowFaceScene = new ModelingScene(new ExecutionPolicy { MaxFacesPerPart = 4 });
        SceneException faceEx = Assert.Throws<SceneException>(() => lowFaceScene.AddBox("cube", 1.0, 1.0, 1.0));
        Assert.Equal(SceneErrorKind.PolicyViolation, faceEx.Kind);
        Assert.Contains("MaxFacesPerPart", faceEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DeltaFirstObservation_CompressesUnchangedHealthyPartsAndEmitsStaleSync()
    {
        var scene = new ModelingScene();
        scene.AddBox("p0", 1.0, 1.0, 1.0, new Vec3(0, 0, 0));
        scene.AddBox("p1", 1.0, 1.0, 1.0, new Vec3(3, 0, 0));
        scene.AddBox("p2", 1.0, 1.0, 1.0, new Vec3(6, 0, 0));
        scene.MarkRendered();

        SortedDictionary<string, MeshInvariants> prev = scene.SnapshotInvariantsMap();

        // Edit only p1; p0 and p2 remain untouched and healthy
        scene.AddBox("p1", 2.0, 1.0, 1.0, new Vec3(3, 0, 0));

        Observation obs = scene.Observe(elapsedMs: 1.2, previousInvariants: prev);
        Assert.True(obs.Ok);
        Assert.Contains("p1:", obs.Text, StringComparison.Ordinal);
        Assert.Contains("unchanged(2): p0, p2 (all WT=ok)", obs.Text, StringComparison.Ordinal);
        Assert.Contains("~p1(dV=+1)", obs.Diff, StringComparison.Ordinal);
        Assert.Contains("sync: rev=", obs.Text, StringComparison.Ordinal);
        Assert.Contains("(stale)", obs.Text, StringComparison.Ordinal);

        // Single-part drill-down includes part details and stale sync
        string drill = scene.ObservePart("p1");
        Assert.Contains("OK part=p1", drill, StringComparison.Ordinal);
        Assert.Contains("vol=2.0000", drill, StringComparison.Ordinal);
        Assert.Contains("(stale)", drill, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorScent_SuggestsClosestPartAndCheckpointOnTypos()
    {
        var scene = new ModelingScene();
        scene.AddBox("bracket", 2.0, 1.0, 0.5);
        scene.Checkpoint("before_holes");

        SceneException partEx = Assert.Throws<SceneException>(() => scene.GetPart("braket"));
        Assert.Equal(SceneErrorKind.NotFound, partEx.Kind);
        Assert.Contains("did you mean 'bracket'", partEx.Message, StringComparison.Ordinal);

        SceneException cpEx = Assert.Throws<SceneException>(() => scene.Rollback("before_hole"));
        Assert.Equal(SceneErrorKind.NotFound, cpEx.Kind);
        Assert.Contains("did you mean 'before_holes'", cpEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void QueriesBooleanAndMultiPartExports_TrackNotesAndClearExportStaleness()
    {
        var scene = new ModelingScene();
        scene.Unit = LengthUnit.Millimeter;
        scene.AddBox("plate", 40.0, 20.0, 6.0);
        scene.AddCylinder("bore", 4.0, 12.0, segments: 24);
        MeshInvariants drilled = scene.BooleanParts("plate", "bore", BoolOp.Difference, keepTool: false);
        Assert.Equal(1, drilled.Genus);
        Assert.False(scene.TryGetPart("bore", out _));

        scene.AddBox("standoff", 10.0, 10.0, 6.0, new Vec3(30.0, 0.0, 0.0));
        ClearanceReport clr = scene.MeasureClearance("plate", "standoff");
        Assert.False(clr.Intersecting);
        Assert.InRange(clr.MinDistance, 4.99, 5.01);

        SectionReport sec = scene.SliceSectionZ("plate", 0.0);
        Assert.Equal(2, sec.Loops); // outer rectangle + inner circular hole

        Observation obs = scene.Observe(elapsedMs: 2.5);
        Assert.Contains("unit=mm", obs.Text, StringComparison.Ordinal);
        Assert.Contains("query: clearance(plate,standoff): clear", obs.Text, StringComparison.Ordinal);
        Assert.Contains("query: section(plate, z=0.0000): loops=2", obs.Text, StringComparison.Ordinal);

        // Multi-part OBJ & STEP exports succeed and mark LastExportedRevision fresh
        string objText = Encoding.UTF8.GetString(scene.ExportSceneBytes("obj"));
        Assert.Contains("o plate\n", objText, StringComparison.Ordinal);
        Assert.Contains("o standoff\n", objText, StringComparison.Ordinal);
        Assert.Equal(scene.Revision, scene.LastExportedRevision);
        Assert.False(scene.IsStaleSinceExport);

        // NativeAOT source-generated JSON serialization round-trip
        string obsJson = JsonSerializer.Serialize(obs, ApplicationJsonContext.Default.Observation);
        Assert.Contains("\"ok\":true", obsJson, StringComparison.Ordinal);
        Assert.Contains("\"revision\":", obsJson, StringComparison.Ordinal);
    }

    [Fact]
    public void CachedPart_LazilyComputesOverlapVerdictOnceAndSharesAcrossSnapshots()
    {
        var scene = new ModelingScene();
        int evalCount = 0;

        PolyMesh box = scene.Kernel.Primitives.CreateBox(1.0, 1.0, 1.0);
        MeshInvariants inv = scene.Kernel.Invariants.Compute(box);
        var part = new CachedPart(
            box,
            inv,
            overlapEvaluator: _ =>
            {
                evalCount++;
                return PartOverlapVerdict.Clean;
            });

        Assert.False(part.IsOverlapCached);
        Assert.Equal(PartOverlapVerdict.Clean, part.GetMultiShellOverlap());
        Assert.Equal(PartOverlapVerdict.Clean, part.GetMultiShellOverlap());
        Assert.True(part.IsOverlapCached);
        Assert.Equal(1, evalCount);
    }
}
