namespace Sculta.Primitives.Topology;

/// <summary>
/// Fingerprint-keyed proof cache. A certificate is valid only for the exact
/// geometry it was stamped on; any vertex or face-index change invalidates it.
/// Tags, op ids, materials and UVs intentionally do not affect the fingerprint.
/// </summary>
public sealed record MeshCertificate(
    ulong Fingerprint,
    bool SelfIntersectionFree,
    bool Manifold)
{
    public bool IsValidFor(PolyMesh mesh) => mesh is not null && mesh.GeometryFingerprint == Fingerprint;
}
