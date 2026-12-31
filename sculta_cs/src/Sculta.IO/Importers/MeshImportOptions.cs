using Sculta.Primitives.Units;

namespace Sculta.IO.Importers;

public sealed record MeshImportOptions(
    bool? Yup = null,
    LengthUnit TargetUnit = LengthUnit.Meter,
    bool WeldVertices = true,
    bool RepairOutwardWinding = true,
    uint OpId = 0)
{
    public static MeshImportOptions Default { get; } = new();
}

