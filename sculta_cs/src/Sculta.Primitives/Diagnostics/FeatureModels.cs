using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Sculta.Primitives.Units;

namespace Sculta.Primitives.Diagnostics;

public sealed record PlanarRegion(
    [property: JsonPropertyName("orientation")] string Orientation,
    [property: JsonPropertyName("normal")] double[] Normal,
    [property: JsonPropertyName("offset")] double Offset,
    [property: JsonPropertyName("area")] double Area,
    [property: JsonPropertyName("centroid")] double[] Centroid,
    [property: JsonPropertyName("bbox_min")] double[] BboxMin,
    [property: JsonPropertyName("bbox_max")] double[] BboxMax,
    [property: JsonPropertyName("span")] double[] Span,
    [property: JsonPropertyName("face_count")] int FaceCount);

public sealed record CylindricalFeature(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("axis_label")] string AxisLabel,
    [property: JsonPropertyName("axis")] double[] Axis,
    [property: JsonPropertyName("center")] double[] Center,
    [property: JsonPropertyName("radius")] double Radius,
    [property: JsonPropertyName("diameter")] double Diameter,
    [property: JsonPropertyName("height")] double Height,
    [property: JsonPropertyName("arc_deg")] double ArcDeg,
    [property: JsonPropertyName("face_count")] int FaceCount);

public sealed record WallThicknessReport(
    [property: JsonPropertyName("min")] double Min,
    [property: JsonPropertyName("p01")] double P01,
    [property: JsonPropertyName("median")] double Median,
    [property: JsonPropertyName("samples")] int Samples);

public sealed record MeshFeatures(
    [property: JsonPropertyName("bbox_min")] double[] BboxMin,
    [property: JsonPropertyName("bbox_max")] double[] BboxMax,
    [property: JsonPropertyName("size")] double[] Size,
    [property: JsonPropertyName("center")] double[] Center,
    [property: JsonPropertyName("surface_area")] double SurfaceArea,
    [property: JsonPropertyName("symmetry")] bool[] Symmetry,
    [property: JsonPropertyName("wall_thickness")] WallThicknessReport? WallThickness,
    [property: JsonPropertyName("planes")] IReadOnlyList<PlanarRegion> Planes,
    [property: JsonPropertyName("cylinders")] IReadOnlyList<CylindricalFeature> Cylinders)
{
    public static MeshFeatures Empty { get; } = new(
        [0, 0, 0], [0, 0, 0], [0, 0, 0], [0, 0, 0], 0.0, [false, false, false],
        null, [], []);

    /// <summary>Compact, deterministic CAD-fact summary used by inspect/features().</summary>
    public string Summary(string name, LengthUnit unit)
    {
        static double Z(double v) => System.Math.Abs(v) < 5e-4 ? 0.0 : v;
        static string Vec(double[] v) => string.Create(CultureInfo.InvariantCulture,
            $"[{Z(v[0]):F3},{Z(v[1]):F3},{Z(v[2]):F3}]");

        string sym = Symmetry[0] || Symmetry[1] || Symmetry[2]
            ? (Symmetry[0] ? "X" : string.Empty) + (Symmetry[1] ? "Y" : string.Empty) + (Symmetry[2] ? "Z" : string.Empty)
            : "none";

        var sb = new StringBuilder();
        sb.Append(string.Create(CultureInfo.InvariantCulture,
            $"features({name}): size={Vec(Size)} center={Vec(Center)} sym={sym}"));
        if (WallThickness is { } w)
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture,
                $" wall_min={w.Min:F3} wall_p01={w.P01:F3} wall_med={w.Median:F3}"));
        }
        if (unit != LengthUnit.Meter)
        {
            sb.Append(CultureInfo.InvariantCulture, $" unit={unit.ShortCode}");
        }

        if (Planes.Count > 0)
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"\n  planes({Planes.Count}) (top 6 of {Planes.Count}):"));
            for (int i = 0; i < System.Math.Min(6, Planes.Count); i++)
            {
                PlanarRegion p = Planes[i];
                sb.Append(string.Create(CultureInfo.InvariantCulture,
                    $"\n    {p.Orientation} @ {p.Orientation.TrimStart('+', '-').ToUpperInvariant()}={p.Offset:F3} area={p.Area:F3} center={Vec(p.Centroid)} span={Vec(p.Span)}"));
            }
        }

        if (Cylinders.Count > 0)
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"\n  cylinders({Cylinders.Count}) (top 12 of {Cylinders.Count}):"));
            for (int i = 0; i < System.Math.Min(12, Cylinders.Count); i++)
            {
                CylindricalFeature c = Cylinders[i];
                sb.Append(string.Create(CultureInfo.InvariantCulture,
                    $"\n    {c.Kind} axis={c.AxisLabel} r={c.Radius:F3} d={c.Diameter:F3} h={c.Height:F3} center={Vec(c.Center)} arc={c.ArcDeg:F0}deg"));
            }
        }

        return sb.ToString();
    }
}
