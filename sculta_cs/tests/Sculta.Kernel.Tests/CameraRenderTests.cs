using System;
using System.Buffers.Binary;
using Sculta.Kernel.Primitives;
using Sculta.Kernel.Rendering;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Kernel.Tests;

public sealed class CameraRenderTests
{
    private readonly PrimitiveFactory _primitives = new();
    private readonly SoftwareRenderer _renderer = new();

    [Fact]
    public void RenderCameraPng_SupportsOrthoAndPerspectiveWithExactDimensions()
    {
        PolyMesh box = _primitives.CreateBox(2.0, 2.0, 2.0);
        var ortho = new CameraFrame(
            Eye: new Vec3(4, -4, 3),
            Target: Vec3.Zero,
            Up: Vec3.UnitZ,
            Width: 160,
            Height: 120,
            OrthoHeight: 4.0);
        byte[] orthoPng = _renderer.RenderCameraPng(box, ortho, transparent: false);
        AssertPngHeader(orthoPng, 160, 120, expectedColorType: 2);

        var persp = new CameraFrame(
            Eye: new Vec3(4, -4, 3),
            Target: Vec3.Zero,
            Up: Vec3.UnitZ,
            Width: 160,
            Height: 120,
            FovYDegrees: 50.0);
        byte[] perspPng = _renderer.RenderCameraPng(box, persp, transparent: true);
        AssertPngHeader(perspPng, 160, 120, expectedColorType: 6);
        Assert.Equal(perspPng, _renderer.RenderCameraPng(box, persp, transparent: true));
    }

    [Fact]
    public void RenderCameraPng_ClipsNearPlaneWithoutThrowing()
    {
        PolyMesh box = _primitives.CreateBox(4.0, 4.0, 4.0);
        var inside = new CameraFrame(
            Eye: new Vec3(0, -1.0, 0),
            Target: new Vec3(0, 5.0, 0),
            Up: Vec3.UnitZ,
            Width: 128,
            Height: 128,
            FovYDegrees: 75.0);
        byte[] png = _renderer.RenderCameraPng(box, inside, transparent: true);
        AssertPngHeader(png, 128, 128, expectedColorType: 6);
    }

    [Fact]
    public void RenderViewPng_TransparentAndNoLabelsAndAlternateIso_EmitValidPng()
    {
        PolyMesh box = _primitives.CreateBox(2.0, 1.5, 1.0);
        var opts = new PreviewOptions(Transparent: true, Labels: false, AlternateIso: true);
        byte[] png = _renderer.RenderViewPng(box, RenderView.Iso, 256, opts);
        AssertPngHeader(png, 256, 256, expectedColorType: 6);
    }

    [Fact]
    public void CameraFrame_RejectsInvalidBoundsAndProjectionModes()
    {
        PolyMesh box = _primitives.CreateBox(1, 1, 1);
        Assert.Throws<ArgumentException>(() => _renderer.RenderCameraPng(
            box,
            new CameraFrame(new Vec3(3, 0, 0), Vec3.Zero, Vec3.UnitZ, 0, 64, OrthoHeight: 2.0)));
        Assert.Throws<ArgumentException>(() => _renderer.RenderCameraPng(
            box,
            new CameraFrame(new Vec3(3, 0, 0), Vec3.Zero, Vec3.UnitZ, 2049, 64, OrthoHeight: 2.0)));
        Assert.Throws<ArgumentException>(() => _renderer.RenderCameraPng(
            box,
            new CameraFrame(new Vec3(3, 0, 0), Vec3.Zero, Vec3.UnitZ, 64, 64, OrthoHeight: 2.0, FovYDegrees: 45.0)));
        Assert.Throws<ArgumentException>(() => _renderer.RenderCameraPng(
            box,
            new CameraFrame(new Vec3(3, 0, 0), Vec3.Zero, Vec3.UnitZ, 64, 64)));
        Assert.Throws<ArgumentException>(() => _renderer.RenderCameraPng(
            box,
            new CameraFrame(new Vec3(3, 0, 0), Vec3.Zero, Vec3.UnitZ, 64, 64, FovYDegrees: 180.0)));
    }

    private static void AssertPngHeader(byte[] png, int width, int height, byte expectedColorType)
    {
        Assert.True(png.Length > 33);
        Assert.Equal((byte)137, png[0]);
        Assert.Equal((byte)'P', png[1]);
        Assert.Equal((byte)'N', png[2]);
        Assert.Equal((byte)'G', png[3]);
        Assert.Equal((uint)width, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal((uint)height, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4)));
        Assert.Equal(expectedColorType, png[25]);
    }
}
