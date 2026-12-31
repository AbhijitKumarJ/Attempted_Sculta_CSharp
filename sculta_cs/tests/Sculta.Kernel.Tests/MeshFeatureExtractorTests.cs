using System;
using Sculta.Kernel.Features;
using Sculta.Kernel.Primitives;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class MeshFeatureExtractorTests
{
    private readonly MeshFeatureExtractor _extractor = new();
    private readonly PrimitiveFactory _factory = new();

    [Fact]
    public void Box_Reports_Six_Planes_And_Full_Symmetry()
    {
        MeshFeatures features = _extractor.Extract(_factory.CreateBox(4, 2, 0.4));

        Assert.Equal(6, features.Planes.Count);
        Assert.Empty(features.Cylinders);
        Assert.All(features.Symmetry, s => Assert.True(s));
        Assert.Equal([4.0, 2.0, 0.4], features.Size);
        Assert.NotNull(features.WallThickness);
        Assert.Equal(0.4, features.WallThickness!.Min, 3);
        Assert.True(features.WallThickness.Min <= features.WallThickness.P01);
        Assert.True(features.WallThickness.P01 <= features.WallThickness.Median);
        Assert.Contains("wall_p01=", features.Summary("box", Sculta.Primitives.Units.LengthUnit.Meter), StringComparison.Ordinal);
    }

    [Fact]
    public void Pipe_Reports_Annular_Planes_And_A_Bore()
    {
        MeshFeatures features = _extractor.Extract(_factory.CreatePipe(1.0, 0.75, 2.0, 32));

        Assert.True(features.Planes.Count >= 2);
        Assert.Contains(features.Cylinders, c => c.Kind == "bore" && c.AxisLabel == "+z");
        CylindricalFeature bore = Assert.Single(features.Cylinders, c => c.Kind == "bore");
        Assert.Equal(0.75, bore.Radius, 2);
        Assert.Equal(2.0, bore.Height, 2);
    }

    [Fact]
    public void Extraction_Is_Deterministic_And_Empty_Is_Safe()
    {
        PolyMesh box = _factory.CreateBox(1, 1, 1);
        MeshFeatures first = _extractor.Extract(box);
        MeshFeatures second = _extractor.Extract(box);
        Assert.Equal(first.Summary("box", Sculta.Primitives.Units.LengthUnit.Meter),
            second.Summary("box", Sculta.Primitives.Units.LengthUnit.Meter));
        Assert.Equal(6, second.Planes.Count);
        Assert.Equal(first.WallThickness!.Min, second.WallThickness!.Min, 12);

        MeshFeatures empty = _extractor.Extract(PolyMesh.Empty);
        Assert.Empty(empty.Planes);
        Assert.Empty(empty.Cylinders);
        Assert.Null(empty.WallThickness);
    }
}
