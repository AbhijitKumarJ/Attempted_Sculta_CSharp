using System.Collections.Generic;
using Sculta.Kernel.Rendering.Internal;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Kernel.Rendering;

/// <summary>Public facade over the pooled software rasterizer and SVG drafter.</summary>
public sealed partial class SoftwareRenderer : ISoftwareRenderer
{
    public byte[] RenderQuadPng(PolyMesh mesh, int size = 512) =>
        SoftwareQuadRasterizer.RenderView(mesh, RenderView.Quad, size, PreviewOptions.Default);

    public byte[] RenderViewPng(PolyMesh mesh, RenderView view = RenderView.Quad, int size = 512) =>
        SoftwareQuadRasterizer.RenderView(mesh, view, size, PreviewOptions.Default);

    public byte[] RenderViewPng(PolyMesh mesh, RenderView view, int size, PreviewOptions options) =>
        SoftwareQuadRasterizer.RenderView(mesh, view, size, options);

    public byte[] RenderScenePng(IReadOnlyList<PolyMesh> parts, RenderView view = RenderView.Quad, int size = 512) =>
        SoftwareQuadRasterizer.RenderSceneView(parts, view, size, PreviewOptions.Default);

    public byte[] RenderScenePng(IReadOnlyList<PolyMesh> parts, RenderView view, int size, PreviewOptions options) =>
        SoftwareQuadRasterizer.RenderSceneView(parts, view, size, options);

    public byte[] RenderCameraPng(PolyMesh mesh, CameraFrame camera, bool transparent = false) =>
        SoftwareQuadRasterizer.RenderCamera(mesh, camera, transparent);

    public byte[] RenderSceneCameraPng(IReadOnlyList<PolyMesh> parts, CameraFrame camera, bool transparent = false) =>
        SoftwareQuadRasterizer.RenderSceneCamera(parts, camera, transparent);

    public partial string RenderBlueprintSvg(PolyMesh mesh, string title = "Part", LengthUnit unit = LengthUnit.Meter);

    public partial string RenderSceneBlueprintSvg(IReadOnlyList<PolyMesh> parts, string title = "Scene", LengthUnit unit = LengthUnit.Meter);
}
