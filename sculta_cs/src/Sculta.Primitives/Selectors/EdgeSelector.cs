namespace Sculta.Primitives.Selectors;

/// <summary>
/// Closed semantic edge selector. Resolution depends on half-edge adjacency,
/// dihedral angles, and face tags, never on edge indices.
/// </summary>
public abstract record EdgeSelector
{
    private protected EdgeSelector() { }

    public sealed record All : EdgeSelector;

    /// <summary>Edges whose direction is parallel to world Z within tolerance.</summary>
    public sealed record Vertical : EdgeSelector;

    /// <summary>Edges lying in a horizontal plane (perpendicular to world Z).</summary>
    public sealed record Horizontal : EdgeSelector;

    /// <summary>Edges on the boundary between the top face and side faces.</summary>
    public sealed record TopRim : EdgeSelector;

    /// <summary>Edges on the boundary between the bottom face and side faces.</summary>
    public sealed record BottomRim : EdgeSelector;

    /// <summary>Edges on the silhouette joining any cap face to a side face.</summary>
    public sealed record OuterRim : EdgeSelector;

    /// <summary>Edges whose dihedral angle is at least <paramref name="MinDihedralDegrees"/>.</summary>
    public sealed record Sharp(double MinDihedralDegrees = 30.0) : EdgeSelector;

    /// <summary>Edges incident to exactly one face.</summary>
    public sealed record Boundary : EdgeSelector;

    public sealed record Tag(string Name) : EdgeSelector;

    /// <summary>Edges shared by a face with <paramref name="FirstTag"/> and one with <paramref name="SecondTag"/>.</summary>
    public sealed record BetweenTags(string FirstTag, string SecondTag) : EdgeSelector;

    /// <summary>Edges created by the most recent operation (one last-op face, one older face).</summary>
    public sealed record Seam : EdgeSelector;

    /// <summary>Edges incident to at least one face matching the inner selector.</summary>
    public sealed record OnFaces(FaceSelector Inner) : EdgeSelector;

    /// <summary>Edges with one incident face matching <paramref name="First"/> and one matching <paramref name="Second"/>.</summary>
    public sealed record Between(FaceSelector First, FaceSelector Second) : EdgeSelector;

    public sealed record And(EdgeSelector LeftOperand, EdgeSelector RightOperand) : EdgeSelector;
    public sealed record Or(EdgeSelector LeftOperand, EdgeSelector RightOperand) : EdgeSelector;
    public sealed record Not(EdgeSelector Inner) : EdgeSelector;
}
