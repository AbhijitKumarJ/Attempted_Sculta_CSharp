using Sculta.IO.Exporters;
using Sculta.Primitives.Topology;

namespace Sculta.Application.State;

/// <summary>
/// Lightweight scene-graph instance sharing an immutable <see cref="PolyMesh"/>
/// prototype with a TRS transform.
/// </summary>
public sealed record SceneInstance(
    string Name,
    PolyMesh Mesh,
    TrsTransform Transform,
    string? GroupPath = null);
