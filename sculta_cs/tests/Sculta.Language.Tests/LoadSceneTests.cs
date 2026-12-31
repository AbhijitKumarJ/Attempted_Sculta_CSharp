using System;
using System.IO;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.IO.Exporters;
using Sculta.Language;
using Sculta.Primitives.Math;
using Sculta.Primitives.Rendering;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.Language.Tests;

public sealed class LoadSceneTests
{
    [Fact]
    public void LoadScene_ImportsMultiplePartsAndFrames_FromGlb()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sculta_load_scene_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var setup = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
            var evalObs = ScriptEvaluator.Evaluate(
                setup,
                """
                a = box(1, 1, 1) | group("asm/left")
                b = box(0.5, 0.5, 0.5) | move(2, 0, 0) | group("asm/right")
                """,
                Dialect.Pipe);
            Assert.True(evalObs.Ok, evalObs.Text);

            string glbPath = Path.Combine(tempDir, "scene.glb");
            File.WriteAllBytes(glbPath, setup.ExportSceneBytes("glb"));

            var loader = new ModelingScene(new ExecutionPolicy
            {
                StrictManifold = false,
                AllowFsImport = true,
                FsImportRoot = tempDir,
            });
            var loadObs = ScriptEvaluator.Evaluate(
                loader,
                $"load_scene(\"{glbPath.Replace("\\", "/")}\", frames=true)",
                Dialect.Pipe);
            Assert.True(loadObs.Ok, loadObs.Text);
            Assert.Equal(2, loader.PartNames.Count);

            Assert.True(loader.TryGetPart("b", out PolyMesh? partB) && partB is not null);
            Assert.NotNull(partB!.RenderMeta.Pivot);
            Assert.Equal(PivotKind.Point, partB.RenderMeta.Pivot!.Kind);
            Assert.InRange(partB.RenderMeta.Pivot.Point.X, 1.99, 2.01);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
