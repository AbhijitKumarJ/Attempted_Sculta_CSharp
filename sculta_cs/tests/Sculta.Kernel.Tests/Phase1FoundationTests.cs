using System;
using System.Collections.Generic;
using System.Text;
using Sculta.Kernel.Codecs;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Topology;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class Phase1FoundationTests
{
    [Fact]
    public void Vec3ScaledNormal_And_Pt2_MatchUpstreamSemantics()
    {
        var n = new Vec3(1.0, 1.0, 0.0).Normalized();
        Vec3 sn = n.ScaledNormal(new Vec3(2.0, 1.0, 1.0));
        Assert.Equal(1.0, sn.Length, 12);
        Assert.True(sn.Y > sn.X);

        var p = new Pt2(3.0, 4.0);
        Assert.Equal(5.0, p.Length, 12);
        Assert.Equal(new Pt2(-4.0, 3.0), p.Perp());
        Assert.Equal(25.0, p.Cross(new Pt2(0.0, 0.0)) + p.Dot(p), 12);
    }

    [Fact]
    public void BinaryCodecs_Base64RoundTrips()
    {
        byte[] sample = Encoding.UTF8.GetBytes("sculta-0.6.0-base64!");
        string b64 = BinaryCodecs.Base64Encode(sample);
        byte[] back = BinaryCodecs.Base64Decode(b64, 1024);
        Assert.Equal(sample, back);
        Assert.Equal(string.Empty, BinaryCodecs.Base64Encode([]));
    }

    [Fact]
    public void SoftInfluence_EdgesAndVolume_MatchSmoothstep()
    {
        var b = new PolyMeshBuilder();
        for (int x = 0; x < 3; x++)
        {
            b.AddVertex(new Vec3(x, 0.0, 0.0));
            b.AddVertex(new Vec3(x, 1.0, 0.0));
        }

        b.AddFace([0, 2, 3, 1], 1);
        b.AddFace([2, 4, 5, 3], 1);
        PolyMesh strip = b.Build();

        double[] wEdge = SoftInfluence.ComputeWeights(strip, [0, 1], 2.0, InfluenceDistance.Edges);
        Assert.Equal(1.0, wEdge[0], 12);
        Assert.Equal(0.5, wEdge[2], 12);
        Assert.Equal(0.0, wEdge[4], 12);

        double[] wVol = SoftInfluence.ComputeWeights(strip, [0], 2.0, InfluenceDistance.Volume);
        Assert.Equal(1.0, wVol[0], 12);
        Assert.Equal(0.5, wVol[1], 12);
        Assert.Equal(0.0, wVol[4], 12);
    }

    [Fact]
    public void BoxGridBuilder_Builds40V48QFrameAndSharpGrid()
    {
        PolyMesh box = new PrimitiveFactory().CreateBox(2.0, 2.0, 2.0);
        BoxFrame frame = BoxGridBuilder.BuildBoxFrame(box, 0.4);
        Assert.Equal(40, frame.Mesh.Vertices.Length);
        Assert.Equal(48, frame.Mesh.Faces.Length);
        Assert.Equal(48, frame.SourceFaces.Length);

        SharpBoxGrid grid = BoxGridBuilder.BuildSharpBoxGrid(box, depth: 2, fill: 0.7);
        Assert.True(grid.Mesh.Faces.Length > 6);
        Assert.Equal(grid.Mesh.Faces.Length, grid.SourceFaces.Length);
    }

    [Fact]
    public void WindingPlanner_EdgeFanSplitter_And_QuadRingCutter_WorkOnBox()
    {
        PolyMesh box = new PrimitiveFactory().CreateBox(2.0, 2.0, 2.0);
        var loops = new List<IReadOnlyList<int>>(box.Faces.Length);
        foreach (Face f in box.Faces)
        {
            loops.Add(f.VertexIndices);
        }

        WindingPlan plan = WindingPlanner.ComputeStrict(loops);
        Assert.Single(plan.Components);
        Assert.True(plan.Components[0].Closed);
        Assert.All(plan.Flip, flipped => Assert.False(flipped));

        Face f0 = box.Faces[0];
        QuadRingCut cut = QuadRingCutter.Cut(box, f0.VertexIndices[0], f0.VertexIndices[1], [0.25, 0.75]);
        Assert.Equal(6 + 8, cut.Mesh.Faces.Length);
        Assert.Equal(8, cut.Edges.Length);

        EdgeFanSplit split = EdgeFanSplitter.Split(box, [
            (f0.VertexIndices[0], f0.VertexIndices[1]),
            (f0.VertexIndices[1], f0.VertexIndices[2]),
        ]);
        Assert.True(split.Mesh.Vertices.Length > box.Vertices.Length);
        Assert.Equal(box.Faces.Length, split.Mesh.Faces.Length);
    }
}
