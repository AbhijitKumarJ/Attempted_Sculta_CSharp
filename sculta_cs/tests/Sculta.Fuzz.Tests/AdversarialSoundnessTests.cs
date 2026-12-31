using System;
using System.Collections.Immutable;
using Sculta.Application;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Fuzz.Tests;

public sealed class AdversarialSoundnessTests
{
    private readonly KernelServices _kernel = KernelServices.CreateDefault();

    [Fact]
    public void PinchVertex_DualPyramids_Touching_At_Shared_Apex_Are_Flagged_NonManifold()
    {
        // Two closed tetrahedra sharing ONLY vertex 0: every edge has degree 2,
        // yet the vertex star of vertex 0 splits into 2 disconnected fans (non-manifold pinch vertex).
        var builder = new PolyMeshBuilder();
        int apex = builder.AddVertex(new Vec3(0, 0, 0));

        // Upper tetrahedron (z > 0)
        int a1 = builder.AddVertex(new Vec3(1, 0, 1));
        int a2 = builder.AddVertex(new Vec3(-0.5, 0.8660254, 1));
        int a3 = builder.AddVertex(new Vec3(-0.5, -0.8660254, 1));
        builder.AddFace([apex, a2, a1], opId: 1u, tag: "upper");
        builder.AddFace([apex, a3, a2], opId: 1u, tag: "upper");
        builder.AddFace([apex, a1, a3], opId: 1u, tag: "upper");
        builder.AddFace([a1, a2, a3], opId: 1u, tag: "upper");

        // Lower tetrahedron (z < 0)
        int b1 = builder.AddVertex(new Vec3(1, 0, -1));
        int b2 = builder.AddVertex(new Vec3(-0.5, 0.8660254, -1));
        int b3 = builder.AddVertex(new Vec3(-0.5, -0.8660254, -1));
        builder.AddFace([apex, b1, b2], opId: 1u, tag: "lower");
        builder.AddFace([apex, b2, b3], opId: 1u, tag: "lower");
        builder.AddFace([apex, b3, b1], opId: 1u, tag: "lower");
        builder.AddFace([b1, b3, b2], opId: 1u, tag: "lower");

        PolyMesh pinched = builder.Build();
        MeshInvariants inv = _kernel.Invariants.Compute(pinched);

        Assert.Equal(0, inv.NonManifoldEdges);
        Assert.True(inv.NonManifoldVerts >= 1, "Vertex-star detector must catch apex-pinched dual solids.");
        Assert.False(inv.Watertight, "Pinch-vertex non-manifold solid must not be classified watertight.");
    }

    [Fact]
    public void Malformed_OutOfBounds_VertexIndex_Throws_Clean_Validation_Exception()
    {
        var builder = new PolyMeshBuilder();
        builder.AddVertex(new Vec3(0, 0, 0));
        builder.AddVertex(new Vec3(1, 0, 0));
        builder.AddVertex(new Vec3(0, 1, 0));

        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
        {
            builder.AddFace([0, 1, 999], opId: 1u, tag: "corrupt");
            _ = builder.Build();
        });
    }

    [Fact]
    public void Exponentially_Skewed_Bvh_Centroids_2PowK_Do_Not_StackOverflow()
    {
        // Build 34 disjoint cubes centered at x = 2^k (k = 0..33), forcing worst-case unbalanced
        // centroid splits if a BVH recurses naively without median fallback / bounded stack.
        var builder = new PolyMeshBuilder(vertexCapacity: 34 * 8, faceCapacity: 34 * 6);
        for (int k = 0; k < 34; k++)
        {
            double cx = Math.Pow(2.0, k);
            PolyMesh unit = _kernel.Primitives.CreateBox(0.5, 0.5, 0.5).Translate(new Vec3(cx, 0.0, 0.0));
            int offset = builder.VertexCount;
            for (int vi = 0; vi < unit.Vertices.Length; vi++)
            {
                builder.AddVertex(unit.Vertices[vi]);
            }

            for (int fi = 0; fi < unit.Faces.Length; fi++)
            {
                ImmutableArray<int> source = unit.Faces[fi].VertexIndices;
                int[] shifted = new int[source.Length];
                for (int i = 0; i < source.Length; i++)
                {
                    shifted[i] = offset + source[i];
                }

                builder.AddFace(shifted, opId: 1u, tag: "cube");
            }
        }

        PolyMesh skewed = builder.Build();
        PolyMesh probe = _kernel.Primitives.CreateBox(0.4, 0.4, 0.4).Translate(new Vec3(1.0, 2.0, 0.0));

        ClearanceReport report = _kernel.Spatial.ComputeClearance(skewed, probe);
        Assert.False(report.Intersecting);
        Assert.True(double.IsFinite(report.MinDistance) && report.MinDistance > 1.0);
    }

    [Fact]
    public void Isotropic_Balanced_PlusMinus45_Diagonal_Fins_Overlap_Check_Is_Exact()
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        string script = """
            fin_a = box(2.0, 0.12, 0.5) | rot(0, 0, 45)
            fin_b = box(2.0, 0.12, 0.5) | rot(0, 0, -45)
            """;

        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);

        LintReport lint = scene.Lint();
        Assert.Contains(lint.Contacts, c =>
            c.Kind == ContactKind.Intersecting &&
            ((c.PartA == "fin_a" && c.PartB == "fin_b") || (c.PartA == "fin_b" && c.PartB == "fin_a")));
    }

    [Fact]
    public void MicroScale_1e4m_Nested_Solids_Remain_Watertight_And_Detect_Overlap()
    {
        // The strict policy intentionally rejects solids at or below the
        // 1e-12 m^3 volume floor. This test is about sub-millimetre geometric
        // soundness, so it uses read-only invariants instead of the strict gate.
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = false });
        string script = """
            outer = box(4e-4, 4e-4, 4e-4)
            inner = box(2e-4, 2e-4, 2e-4)
            """;

        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: false);
        Assert.True(obs.Ok, obs.Text);

        Assert.True(scene.TryGetPartInvariants("outer", out MeshInvariants? outerInv) && outerInv is not null);
        Assert.True(scene.TryGetPartInvariants("inner", out MeshInvariants? innerInv) && innerInv is not null);
        Assert.True(outerInv.Watertight && innerInv.Watertight);
        Assert.True(outerInv.Volume > innerInv.Volume);

        LintReport lint = scene.Lint();
        Assert.Contains(lint.Contacts, c => c.Kind == ContactKind.Intersecting);
    }

    [Fact]
    public void UnderFuzzed_Advanced_Ops_Remesh_Bisect_Deform_Lattice_NurbsSweep_Stay_Watertight()
    {
        string[] scripts =
        [
            "r = box(2.0, 1.5, 1.0) | cut(cyl(0.4, 2.0)) | remesh(0.12)",
            "b1 = sphere(1.0, segs=16) | bisect(normal=(0, 0, 1), offset=0.1)",
            "b2 = box(2.0, 2.0, 2.0) | bisect(normal=(1, 1, 1), offset=0.1)",
            "d1 = box(0.4, 0.4, 3.0) | deform(\"bend\", axis=z, angle=60, subdivs=8)",
            "d2 = box(0.8, 0.8, 2.4) | deform(\"twist\", axis=z, angle=90, subdivs=8)",
            "d3 = cyl(0.6, 2.0, segs=20) | deform(\"taper\", axis=z, factor=0.5, subdivs=8)",
            """
            lat = box(1.2, 1.2, 1.2) | deform("lattice", corners=[(-0.6,-0.6,-0.6),(0.6,-0.6,-0.6),(-0.6,0.6,-0.6),(0.6,0.6,-0.6),(-0.45,-0.45,0.7),(0.55,-0.45,0.8),(-0.45,0.45,0.7),(0.55,0.45,0.8)])
            """,
            "sw = sweep(profile=[(-0.2,-0.2),(0.2,-0.2),(0.2,0.2),(-0.2,0.2)], path=nurbs([(0,0,0),(0,0,1),(1,0,2),(2,1,2)], weights=[1,1.5,1.5,1]), scale_end=0.6, twist=45)",
        ];

        foreach (string script in scripts)
        {
            var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
            Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
            Assert.True(obs.Ok, $"Under-fuzzed op failed strictly:\n{script}\n{obs.Text}");

            foreach (string part in scene.PartNames)
            {
                Assert.True(scene.TryGetPartInvariants(part, out MeshInvariants? inv) && inv is not null);
                Assert.True(inv.Watertight, $"Part '{part}' not watertight for: {script}");
                Assert.Equal(0, inv.NonManifoldEdges);
                Assert.Equal(0, inv.NonManifoldVerts);
                Assert.Equal(0, inv.NanVerts);
                Assert.True(inv.Volume > 0.0);
            }
        }
    }
}
