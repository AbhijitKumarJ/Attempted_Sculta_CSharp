using System.Collections.Generic;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Kernel.Rendering;

/// <summary>
/// Zero-GPU deterministic rendering: studio PNG frames and dimensioned SVG
/// engineering blueprints.
/// </summary>
public interface ISoftwareRenderer
{
    byte[] RenderQuadPng(PolyMesh mesh, int size = 512);

    byte[] RenderViewPng(PolyMesh mesh, RenderView view = RenderView.Quad, int size = 512);

    byte[] RenderViewPng(PolyMesh mesh, RenderView view, int size, PreviewOptions options);

    byte[] RenderScenePng(IReadOnlyList<PolyMesh> parts, RenderView view = RenderView.Quad, int size = 512);

    byte[] RenderScenePng(IReadOnlyList<PolyMesh> parts, RenderView view, int size, PreviewOptions options);

    byte[] RenderCameraPng(PolyMesh mesh, CameraFrame camera, bool transparent = false);

    byte[] RenderSceneCameraPng(IReadOnlyList<PolyMesh> parts, CameraFrame camera, bool transparent = false);

    string RenderBlueprintSvg(PolyMesh mesh, string title = "Part", LengthUnit unit = LengthUnit.Meter);

    string RenderSceneBlueprintSvg(IReadOnlyList<PolyMesh> parts, string title = "Scene", LengthUnit unit = LengthUnit.Meter);
}
