using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Sculta.Primitives.Diagnostics;

/// <summary>
/// Topological and geometric health report. Field names are the stable wire
/// contract shared by CLI, MCP, HTTP, and WASM surfaces.
/// </summary>
public sealed record MeshInvariants(
    [property: JsonPropertyName("verts")] int Verts,
    [property: JsonPropertyName("edges")] int Edges,
    [property: JsonPropertyName("faces")] int Faces,
    [property: JsonPropertyName("tris")] int Tris,
    [property: JsonPropertyName("watertight")] bool Watertight,
    [property: JsonPropertyName("non_manifold_edges")] int NonManifoldEdges,
    [property: JsonPropertyName("boundary_edges")] int BoundaryEdges,
    [property: JsonPropertyName("euler")] int Euler,
    [property: JsonPropertyName("genus")] int Genus,
    [property: JsonPropertyName("consistent_winding")] bool ConsistentWinding,
    [property: JsonPropertyName("degenerate_faces")] int DegenerateFaces,
    [property: JsonPropertyName("nan_verts")] int NanVerts,
    [property: JsonPropertyName("components")] int Components,
    [property: JsonPropertyName("signed_volume")] double SignedVolume,
    [property: JsonPropertyName("volume")] double Volume,
    [property: JsonPropertyName("surface_area")] double SurfaceArea,
    [property: JsonPropertyName("bbox_min")] double[] BboxMin,
    [property: JsonPropertyName("bbox_max")] double[] BboxMax,
    [property: JsonPropertyName("size")] double[] Size,
    [property: JsonPropertyName("tags")] SortedDictionary<string, int> Tags,
    [property: JsonPropertyName("non_manifold_verts")] int NonManifoldVerts = 0)
{
    [JsonIgnore]
    public bool PassesStrictGate =>
        Watertight &&
        NonManifoldEdges == 0 &&
        NonManifoldVerts == 0 &&
        BoundaryEdges == 0 &&
        ConsistentWinding &&
        NanVerts == 0 &&
        SignedVolume > 0.0 &&
        Volume > 1e-12;
}
