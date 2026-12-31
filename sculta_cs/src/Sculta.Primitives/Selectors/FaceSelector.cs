using Sculta.Primitives.Math;

namespace Sculta.Primitives.Selectors;

/// <summary>
/// Closed semantic face selector. Variants resolve against mesh geometry,
/// lineage tags, and adjacency rather than stable integer face indices.
/// </summary>
public abstract record FaceSelector
{
    private protected FaceSelector() { }

    /// <summary>Every face.</summary>
    public sealed record All : FaceSelector;

    public sealed record Top : FaceSelector;
    public sealed record Bottom : FaceSelector;
    public sealed record Front : FaceSelector;
    public sealed record Back : FaceSelector;
    public sealed record Left : FaceSelector;
    public sealed record Right : FaceSelector;
    public sealed record Sides : FaceSelector;

    /// <summary>Faces whose normal is within <paramref name="ToleranceDegrees"/> of <paramref name="Direction"/>.</summary>
    public sealed record Normal(Vec3 Direction, double ToleranceDegrees = 15.0) : FaceSelector;

    public sealed record Tag(string Name) : FaceSelector;
    public sealed record Op(uint OpId) : FaceSelector;

    public sealed record MaxZ : FaceSelector;
    public sealed record MinZ : FaceSelector;
    public sealed record MaxX : FaceSelector;
    public sealed record MinX : FaceSelector;
    public sealed record MaxY : FaceSelector;
    public sealed record MinY : FaceSelector;

    public sealed record CoordGreaterThan(Axis Axis, double Value) : FaceSelector;
    public sealed record CoordLessThan(Axis Axis, double Value) : FaceSelector;

    // Operand names cannot be Left/Right: those would collide with the sibling
    // direction variants during record member lookup.
    public sealed record And(FaceSelector LeftOperand, FaceSelector RightOperand) : FaceSelector;
    public sealed record Or(FaceSelector LeftOperand, FaceSelector RightOperand) : FaceSelector;
    public sealed record Not(FaceSelector Inner) : FaceSelector;
}
