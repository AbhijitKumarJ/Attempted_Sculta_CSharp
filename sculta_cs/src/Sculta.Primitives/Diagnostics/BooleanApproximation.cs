using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Primitives.Topology;

namespace Sculta.Primitives.Diagnostics;

/// <summary>
/// Stable machine-readable marker for a Boolean that succeeded only after the
/// tool was shifted. Mirrors the upstream Rust <c>BOOLEAN_APPROXIMATE_CODE</c>.
/// The displacement is not an error bound: output error can be larger and
/// contact or topology may change.
/// </summary>
public static class BooleanApproximation
{
    public const string Code = "SCULTA_BOOLEAN_APPROXIMATE";

    /// <summary>Face tag used to carry the scene-history flag through operations.</summary>
    public const string Tag = "boolean_approximate";

    public const string LintMessage =
        "A Boolean used a shifted tool. Its displacement does not bound the output error.";

    public const string SceneWarning =
        Code + ": scene history includes a Boolean with a shifted tool. Individual affected parts are unknown.";

    public static string Warning(double? displacement)
    {
        string distance = displacement is { } d && double.IsFinite(d) && d >= 0.0
            ? d.ToString("e9", CultureInfo.InvariantCulture)
            : "unknown";

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{Code}: Boolean used a shifted tool. Maximum measured vertex displacement={distance} model units. Output error can be larger, and contact or topology may change.");
    }

    public static bool IsApproximate(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return mesh.BooleanApproximate;
    }

    public static bool AnyApproximate(IEnumerable<PolyMesh> meshes)
    {
        ArgumentNullException.ThrowIfNull(meshes);
        foreach (PolyMesh mesh in meshes)
        {
            if (IsApproximate(mesh))
            {
                return true;
            }
        }

        return false;
    }
}
