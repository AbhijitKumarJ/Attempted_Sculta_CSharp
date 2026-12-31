namespace Sculta.Kernel.Policies;

/// <summary>
/// Twelve input features describing an instance cluster for the scene packing
/// micro-policy.
/// </summary>
public readonly record struct ClusterPackFeatures(
    int InstanceCount,
    int FacesPerInstance,
    double SpatialSpreadRatio,
    double SameGroupFraction,
    bool AllowGpuInstancing,
    bool PreserveNodeNames,
    bool HasNonUniformScale);
