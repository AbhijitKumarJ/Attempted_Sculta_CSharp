using System;
using System.Collections.Generic;
using System.Globalization;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Sculta.Primitives.Units;

namespace Sculta.Addons.Print.Units;

public enum UnitMode
{
    Auto,
    Meters,
    Millimeters,
}

public sealed record UnitScale(
    UnitMode RequestedMode,
    string SourceUnitLabel,
    double ScaleToMm,
    string? Warning);

public static class PrintUnitBridge
{
    /// <summary>
    /// Canonical length unit written inside exported file coordinates for a format extension.
    /// glTF 2.0 (<c>.glb</c>/<c>.gltf</c>) is metres by specification; slicer/CAD formats
    /// (<c>.3mf</c>/<c>.step</c>/<c>.stl</c>/<c>.obj</c>) are millimetres.
    /// </summary>
    public static string ExportFormatOutputUnit(string ext)
    {
        if (string.IsNullOrWhiteSpace(ext))
        {
            return "mm";
        }

        return ext.Trim().TrimStart('.').ToLowerInvariant() switch
        {
            "glb" or "gltf" => "m",
            _ => "mm",
        };
    }

    public static UnitMode ParseUnitMode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return UnitMode.Auto;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "auto" => UnitMode.Auto,
            "m" or "meter" or "meters" or "metre" or "metres" => UnitMode.Meters,
            "mm" or "millimeter" or "millimeters" or "millimetre" or "millimetres" => UnitMode.Millimeters,
            _ => throw PrintException.InvalidUnit($"Unsupported unit '{raw}' (expected auto, m, or mm)."),
        };
    }

    public static UnitScale ResolveScale(
        Aabb bounds,
        UnitMode mode,
        bool isFormaSource,
        LengthUnit? declaredSceneUnit = null)
    {
        ValidateBoundsFinite(bounds);
        Vec3 size = bounds.Size;
        double maxDim = Math.Max(size.X, Math.Max(size.Y, size.Z));

        if (mode == UnitMode.Meters)
        {
            return new UnitScale(mode, "m", 1000.0, null);
        }

        if (mode == UnitMode.Millimeters)
        {
            return new UnitScale(mode, "mm", 1.0, null);
        }

        // UnitMode.Auto
        if (isFormaSource)
        {
            // Respect explicit units("mm") / units("cm") / units("in") declared in the .sculta scene.
            if (declaredSceneUnit is not null && declaredSceneUnit.Value != LengthUnit.Meter)
            {
                double factor = declaredSceneUnit.Value.MetersPerUnit * 1000.0;
                return new UnitScale(mode, declaredSceneUnit.Value.ShortCode, factor, null);
            }

            string? warning = maxDim > 5.0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Auto unit inferred meters (1000x -> mm), but max dimension is {maxDim:F2}; pass --unit mm if coordinates are already in millimeters.")
                : null;
            return new UnitScale(mode, "m", 1000.0, warning);
        }

        // External meshes (.stl, .obj, .glb)
        if (maxDim >= 2.0)
        {
            return new UnitScale(mode, "mm", 1.0, null);
        }

        string extWarning = string.Create(
            CultureInfo.InvariantCulture,
            $"External mesh max dimension is {maxDim:F4} (< 2.0); auto unit inferred meters (1000x -> mm). Pass --unit mm to override.");
        return new UnitScale(mode, "m", 1000.0, extWarning);
    }

    public static PolyMesh ScaleMeshToMm(PolyMesh mesh, double scaleToMm)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        if (!double.IsFinite(scaleToMm) || scaleToMm <= 0.0)
        {
            throw PrintException.InvalidUnit(string.Create(
                CultureInfo.InvariantCulture,
                $"Scale factor must be positive and finite (got {scaleToMm})."));
        }

        if (mesh.Vertices.Length == 0 || mesh.Faces.Length == 0)
        {
            throw PrintException.InvalidMesh("Mesh contains no vertices or faces.");
        }

        if (Math.Abs(scaleToMm - 1.0) <= 1e-12)
        {
            ValidateMeshFinite(mesh);
            return mesh;
        }

        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            Vec3 v = mesh.Vertices[i];
            double x = v.X * scaleToMm;
            double y = v.Y * scaleToMm;
            double z = v.Z * scaleToMm;

            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) ||
                Math.Abs(x) > 1e7 || Math.Abs(y) > 1e7 || Math.Abs(z) > 1e7)
            {
                throw PrintException.InvalidMesh(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Vertex {i} overflowed or became non-finite after scaling by {scaleToMm}."));
            }
        }

        return mesh.Transform(Transform3D.FromScale(scaleToMm, scaleToMm, scaleToMm));
    }

    public static SortedDictionary<string, PolyMesh> ScalePartsToMm(
        IReadOnlyDictionary<string, PolyMesh> parts,
        double scaleToMm)
    {
        ArgumentNullException.ThrowIfNull(parts);

        var scaled = new SortedDictionary<string, PolyMesh>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, PolyMesh> kv in parts)
        {
            scaled[kv.Key] = ScaleMeshToMm(kv.Value, scaleToMm);
        }

        return scaled;
    }

    public static void ValidateBoundsFinite(Aabb bounds)
    {
        if (!double.IsFinite(bounds.Min.X) || !double.IsFinite(bounds.Min.Y) || !double.IsFinite(bounds.Min.Z) ||
            !double.IsFinite(bounds.Max.X) || !double.IsFinite(bounds.Max.Y) || !double.IsFinite(bounds.Max.Z) ||
            bounds.Min.X > bounds.Max.X || bounds.Min.Y > bounds.Max.Y || bounds.Min.Z > bounds.Max.Z)
        {
            throw PrintException.InvalidMesh("Mesh bounding box is empty or contains non-finite coordinates.");
        }
    }

    public static void ValidateMeshFinite(PolyMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);

        for (int i = 0; i < mesh.Vertices.Length; i++)
        {
            Vec3 v = mesh.Vertices[i];
            if (!v.IsFinite)
            {
                throw PrintException.InvalidMesh(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Non-finite vertex detected at index {i}."));
            }
        }
    }
}
