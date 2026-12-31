namespace Sculta.Kernel.Operations;

/// <summary>Which side of a mesh's bounding box an alignment targets.</summary>
public enum AlignMode : byte
{
    Min = 0,
    Center = 1,
    Max = 2
}
