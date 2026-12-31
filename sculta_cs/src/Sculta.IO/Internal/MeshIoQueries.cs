using Sculta.Primitives.Topology;

namespace Sculta.IO.Internal;

/// <summary>Small immutable-mesh queries shared by the import/export stack.</summary>
internal static class MeshIoQueries
{
    /// <summary>True when at least one face carries a complete per-corner UV set.</summary>
    public static bool HasUvs(PolyMesh mesh)
    {
        for (int i = 0; i < mesh.Faces.Length; i++)
        {
            if (mesh.Faces[i].HasUvs)
            {
                return true;
            }
        }

        return false;
    }
}
