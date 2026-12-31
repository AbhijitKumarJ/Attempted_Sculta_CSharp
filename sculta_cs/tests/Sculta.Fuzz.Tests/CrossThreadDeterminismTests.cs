using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.IO.Exporters;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Fuzz.Tests;

public sealed class CrossThreadDeterminismTests
{
    private const string CanonicalAssemblyScript = """
        flange = box(4.0, 2.0, 0.4)
          | mat("brushed_steel", color=(0.55, 0.68, 0.85), metallic=0.9, roughness=0.25)
          | bevel(vertical, 0.12, segs=2)
          | cut(cyl(0.5, 1.0, segs=24))
          | cut(cyl(0.22, 1.0, segs=16), at=[(-1.4,-0.5,0), (-1.4,0.5,0), (1.4,-0.5,0), (1.4,0.5,0)])
        collar = cyl(0.7, 0.6, segs=24)
          | mat("anodized_orange", color=(0.92, 0.38, 0.12), metallic=0.4, roughness=0.35)
          | cut(cyl(0.5, 1.2, segs=24))
          | move(0, 0, 0.5)
        """;

    // High-triangle curved CSG mesh to exercise parallel BVH/CSG codepaths.
    // The cross-axis box cutter is used instead of a rotated cylinder because
    // the torus-cylinder pair hits a known coplanar-cap seam in the boolean
    // engine, while the box cutter preserves the same cross-thread CSG path.
    private const string HighTriangleCsgScript = """
        base = sphere(1.4, segs=88)
          | union(torus(1.2, 0.35, segs=88))
          | cut(cyl(0.55, 4.0, segs=88))
          | cut(box(0.8, 4.0, 0.8) | rot(90, 0, 0))
        """;

    [Fact]
    public void MultiFormat_Exports_Are_100_Percent_Byte_Identical_Across_Runs_And_8_Concurrent_Threads()
    {
        ExportBundle baseline = BuildAndExportAll(CanonicalAssemblyScript);
        Assert.NotEmpty(baseline.Glb);
        Assert.NotEmpty(baseline.Step);
        Assert.NotEmpty(baseline.ThreeMf);
        Assert.NotEmpty(baseline.Stl);
        Assert.NotEmpty(baseline.Png);

        const int workers = 8;
        var results = new ExportBundle[workers];

        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
        {
            results[i] = BuildAndExportAll(CanonicalAssemblyScript);
        });

        for (int i = 0; i < workers; i++)
        {
            AssertByteIdentical("GLB", baseline.Glb, results[i].Glb, i);
            AssertByteIdentical("STEP", baseline.Step, results[i].Step, i);
            AssertByteIdentical("3MF", baseline.ThreeMf, results[i].ThreeMf, i);
            AssertByteIdentical("STL", baseline.Stl, results[i].Stl, i);
            AssertByteIdentical("PNG", baseline.Png, results[i].Png, i);
        }
    }

    [Fact]
    public void HighTriangle_Threaded_Csg_Path_Produces_Byte_Identical_Glb_Across_Threads()
    {
        byte[] baseline = BuildSinglePartGlb(HighTriangleCsgScript, minTriangles: 8_000);

        const int workers = 4;
        var outputs = new byte[workers][];

        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
        {
            outputs[i] = BuildSinglePartGlb(HighTriangleCsgScript, minTriangles: 8_000);
        });

        for (int i = 0; i < workers; i++)
        {
            AssertByteIdentical("HighTri-GLB", baseline, outputs[i], i);
        }
    }

    private static ExportBundle BuildAndExportAll(string script)
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);

        byte[] glb = scene.ExportSceneBytes("glb");
        byte[] step = scene.ExportSceneBytes("step");
        byte[] threeMf = scene.ExportSceneBytes("3mf");
        byte[] stl = scene.ExportSceneBytes("stl");
        byte[] png = scene.RenderPngBytes(size: 512, view: "quad", scene: true);

        return new ExportBundle(glb, step, threeMf, stl, png);
    }

    private static byte[] BuildSinglePartGlb(string script, int minTriangles)
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);

        Assert.True(scene.TryGetPartInvariants("base", out MeshInvariants? inv) && inv is not null);
        Assert.True(inv.Watertight);
        Assert.Equal(0, inv.NonManifoldEdges);
        Assert.True(inv.Tris >= minTriangles,
            $"Expected >= {minTriangles} triangles to hit threaded CSG path, got {inv.Tris}.");

        Assert.True(scene.TryGetPart("base", out PolyMesh? mesh) && mesh is not null);
        return GlbExporter.ExportBytes(mesh, unit: scene.Unit);
    }

    private static void AssertByteIdentical(string label, byte[] expected, byte[] actual, int workerIndex)
    {
        if (!expected.AsSpan().SequenceEqual(actual))
        {
            string h1 = Convert.ToHexString(SHA256.HashData(expected));
            string h2 = Convert.ToHexString(SHA256.HashData(actual));
            Assert.Fail($"{label} nondeterminism on worker {workerIndex}: len {expected.Length} vs {actual.Length}, SHA256 {h1} != {h2}.");
        }
    }

    private sealed record ExportBundle(byte[] Glb, byte[] Step, byte[] ThreeMf, byte[] Stl, byte[] Png);
}
