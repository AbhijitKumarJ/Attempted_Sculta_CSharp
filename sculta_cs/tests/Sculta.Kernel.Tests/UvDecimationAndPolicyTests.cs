using System;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Operations;
using Sculta.Kernel.Policies;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Selectors;
using Sculta.Kernel.Uv;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class UvDecimationAndPolicyTests
{
    private readonly PrimitiveFactory _primitives = new();
    private readonly SelectorResolver _selectors = new();
    private readonly MeshInvariantsVerifier _invariants = new();
    private readonly CsgBooleanEngine _boolean;
    private readonly MeshOperationService _ops;
    private readonly UvAndDecimationService _uv = new();

    public UvDecimationAndPolicyTests()
    {
        _boolean = new CsgBooleanEngine(_invariants);
        _ops = new MeshOperationService(_selectors, _boolean);
    }

    [Fact]
    public void Lscm_Unwrap_Produces_Valid_InBounds_NonInverted_Uvs_On_Box_Sphere_And_Flange()
    {
        PolyMesh box = _primitives.CreateBox(2.0, 1.5, 1.0);
        PolyMesh sphere = _primitives.CreateSphere(1.0, segments: 20, rings: 12);
        PolyMesh flange = _boolean.Apply(
            _primitives.CreateBox(4.0, 2.0, 0.4),
            _primitives.CreateCylinder(0.5, 1.0, segments: 20),
            BoolOp.Difference);

        foreach (PolyMesh m in new[] { box, sphere, flange })
        {
            UvUnwrapResult res = _uv.UnwrapLscm(m, angleDeg: 45.0, margin: 0.01f);
            Assert.True(res.Stats.Charts >= 1);
            Assert.Equal(0, res.Stats.InvertedTris);
            Assert.InRange(res.Stats.Utilization, 0.05, 1.0);
            Assert.InRange(res.SelectedPolicyArm, 0, UvPolicy.ArmCount - 1);

            for (int fi = 0; fi < res.Mesh.Faces.Length; fi++)
            {
                Face f = res.Mesh.Faces[fi];
                Assert.True(f.HasUvs);
                for (int k = 0; k < f.Uvs.Length; k++)
                {
                    Assert.InRange(f.Uvs[k].U, 0.0f, 1.0f);
                    Assert.InRange(f.Uvs[k].V, 0.0f, 1.0f);
                }
            }
        }
    }

    [Fact]
    public void Lscm_Unwrap_Terminates_Cleanly_For_Over_400_Charts_And_Nan_Margin()
    {
        PolyMesh manyBoxes = _ops.PatternLinear(
            _primitives.CreateBox(1.0, 1.0, 1.0),
            count: 70,
            step: new Vec3(2.0, 0.0, 0.0),
            unionOverlapping: false);

        UvUnwrapResult manyRes = _uv.UnwrapLscm(manyBoxes, angleDeg: 5.0, margin: 0.05f);
        Assert.True(manyRes.Stats.Charts >= 420);
        Assert.Equal(0, manyRes.Stats.InvertedTris);

        UvUnwrapResult nanRes = _uv.UnwrapLscm(_primitives.CreateBox(1.0, 1.0, 1.0), angleDeg: 45.0, margin: float.NaN);
        Assert.True(nanRes.Stats.Charts >= 1);
    }

    [Fact]
    public void Qem_Decimate_Reduces_Sphere_And_Preserves_4Tri_Tetrahedron_Component()
    {
        PolyMesh denseSphere = _primitives.CreateSphere(1.0, segments: 24, rings: 16);
        int origTris = _invariants.Compute(denseSphere).Tris;

        PolyMesh decSphere = _uv.Decimate(denseSphere, targetRatio: 0.4);
        MeshInvariants decInv = _invariants.Compute(decSphere);
        Assert.True(decInv.PassesStrictGate);
        Assert.True(decInv.Tris < origTris * 0.6);

        // Multi-component mesh: cube (12 tris) + regular tetrahedron (4 tris).
        var tetBuilder = new PolyMeshBuilder(4, 4);
        int v0 = tetBuilder.AddVertex(new(5.0, 0.0, 0.0));
        int v1 = tetBuilder.AddVertex(new(6.0, 0.0, 0.0));
        int v2 = tetBuilder.AddVertex(new(5.5, 0.866, 0.0));
        int v3 = tetBuilder.AddVertex(new(5.5, 0.289, 0.816));
        tetBuilder.AddFace([v0, v2, v1], 1);
        tetBuilder.AddFace([v0, v1, v3], 1);
        tetBuilder.AddFace([v1, v2, v3], 1);
        tetBuilder.AddFace([v2, v0, v3], 1);
        PolyMesh tet = tetBuilder.Build();

        var combinedBuilder = PolyMeshBuilder.FromMesh(_primitives.CreateBox(2.0, 2.0, 2.0));
        int off = combinedBuilder.AddVertex(tet.Vertices[0]);
        for (int i = 1; i < tet.Vertices.Length; i++)
        {
            combinedBuilder.AddVertex(tet.Vertices[i]);
        }

        for (int fi = 0; fi < tet.Faces.Length; fi++)
        {
            var f = tet.Faces[fi];
            combinedBuilder.AddFace([f.VertexIndices[0] + off, f.VertexIndices[1] + off, f.VertexIndices[2] + off], 2);
        }

        PolyMesh decMulti = _uv.Decimate(combinedBuilder.Build(), targetRatio: 0.25, targetFaces: 4);
        MeshInvariants multiInv = _invariants.Compute(decMulti);
        Assert.True(multiInv.PassesStrictGate, "1-simplex Link-Condition guard must keep 4-tri tetrahedron valid");
        Assert.Equal(2, multiInv.Components);
    }

    [Fact]
    public void Static_Int4_Policies_Are_Deterministic_And_Respect_Regime_Guards()
    {
        // 1. ScenePackPolicy exact regimes.
        Assert.Equal(
            ScenePackStrategy.Standalone,
            ScenePackPolicy.Choose(new(1, 12, 0.0, 1.0, true, false, false)));

        Assert.Equal(
            ScenePackStrategy.DataInstance,
            ScenePackPolicy.Choose(new(3, 24, 2.0, 1.0, true, false, false)));

        Assert.Equal(
            ScenePackStrategy.DataInstance,
            ScenePackPolicy.Choose(new(32, 24, 4.0, 1.0, true, PreserveNodeNames: true, false)));

        Assert.Equal(
            ScenePackStrategy.GpuInstance,
            ScenePackPolicy.Choose(new(24, 24, 3.0, 1.0, AllowGpuInstancing: true, PreserveNodeNames: false, false)));

        Assert.Equal(
            ScenePackStrategy.GpuInstanceSpatialCells,
            ScenePackPolicy.Choose(new(64, 24, 35.0, 1.0, AllowGpuInstancing: true, PreserveNodeNames: false, false)));

        // 2. UvStrategyBandit determinism and NaN safety.
        PolyMesh box = _primitives.CreateBox(2.0, 1.5, 1.0);
        PolyMesh sph = _primitives.CreateSphere(1.0, 24, 16);
        int a1 = UvStrategyBandit.PredictArm(box, 45.0, 0.01f);
        int a2 = UvStrategyBandit.PredictArm(box, 45.0, 0.01f);
        int aSph = UvStrategyBandit.PredictArm(sph, 45.0, 0.01f);

        Assert.Equal(a1, a2);
        Assert.InRange(a1, 0, UvPolicy.ArmCount - 1);
        Assert.InRange(aSph, 0, UvPolicy.ArmCount - 1);
        Assert.InRange(UvStrategyBandit.PredictArm(PolyMesh.Empty, 45.0, float.NaN), 0, UvPolicy.ArmCount - 1);

        // 3. UvSplitPreRanker ranks a high-gain narrow-neck cut above a negative-gain cut.
        ReadOnlySpan<float> goodCut =
            [0.50f, 0.0f, 0.0f, 1.0f, 0.50f, 1.0f, 0.35f, 0.35f, 0.30f, 0.85f, 0.85f, 0.04f, 0.15f, 0.05f, 0.55f, 0.0f];
        ReadOnlySpan<float> badCut =
            [0.12f, 0.76f, 1.0f, 0.6f, 0.10f, 0.2f, 0.90f, 0.90f, -0.45f, 0.35f, 0.35f, 0.35f, 0.95f, 0.60f, 0.55f, 0.4f];

        Assert.True(UvSplitPreRanker.ScoreSplitCut(goodCut) > UvSplitPreRanker.ScoreSplitCut(badCut));
    }
}
