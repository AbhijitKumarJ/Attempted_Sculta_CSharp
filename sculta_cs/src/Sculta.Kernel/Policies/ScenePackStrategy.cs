namespace Sculta.Kernel.Policies;

/// <summary>Packing regime chosen for a scene cluster by the static int4 policy.</summary>
public enum ScenePackStrategy : byte
{
    Standalone = 0,
    DataInstance = 1,
    GpuInstance = 2,
    GpuInstanceSpatialCells = 3
}
