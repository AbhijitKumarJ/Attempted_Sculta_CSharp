using System;
using System.Collections.Immutable;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Primitives;

/// <summary>Signed-volume helpers used to normalize generated winding.</summary>
internal static class MeshWinding
{
    /// <summary>Divergence-theorem volume of a closed fan-triangulated mesh.</summary>
    public static double SignedVolume(PolyMesh mesh)
    {
        double volume6 = 0.0;
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            ImmutableArray<int> verts = mesh.Faces[f].VertexIndices;
            if (verts.Length < 3)
            {
                continue;
            }

            Vec3 p0 = mesh.Vertices[verts[0]];
            for (int i = 1; i < verts.Length - 1; i++)
            {
                Vec3 p1 = mesh.Vertices[verts[i]];
                Vec3 p2 = mesh.Vertices[verts[i + 1]];
                volume6 += p0.Dot(p1.Cross(p2));
            }
        }

        return volume6 / 6.0;
    }

    /// <summary>
    /// Returns the same solid with reversed face winding when its signed volume
    /// is negative. Empty and open meshes are returned unchanged.
    /// </summary>
    public static PolyMesh EnsureOutward(PolyMesh mesh)
    {
        if (mesh.IsEmpty || SignedVolume(mesh) >= 0.0)
        {
            return mesh;
        }

        PolyMeshBuilder builder = PolyMeshBuilder.FromMesh(mesh);
        builder.ReverseAllFaces();
        return builder.Build();
    }
}
