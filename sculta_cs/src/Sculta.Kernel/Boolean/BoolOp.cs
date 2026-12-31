namespace Sculta.Kernel.Boolean;

/// <summary>Boolean operation applied between a target solid and a tool solid.</summary>
public enum BoolOp : byte
{
    Union = 0,
    Difference = 1,
    Intersection = 2
}
