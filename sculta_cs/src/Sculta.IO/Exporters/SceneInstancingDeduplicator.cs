using System;
using System.Collections.Generic;
using Sculta.IO.Internal;
using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.IO.Exporters;

internal sealed record DedupPrototype(
    int Id,
    PolyMesh Mesh,
    CanonicalBasis? Basis,
    double Diagonal,
    List<DedupInstance> Instances);

internal sealed record DedupInstance(
    string Name,
    string? GroupPath,
    TrsTransform Transform);

internal readonly record struct CanonicalBasis(
    int I0,
    int I1,
    int I2,
    int I3,
    double Inv00, double Inv01, double Inv02,
    double Inv10, double Inv11, double Inv12,
    double Inv20, double Inv21, double Inv22);

internal static class SceneInstancingDeduplicator
{
    public static List<DedupPrototype> Deduplicate(
        IReadOnlyList<SceneExportNode> nodes,
        bool enableDeduplication)
    {
        var prototypes = new List<DedupPrototype>(nodes.Count);
        var byReference = new Dictionary<PolyMesh, int>(ReferenceEqualityComparer.Instance);
        var bySignature = new Dictionary<ulong, List<int>>();

        for (int idx = 0; idx < nodes.Count; idx++)
        {
            SceneExportNode node = nodes[idx];
            PolyMesh mesh = node.Mesh;
            if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
            {
                continue;
            }

            TrsTransform explicitTrs = node.ExplicitTransform ?? TrsTransform.Identity;

            if (!enableDeduplication)
            {
                int id = prototypes.Count;
                var proto = new DedupPrototype(id, mesh, null, ComputeDiagonal(mesh), []);
                proto.Instances.Add(new DedupInstance(node.Name, node.GroupPath, explicitTrs));
                prototypes.Add(proto);
                continue;
            }

            // 1. O(1) reference-identity hit for explicit instances
            if (byReference.TryGetValue(mesh, out int refProtoId))
            {
                prototypes[refProtoId].Instances.Add(new DedupInstance(node.Name, node.GroupPath, explicitTrs));
                continue;
            }

            // 2. Signature bucket lookup + exact 4-point canonical basis TRS recovery
            ulong sig = ComputeMeshSignature(mesh);
            bool matched = false;
            if (bySignature.TryGetValue(sig, out List<int>? candidates))
            {
                for (int c = 0; c < candidates.Count; c++)
                {
                    DedupPrototype proto = prototypes[candidates[c]];
                    if (TrySolveTrs(proto, mesh, out TrsTransform recovered))
                    {
                        TrsTransform combined = node.ExplicitTransform is not null
                            ? TrsTransform.Compose(explicitTrs, recovered)
                            : recovered;
                        proto.Instances.Add(new DedupInstance(node.Name, node.GroupPath, combined));
                        matched = true;
                        break;
                    }
                }
            }

            if (!matched)
            {
                int id = prototypes.Count;
                CanonicalBasis? basis = SelectCanonicalBasis(mesh);
                double diag = ComputeDiagonal(mesh);
                var proto = new DedupPrototype(id, mesh, basis, diag, []);
                proto.Instances.Add(new DedupInstance(node.Name, node.GroupPath, explicitTrs));
                prototypes.Add(proto);

                byReference[mesh] = id;
                if (!bySignature.TryGetValue(sig, out List<int>? bucket))
                {
                    bucket = [];
                    bySignature[sig] = bucket;
                }

                bucket.Add(id);
            }
        }

        return prototypes;
    }

    /// <summary>
    /// Partitions a wide instance cloud into up to 8 non-empty 2x2x2 octant cells
    /// around the instance translation midpoint for tight frustum culling.
    /// </summary>
    public static List<List<DedupInstance>> PartitionSpatialCells(IReadOnlyList<DedupInstance> instances)
    {
        if (instances.Count == 0)
        {
            return [];
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;

        for (int i = 0; i < instances.Count; i++)
        {
            Vec3 t = instances[i].Transform.Translation;
            if (t.X < minX) minX = t.X;
            if (t.Y < minY) minY = t.Y;
            if (t.Z < minZ) minZ = t.Z;
            if (t.X > maxX) maxX = t.X;
            if (t.Y > maxY) maxY = t.Y;
            if (t.Z > maxZ) maxZ = t.Z;
        }

        double midX = 0.5 * (minX + maxX);
        double midY = 0.5 * (minY + maxY);
        double midZ = 0.5 * (minZ + maxZ);

        var octants = new List<DedupInstance>[8];
        for (int i = 0; i < 8; i++)
        {
            octants[i] = [];
        }

        for (int i = 0; i < instances.Count; i++)
        {
            Vec3 t = instances[i].Transform.Translation;
            int cell = (t.X >= midX ? 1 : 0) | (t.Y >= midY ? 2 : 0) | (t.Z >= midZ ? 4 : 0);
            octants[cell].Add(instances[i]);
        }

        var result = new List<List<DedupInstance>>(8);
        for (int i = 0; i < 8; i++)
        {
            if (octants[i].Count > 0)
            {
                result.Add(octants[i]);
            }
        }

        return result;
    }

    public static double ComputeSpatialSpreadRatio(DedupPrototype proto)
    {
        if (proto.Instances.Count <= 1)
        {
            return 0.0;
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;

        for (int i = 0; i < proto.Instances.Count; i++)
        {
            Vec3 t = proto.Instances[i].Transform.Translation;
            if (t.X < minX) minX = t.X;
            if (t.Y < minY) minY = t.Y;
            if (t.Z < minZ) minZ = t.Z;
            if (t.X > maxX) maxX = t.X;
            if (t.Y > maxY) maxY = t.Y;
            if (t.Z > maxZ) maxZ = t.Z;
        }

        double dx = maxX - minX;
        double dy = maxY - minY;
        double dz = maxZ - minZ;
        double cloudDiag = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        return cloudDiag / Math.Max(proto.Diagonal, 1e-6);
    }

    private static double ComputeDiagonal(PolyMesh mesh)
    {
        Aabb bb = mesh.Bounds;
        if (!bb.IsValid)
        {
            return 1.0;
        }

        Vec3 d = bb.Max - bb.Min;
        return Math.Max(d.Length, 1e-6);
    }

    private static ulong ComputeMeshSignature(PolyMesh mesh)
    {
        // Deterministic FNV-1a 64-bit hash over topology, materials, smoothing, and UV presence
        const ulong fnvOffset = 14695981039346656037UL;
        const ulong fnvPrime = 1099511628211UL;

        ulong h = fnvOffset;
        Mix(ref h, (ulong)mesh.Vertices.Length);
        Mix(ref h, (ulong)mesh.Faces.Length);
        Mix(ref h, (ulong)mesh.Materials.Length);
        Mix(ref h, MeshIoQueries.HasUvs(mesh) ? 1UL : 0UL);

        for (int i = 0; i < mesh.Materials.Length; i++)
        {
            MaterialDescriptor m = mesh.Materials[i];
            MixString(ref h, m.Name);
            MixFloat(ref h, m.Color.R);
            MixFloat(ref h, m.Color.G);
            MixFloat(ref h, m.Color.B);
            MixFloat(ref h, m.Color.A);
            MixFloat(ref h, m.Metallic);
            MixFloat(ref h, m.Roughness);
            MixFloat(ref h, m.Emissive.R);
            MixFloat(ref h, m.Emissive.G);
            MixFloat(ref h, m.Emissive.B);
            MixFloat(ref h, m.EmissiveStrength);
            MixFloat(ref h, m.Transmission);
            MixFloat(ref h, m.Ior);
            Mix(ref h, m.DoubleSided ? 1UL : 0UL);
        }

        for (int fi = 0; fi < mesh.Faces.Length; fi++)
        {
            Face face = mesh.Faces[fi];
            Mix(ref h, (ulong)face.VertexIndices.Length);
            Mix(ref h, (ulong)face.MaterialId);
            for (int k = 0; k < face.VertexIndices.Length; k++)
            {
                Mix(ref h, (ulong)face.VertexIndices[k]);
            }
        }

        return h;

        static void Mix(ref ulong hash, ulong val)
        {
            hash ^= val;
            hash *= fnvPrime;
        }

        static void MixFloat(ref ulong hash, float f) =>
            Mix(ref hash, (ulong)BitConverter.SingleToInt32Bits(MathF.Round(f * 1e4f) / 1e4f));

        static void MixString(ref ulong hash, string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                Mix(ref hash, s[i]);
            }
        }
    }

    private static bool TopologyAndMaterialsMatch(PolyMesh a, PolyMesh b)
    {
        if (a.Vertices.Length != b.Vertices.Length ||
            a.Faces.Length != b.Faces.Length ||
            a.Materials.Length != b.Materials.Length ||
            MeshIoQueries.HasUvs(a) != MeshIoQueries.HasUvs(b))
        {
            return false;
        }

        for (int i = 0; i < a.Materials.Length; i++)
        {
            MaterialDescriptor ma = a.Materials[i];
            MaterialDescriptor mb = b.Materials[i];
            if (!string.Equals(ma.Name, mb.Name, StringComparison.Ordinal) ||
                MathF.Abs(ma.Color.R - mb.Color.R) > 1e-4f ||
                MathF.Abs(ma.Color.G - mb.Color.G) > 1e-4f ||
                MathF.Abs(ma.Color.B - mb.Color.B) > 1e-4f ||
                MathF.Abs(ma.Color.A - mb.Color.A) > 1e-4f ||
                MathF.Abs(ma.Metallic - mb.Metallic) > 1e-4f ||
                MathF.Abs(ma.Roughness - mb.Roughness) > 1e-4f ||
                MathF.Abs(ma.Emissive.R - mb.Emissive.R) > 1e-4f ||
                MathF.Abs(ma.Emissive.G - mb.Emissive.G) > 1e-4f ||
                MathF.Abs(ma.Emissive.B - mb.Emissive.B) > 1e-4f ||
                MathF.Abs(ma.EmissiveStrength - mb.EmissiveStrength) > 1e-4f ||
                MathF.Abs(ma.Transmission - mb.Transmission) > 1e-4f ||
                MathF.Abs(ma.Ior - mb.Ior) > 1e-4f ||
                ma.DoubleSided != mb.DoubleSided)
            {
                return false;
            }
        }

        for (int fi = 0; fi < a.Faces.Length; fi++)
        {
            Face fa = a.Faces[fi];
            Face fb = b.Faces[fi];
            if (fa.MaterialId != fb.MaterialId ||
                fa.VertexIndices.Length != fb.VertexIndices.Length)
            {
                return false;
            }

            for (int k = 0; k < fa.VertexIndices.Length; k++)
            {
                if (fa.VertexIndices[k] != fb.VertexIndices[k])
                {
                    return false;
                }
            }

            if (MeshIoQueries.HasUvs(a))
            {
                if (fa.Uvs.Length != fb.Uvs.Length)
                {
                    return false;
                }

                for (int k = 0; k < fa.Uvs.Length; k++)
                {
                    if (Math.Abs(fa.Uvs[k].U - fb.Uvs[k].U) > 1e-4 ||
                        Math.Abs(fa.Uvs[k].V - fb.Uvs[k].V) > 1e-4)
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static CanonicalBasis? SelectCanonicalBasis(PolyMesh mesh)
    {
        IReadOnlyList<Vec3> verts = mesh.Vertices;
        if (verts.Count < 4)
        {
            return null;
        }

        int i0 = 0;
        Vec3 p0 = verts[i0];

        int i1 = -1;
        double bestDistSq = 0.0;
        for (int i = 1; i < verts.Count; i++)
        {
            double d2 = (verts[i] - p0).LengthSquared;
            if (d2 > bestDistSq * 1.01)
            {
                bestDistSq = d2;
                i1 = i;
            }
        }

        if (i1 < 0 || bestDistSq < 1e-18)
        {
            return null;
        }

        Vec3 e1 = verts[i1] - p0;
        int i2 = -1;
        double bestAreaSq = 0.0;
        for (int i = 1; i < verts.Count; i++)
        {
            if (i == i1) continue;
            double areaSq = e1.Cross(verts[i] - p0).LengthSquared;
            if (areaSq > bestAreaSq * 1.01)
            {
                bestAreaSq = areaSq;
                i2 = i;
            }
        }

        if (i2 < 0 || bestAreaSq < 1e-24)
        {
            return null;
        }

        Vec3 e2 = verts[i2] - p0;
        Vec3 n12 = e1.Cross(e2);
        int i3 = -1;
        double bestVol = 0.0;
        for (int i = 1; i < verts.Count; i++)
        {
            if (i == i1 || i == i2) continue;
            double vol = Math.Abs(n12.Dot(verts[i] - p0));
            if (vol > bestVol * 1.01)
            {
                bestVol = vol;
                i3 = i;
            }
        }

        if (i3 < 0 || bestVol < 1e-24)
        {
            return null;
        }

        Vec3 e3 = verts[i3] - p0;
        // Matrix A has columns [e1, e2, e3]
        double a00 = e1.X, a01 = e2.X, a02 = e3.X;
        double a10 = e1.Y, a11 = e2.Y, a12 = e3.Y;
        double a20 = e1.Z, a21 = e2.Z, a22 = e3.Z;

        double c00 = a11 * a22 - a12 * a21;
        double c01 = -(a10 * a22 - a12 * a20);
        double c02 = a10 * a21 - a11 * a20;
        double c10 = -(a01 * a22 - a02 * a21);
        double c11 = a00 * a22 - a02 * a20;
        double c12 = -(a00 * a21 - a01 * a20);
        double c20 = a01 * a12 - a02 * a11;
        double c21 = -(a00 * a12 - a02 * a10);
        double c22 = a00 * a11 - a01 * a10;

        double det = a00 * c00 + a01 * c01 + a02 * c02;
        if (Math.Abs(det) < 1e-24)
        {
            return null;
        }

        double invDet = 1.0 / det;
        // Inverse is adjugate (cofactor transpose) / det
        return new CanonicalBasis(
            i0, i1, i2, i3,
            c00 * invDet, c10 * invDet, c20 * invDet,
            c01 * invDet, c11 * invDet, c21 * invDet,
            c02 * invDet, c12 * invDet, c22 * invDet);
    }

    private static bool TrySolveTrs(DedupPrototype proto, PolyMesh candidate, out TrsTransform trs)
    {
        trs = TrsTransform.Identity;
        if (!TopologyAndMaterialsMatch(proto.Mesh, candidate))
        {
            return false;
        }

        IReadOnlyList<Vec3> p = proto.Mesh.Vertices;
        IReadOnlyList<Vec3> q = candidate.Vertices;
        double tol = Math.Max(1e-4 * proto.Diagonal, 1e-7);
        double tolSq = tol * tol;

        // Fast path: pure translation check
        Vec3 pureT = q[0] - p[0];
        bool isPureTranslation = true;
        for (int i = 1; i < p.Count; i++)
        {
            Vec3 diff = (p[i] + pureT) - q[i];
            if (diff.LengthSquared > tolSq)
            {
                isPureTranslation = false;
                break;
            }
        }

        if (isPureTranslation)
        {
            trs = new TrsTransform(pureT, 0.0, 0.0, 0.0, 1.0, new Vec3(1.0, 1.0, 1.0));
            return true;
        }

        if (proto.Basis is not CanonicalBasis b)
        {
            return false;
        }

        Vec3 b1 = q[b.I1] - q[b.I0];
        Vec3 b2 = q[b.I2] - q[b.I0];
        Vec3 b3 = q[b.I3] - q[b.I0];

        // L = B * A^-1 (3x3)
        double l00 = b1.X * b.Inv00 + b2.X * b.Inv10 + b3.X * b.Inv20;
        double l01 = b1.X * b.Inv01 + b2.X * b.Inv11 + b3.X * b.Inv21;
        double l02 = b1.X * b.Inv02 + b2.X * b.Inv12 + b3.X * b.Inv22;

        double l10 = b1.Y * b.Inv00 + b2.Y * b.Inv10 + b3.Y * b.Inv20;
        double l11 = b1.Y * b.Inv01 + b2.Y * b.Inv11 + b3.Y * b.Inv21;
        double l12 = b1.Y * b.Inv02 + b2.Y * b.Inv12 + b3.Y * b.Inv22;

        double l20 = b1.Z * b.Inv00 + b2.Z * b.Inv10 + b3.Z * b.Inv20;
        double l21 = b1.Z * b.Inv01 + b2.Z * b.Inv11 + b3.Z * b.Inv21;
        double l22 = b1.Z * b.Inv02 + b2.Z * b.Inv12 + b3.Z * b.Inv22;

        // Reject mirror reflections (det < 0) and degenerate scales
        double detL =
            l00 * (l11 * l22 - l12 * l21) -
            l01 * (l10 * l22 - l12 * l20) +
            l02 * (l10 * l21 - l11 * l20);
        if (detL <= 1e-12 || !double.IsFinite(detL))
        {
            return false;
        }

        Vec3 c0 = new(l00, l10, l20);
        Vec3 c1 = new(l01, l11, l21);
        Vec3 c2 = new(l02, l12, l22);

        double sx = c0.Length;
        double sy = c1.Length;
        double sz = c2.Length;
        if (sx <= 1e-12 || sy <= 1e-12 || sz <= 1e-12)
        {
            return false;
        }

        Vec3 r0 = c0 * (1.0 / sx);
        Vec3 r1 = c1 * (1.0 / sy);
        Vec3 r2 = c2 * (1.0 / sz);

        // Verify R is a proper orthonormal rotation (rejects shear)
        if (Math.Abs(r0.Dot(r1)) > 1e-4 ||
            Math.Abs(r0.Dot(r2)) > 1e-4 ||
            Math.Abs(r1.Dot(r2)) > 1e-4)
        {
            return false;
        }

        double detR = r0.Dot(r1.Cross(r2));
        if (detR < 0.999)
        {
            return false;
        }

        // Gram-Schmidt polish to guarantee exact unit quaternion
        r0 = r0.Normalized();
        r1 = (r1 - r0 * r0.Dot(r1)).Normalized();
        r2 = r0.Cross(r1).Normalized();

        (double qx, double qy, double qz, double qw) = RotationMatrixToQuaternion(r0, r1, r2);
        Vec3 p0 = p[b.I0];
        Vec3 lp0 = new(
            l00 * p0.X + l01 * p0.Y + l02 * p0.Z,
            l10 * p0.X + l11 * p0.Y + l12 * p0.Z,
            l20 * p0.X + l21 * p0.Y + l22 * p0.Z);
        Vec3 t = q[b.I0] - lp0;

        var candidateTrs = new TrsTransform(t, qx, qy, qz, qw, new Vec3(sx, sy, sz));

        // Exhaustive vertex verification across all V vertices
        for (int i = 0; i < p.Count; i++)
        {
            Vec3 mapped = candidateTrs.Apply(p[i]);
            if ((mapped - q[i]).LengthSquared > tolSq)
            {
                return false;
            }
        }

        trs = candidateTrs;
        return true;
    }

    private static (double X, double Y, double Z, double W) RotationMatrixToQuaternion(Vec3 c0, Vec3 c1, Vec3 c2)
    {
        // Shepperd's method on matrix M = [c0, c1, c2]
        double m00 = c0.X, m01 = c1.X, m02 = c2.X;
        double m10 = c0.Y, m11 = c1.Y, m12 = c2.Y;
        double m20 = c0.Z, m21 = c1.Z, m22 = c2.Z;

        double trace = m00 + m11 + m22;
        double x, y, z, w;

        if (trace > 0.0)
        {
            double s = Math.Sqrt(trace + 1.0) * 2.0;
            w = 0.25 * s;
            x = (m21 - m12) / s;
            y = (m02 - m20) / s;
            z = (m10 - m01) / s;
        }
        else if (m00 > m11 && m00 > m22)
        {
            double s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2.0;
            w = (m21 - m12) / s;
            x = 0.25 * s;
            y = (m01 + m10) / s;
            z = (m02 + m20) / s;
        }
        else if (m11 > m22)
        {
            double s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2.0;
            w = (m02 - m20) / s;
            x = (m01 + m10) / s;
            y = 0.25 * s;
            z = (m12 + m21) / s;
        }
        else
        {
            double s = Math.Sqrt(1.0 + m22 - m00 - m11) * 2.0;
            w = (m10 - m01) / s;
            x = (m02 + m20) / s;
            y = (m12 + m21) / s;
            z = 0.25 * s;
        }

        double len = Math.Sqrt(x * x + y * y + z * z + w * w);
        if (len > 1e-15)
        {
            double inv = 1.0 / len;
            x *= inv;
            y *= inv;
            z *= inv;
            w *= inv;
        }

        // Canonical hemisphere (w >= 0) for deterministic serialization
        if (w < 0.0)
        {
            x = -x;
            y = -y;
            z = -z;
            w = -w;
        }

        return (x, y, z, w);
    }
}

