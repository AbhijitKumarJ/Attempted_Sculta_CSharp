using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Uv;

/// <summary>Unwrapped mesh, its atlas statistics, and the selected policy arm.</summary>
public readonly record struct UvUnwrapResult(PolyMesh Mesh, UvStats Stats, int SelectedPolicyArm);
