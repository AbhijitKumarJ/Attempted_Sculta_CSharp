using System.Collections.Generic;
using Sculta.Kernel.Boolean;
using Sculta.Kernel.Boolean.Internal;
using Sculta.Kernel.Invariants;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class ExactCdtSplitTests
{
    private readonly PrimitiveFactory _primitives = new();
    private readonly MeshInvariantsVerifier _invariants = new();

    [Fact]
    public void ConstrainedDelaunay_SplitsTriangleAlongInteriorSegment_PreservingArea()
    {
        var scratch = new CdtScratch(16, 32);
        Assert.True(scratch.Cdt.Reset(new Vec2(0, 0), new Vec2(2, 0), new Vec2(0, 2), 1e-9));

        Assert.True(scratch.Cdt.Insert(new Vec2(0.5, 0.0), out int a));
        Assert.True(scratch.Cdt.Insert(new Vec2(0.0, 0.5), out int b));
        Assert.True(scratch.Constrain(a, b));

        double total = scratch.Cdt.Area2OfCorners();
        double sum = 0.0;
        for (int i = 0; i < scratch.Cdt.Tris.Count; i++)
        {
            double a2 = scratch.Cdt.Area2(i);
            Assert.True(a2 > 0.0);
            sum += a2;
        }

        Assert.Equal(total, sum, precision: 10);
        Assert.Equal(2, scratch.ComputeRegions());
    }

    [Fact]
    public void Plate32GridCuts_AreWatertightAndManifold()
    {
        var engine = new CsgBooleanEngine(_invariants);
        PolyMesh plate = _primitives.CreateBox(10.0, 10.0, 0.5);
        var tools = new List<PolyMesh>(32);
        for (int i = 0; i < 32; i++)
        {
            double x = -4.5 + (1.0 * (i % 10));
            double y = -4.5 + (1.0 * (i / 10));
            tools.Add(_primitives.CreateCylinder(0.15, 1.0, segments: 32)
                .Transform(Transform3D.FromTranslation(new Vec3(x, y, 0.0))));
        }

        PolyMesh result = engine.ApplyBatch(plate, tools, BoolOp.Difference);
        MeshInvariants inv = _invariants.Compute(result);
        string details = string.Empty;
        if (!inv.Watertight || inv.NonManifoldEdges > 0 || inv.BoundaryEdges > 0)
        {
            var edgeCounts = new SortedDictionary<ulong, int>();
            for (int f = 0; f < result.Faces.Length; f++)
            {
                var fv = result.Faces[f].VertexIndices;
                for (int k = 0; k < fv.Length; k++)
                {
                    ulong ek = EdgeKey.Undirected(fv[k], fv[(k + 1) % fv.Length]);
                    edgeCounts[ek] = edgeCounts.TryGetValue(ek, out int c) ? c + 1 : 1;
                }
            }

            var bad = new List<string>();
            foreach (KeyValuePair<ulong, int> kv in edgeCounts)
            {
                if (kv.Value != 2)
                {
                    int u = (int)(kv.Key >> 32);
                    int v = (int)(kv.Key & 0xFFFF_FFFFUL);
                    bad.Add($"cnt={kv.Value} {result.Vertices[u]}--{result.Vertices[v]}");
                }
            }

            details = string.Join(" | ", bad);
        }

        Assert.True(inv.Watertight, $"Expected watertight plate32, got WT={inv.Watertight} NM={inv.NonManifoldEdges} NV={inv.NonManifoldVerts} B={inv.BoundaryEdges} g={inv.Genus} V={result.Vertices.Length} F={result.Faces.Length} :: {details}");
        Assert.Equal(0, inv.NonManifoldEdges);
        Assert.Equal(0, inv.BoundaryEdges);
        Assert.Equal(32, inv.Genus);
    }

    [Fact]
    public void SingleSmallCylinderCut_OnBox_IsWatertightWithoutNudge()
    {
        var engine = new CsgBooleanEngine(_invariants);
        PolyMesh box = _primitives.CreateBox(10.0, 10.0, 0.5);
        PolyMesh cyl = _primitives.CreateCylinder(0.15, 1.0, segments: 32)
            .Transform(Transform3D.FromTranslation(new Vec3(-3.5, -1.5, 0.0)));

        PolyMesh result = engine.Apply(box, cyl, BoolOp.Difference);
        MeshInvariants inv = _invariants.Compute(result);
        Assert.True(inv.PassesStrictGate, $"WT={inv.Watertight} NM={inv.NonManifoldEdges} B={inv.BoundaryEdges} g={inv.Genus}");
        Assert.Equal(1, inv.Genus);
        Assert.False(BooleanApproximation.IsApproximate(result));
    }
}
