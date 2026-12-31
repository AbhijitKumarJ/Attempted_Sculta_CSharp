using Sculta.Primitives.Materials;
using Sculta.Primitives.Math;
using Sculta.Primitives.Rendering;
using Sculta.Primitives.Selectors;
using Sculta.Primitives.Topology;

namespace Sculta.Kernel.Operations;

/// <summary>
/// Semantic mesh modifiers. Implementations are immutable facades over internal
/// workers; callers depend only on this interface.
/// </summary>
public interface IMeshOperationService
{
    PolyMesh Extrude(
        PolyMesh mesh,
        FaceSelector selector,
        double distance,
        Vec3? direction = null,
        uint opId = 0);

    PolyMesh Inset(
        PolyMesh mesh,
        FaceSelector selector,
        double amount,
        double depth = 0.0,
        uint opId = 0);

    BevelResult Bevel(
        PolyMesh mesh,
        EdgeSelector selector,
        double width,
        int segments = 1,
        uint opId = 0);

    PolyMesh SubdivideCatmullClark(
        PolyMesh mesh,
        int levels = 1,
        bool preserveCreases = false,
        double creaseAngleDeg = 45.0,
        uint opId = 0);

    PolyMesh Shell(PolyMesh mesh, double thickness, bool openTop = true, uint opId = 0);

    PolyMesh Solidify(
        PolyMesh mesh,
        double thickness,
        double offset = -1.0,
        bool openTop = false,
        uint opId = 0);

    PolyMesh Mirror(PolyMesh mesh, Axis axis, bool unionWithOriginal = true, uint opId = 0);

    PolyMesh PatternLinear(
        PolyMesh mesh,
        int count,
        Vec3 step,
        bool unionOverlapping = true,
        int maxFaces = 0,
        uint opId = 0);

    PolyMesh PatternRadial(
        PolyMesh mesh,
        int count,
        double radius = 0.0,
        Axis axis = Axis.Z,
        bool unionOverlapping = true,
        int maxFaces = 0,
        uint opId = 0);

    PolyMesh Align(PolyMesh mesh, Axis axis, AlignMode mode, double targetValue);

    PolyMesh AlignZ0(PolyMesh mesh, double z0 = 0.0);

    PolyMesh PlaceOn(PolyMesh mesh, PolyMesh baseMesh, double gap = 0.0);

    /// <summary>
    /// Assigns a PBR material to every face matched by <paramref name="selector"/>
    /// (or to every face when it is null), reusing an identical existing palette
    /// entry when possible.
    /// </summary>
    PolyMesh ApplyMaterial(PolyMesh mesh, MaterialDescriptor material, FaceSelector? selector = null);

    /// <summary>Sets the auto-smooth threshold used for display normals.</summary>
    PolyMesh SmoothNormals(PolyMesh mesh, double angleDeg = 35.0, bool weighted = true);

    /// <summary>Disables auto-smoothing so every face renders with a flat normal.</summary>
    PolyMesh FlatNormals(PolyMesh mesh);

    /// <summary>Attaches a tangent-generation directive for glTF export.</summary>
    PolyMesh Tangents(PolyMesh mesh, TangentMode mode, uint opId = 0);

    /// <summary>Bakes per-corner display colours for glTF <c>COLOR_0</c> export.</summary>
    PolyMesh VColor(PolyMesh mesh, VColorParams parameters, uint opId = 0);

    /// <summary>Adds or replaces a named decal anchor frame.</summary>
    PolyMesh AddDecalAnchor(PolyMesh mesh, DecalAnchor anchor, uint opId = 0);

    /// <summary>Sets the export pivot of one part.</summary>
    PolyMesh SetPivot(PolyMesh mesh, Pivot pivot);
}
