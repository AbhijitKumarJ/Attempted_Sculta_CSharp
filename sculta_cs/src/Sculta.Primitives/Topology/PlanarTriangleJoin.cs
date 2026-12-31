namespace Sculta.Primitives.Topology;

/// <summary>
/// Policy for merging adjacent coplanar triangles into polygons when cleaning meshes.
/// </summary>
public enum PlanarTriangleJoin : byte
{
    /// <summary>Keep triangles separate.</summary>
    None = 0,
    /// <summary>Merge pairs of coplanar triangles into convex quads where valid.</summary>
    Quads = 1,
    /// <summary>Merge arbitrary coplanar regions into convex n-gons.</summary>
    Polygons = 2
}
