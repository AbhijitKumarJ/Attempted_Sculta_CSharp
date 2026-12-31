using System.Text.Json.Serialization;
using Sculta.Primitives.Math;

namespace Sculta.Primitives.Diagnostics;

public sealed record ClearanceReport(
    [property: JsonPropertyName("intersecting")] bool Intersecting,
    [property: JsonPropertyName("min_distance")] double MinDistance,
    [property: JsonPropertyName("closest_a")] Vec3 ClosestA,
    [property: JsonPropertyName("closest_b")] Vec3 ClosestB);

public sealed record SectionReport(
    [property: JsonPropertyName("z")] double Z,
    [property: JsonPropertyName("loops")] int Loops,
    [property: JsonPropertyName("area")] double Area,
    [property: JsonPropertyName("perimeter")] double Perimeter,
    [property: JsonPropertyName("min_x")] double MinX,
    [property: JsonPropertyName("min_y")] double MinY,
    [property: JsonPropertyName("max_x")] double MaxX,
    [property: JsonPropertyName("max_y")] double MaxY);

[JsonConverter(typeof(JsonStringEnumConverter<ClearanceSource>))]
public enum ClearanceSource : byte
{
    Analytic = 0,
    Mesh = 1
}

/// <summary>Opt-in coaxial analytic clearance report.</summary>
public sealed record AnalyticClearanceReport(
    [property: JsonPropertyName("source")] ClearanceSource Source,
    [property: JsonPropertyName("min_distance")] double MinDistance,
    [property: JsonPropertyName("intersecting")] bool Intersecting,
    [property: JsonPropertyName("flush_contact")] bool FlushContact,
    [property: JsonPropertyName("radius_diff")] double? RadiusDiff,
    [property: JsonPropertyName("axis_offset")] double? AxisOffset,
    [property: JsonPropertyName("bore_radius")] double? BoreRadius,
    [property: JsonPropertyName("shaft_radius")] double? ShaftRadius,
    [property: JsonPropertyName("closest_a")] Vec3 ClosestA,
    [property: JsonPropertyName("closest_b")] Vec3 ClosestB,
    [property: JsonPropertyName("aabb_gap")] Vec3 AabbGap);

/// <summary>Result of a stateless revolute (swing) or prismatic (slide) clearance sweep.</summary>
public sealed record SweepClearanceReport(
    [property: JsonPropertyName("min_clearance")] double MinClearance,
    [property: JsonPropertyName("colliding")] bool Colliding,
    [property: JsonPropertyName("worst_param")] double WorstParam,
    [property: JsonPropertyName("hit_point")] Vec3 HitPoint,
    [property: JsonPropertyName("samples_tested")] int SamplesTested);

/// <summary>Configuration for topology-preserving mesh healing and repair.</summary>
public sealed record RepairOptions(
    [property: JsonPropertyName("weld_tol")] double WeldTol = 0.0,
    [property: JsonPropertyName("fill_holes")] bool FillHoles = true,
    [property: JsonPropertyName("fix_winding")] bool FixWinding = true);

/// <summary>Structured summary of repairs performed on a mesh.</summary>
public sealed record RepairReport(
    [property: JsonPropertyName("welded_verts")] int WeldedVerts,
    [property: JsonPropertyName("removed_degenerate_faces")] int RemovedDegenerateFaces,
    [property: JsonPropertyName("removed_duplicate_faces")] int RemovedDuplicateFaces,
    [property: JsonPropertyName("split_t_junctions")] int SplitTJunctions,
    [property: JsonPropertyName("pruned_non_manifold_faces")] int PrunedNonManifoldFaces,
    [property: JsonPropertyName("flipped_faces")] int FlippedFaces,
    [property: JsonPropertyName("holes_filled")] int HolesFilled,
    [property: JsonPropertyName("fill_triangles")] int FillTriangles,
    [property: JsonPropertyName("watertight_before")] bool WatertightBefore,
    [property: JsonPropertyName("watertight_after")] bool WatertightAfter,
    [property: JsonPropertyName("non_manifold_before")] int NonManifoldBefore,
    [property: JsonPropertyName("non_manifold_after")] int NonManifoldAfter,
    [property: JsonPropertyName("boundary_before")] int BoundaryBefore,
    [property: JsonPropertyName("boundary_after")] int BoundaryAfter);
