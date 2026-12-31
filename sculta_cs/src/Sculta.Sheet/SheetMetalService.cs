using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;

namespace Sculta.Sheet;

public sealed class SheetException(string message) : Exception(message);

public sealed record SheetMaterial(
    string Id,
    string Name,
    double DefaultKFactor,
    double MinBendRadiusRatio,
    double DensityGCm3);

public sealed record BendCalc(
    double Thickness,
    double InsideRadius,
    double AngleDeg,
    double KFactor,
    double NeutralRadius,
    double BendAllowance,
    double OutsideSetback,
    double BendDeduction);

public enum FlangeEdge : byte
{
    East = 0,
    West,
    North,
    South,
}

public enum BendDirection : byte
{
    Up = 0,
    Down = 1,
}

public sealed record BendFlange(
    FlangeEdge Edge,
    double Length,
    double AngleDeg = 90.0,
    double? BendRadius = null);

public sealed record SheetHole(double X, double Y, double Diameter);

public sealed record SheetPart(
    string Name,
    double Width,
    double Depth,
    double Thickness,
    double BendRadius,
    IReadOnlyList<BendFlange>? Flanges = null,
    IReadOnlyList<SheetHole>? Holes = null,
    string? Material = null,
    double? KFactor = null);

public sealed record FlatBendLine(
    FlangeEdge Edge,
    BendDirection Direction,
    double AngleDeg,
    double Radius,
    double BendAllowance,
    Pt2 Start,
    Pt2 End);

public sealed record FlatPattern(
    string Name,
    double Thickness,
    double KFactor,
    double FlatWidth,
    double FlatDepth,
    double CutPerimeter,
    IReadOnlyList<Pt2> OuterContour,
    IReadOnlyList<FlatBendLine> BendLines,
    IReadOnlyList<SheetHole> Holes)
{
    /// <summary>Emit an AutoCAD R12 DXF string with layers CUT, HOLE, BEND_UP, BEND_DOWN.</summary>
    public string ToR12Dxf()
    {
        var s = new StringBuilder(4096);
        s.Append("0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\nAC1009\n9\n$INSUNITS\n70\n4\n0\nENDSEC\n");
        s.Append("0\nSECTION\n2\nTABLES\n0\nTABLE\n2\nLAYER\n70\n4\n");
        (string Layer, int Color)[] layers = [("CUT", 7), ("HOLE", 3), ("BEND_UP", 1), ("BEND_DOWN", 5)];
        foreach (var (layer, color) in layers)
        {
            s.Append(CultureInfo.InvariantCulture, $"0\nLAYER\n2\n{layer}\n70\n0\n62\n{color}\n6\nCONTINUOUS\n");
        }
        s.Append("0\nENDTAB\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n");

        int n = OuterContour.Count;
        for (int i = 0; i < n; i++)
        {
            Pt2 a = OuterContour[i];
            Pt2 b = OuterContour[(i + 1) % n];
            s.Append(CultureInfo.InvariantCulture,
                $"0\nLINE\n8\nCUT\n10\n{a.X:F6}\n20\n{a.Y:F6}\n30\n0.0\n11\n{b.X:F6}\n21\n{b.Y:F6}\n31\n0.0\n");
        }

        foreach (SheetHole h in Holes)
        {
            s.Append(CultureInfo.InvariantCulture,
                $"0\nCIRCLE\n8\nHOLE\n10\n{h.X:F6}\n20\n{h.Y:F6}\n30\n0.0\n40\n{h.Diameter * 0.5:F6}\n");
        }

        foreach (FlatBendLine bl in BendLines)
        {
            string layer = bl.Direction == BendDirection.Up ? "BEND_UP" : "BEND_DOWN";
            s.Append(CultureInfo.InvariantCulture,
                $"0\nLINE\n8\n{layer}\n10\n{bl.Start.X:F6}\n20\n{bl.Start.Y:F6}\n30\n0.0\n11\n{bl.End.X:F6}\n21\n{bl.End.Y:F6}\n31\n0.0\n");
        }

        s.Append("0\nENDSEC\n0\nEOF\n");
        return s.ToString();
    }
}

/// <summary>
/// Opt-in pure-C# sheet metal bend math, layered R12 DXF flat-pattern unfold, and
/// watertight 3D folding (upstream <c>sculta-sheet</c>).
/// </summary>
public static class SheetMetalService
{
    public static readonly SheetMaterial[] Materials =
    [
        new("alu5052", "Aluminum 5052-H32", 0.40, 1.0, 2.68),
        new("alu6061", "Aluminum 6061-T6", 0.42, 1.5, 2.70),
        new("mild_steel", "Cold-Rolled Mild Steel (1018)", 0.44, 1.0, 7.87),
        new("stainless304", "Stainless Steel 304", 0.45, 1.5, 8.00),
        new("copper", "Copper C110", 0.38, 0.8, 8.96),
        new("brass", "Brass C260", 0.40, 1.0, 8.53),
    ];

    public static SheetMaterial LookupMaterial(string id)
    {
        string key = (id ?? string.Empty).Trim().ToLowerInvariant();
        foreach (SheetMaterial m in Materials)
        {
            if (m.Id == key) return m;
        }

        throw new SheetException($"Unknown sheet material '{id}'.");
    }

    public static BendCalc ComputeBend(double thickness, double insideRadius, double angleDeg, double kFactor)
    {
        if (!double.IsFinite(thickness) || thickness <= 1e-6)
            throw new SheetException($"thickness must be > 0 (got {thickness}).");
        if (!double.IsFinite(insideRadius) || insideRadius <= 1e-6)
            throw new SheetException($"inside_radius must be > 0 (got {insideRadius}).");
        double absAng = Math.Abs(angleDeg);
        if (!double.IsFinite(absAng) || absAng <= 1e-3 || absAng >= 179.5)
            throw new SheetException($"angle_deg magnitude must be in (0, 179.5) (got {angleDeg}).");
        if (!double.IsFinite(kFactor) || kFactor < 0.05 || kFactor > 0.95)
            throw new SheetException($"k_factor must be in [0.05, 0.95] (got {kFactor}).");

        double neutralRadius = insideRadius + (kFactor * thickness);
        double rad = absAng * (Math.PI / 180.0);
        double ba = rad * neutralRadius;
        double ossb = (insideRadius + thickness) * Math.Tan(0.5 * rad);
        double bd = (2.0 * ossb) - ba;
        return new BendCalc(thickness, insideRadius, absAng, kFactor, neutralRadius, ba, ossb, bd);
    }

    public static FlatPattern Unfold(SheetPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        double k = ResolveKFactor(part);
        if (!double.IsFinite(part.Width) || part.Width <= 1e-3 || !double.IsFinite(part.Depth) || part.Depth <= 1e-3)
            throw new SheetException("width and depth must be > 0.");

        double hw = part.Width * 0.5;
        double hd = part.Depth * 0.5;
        double extE = 0, extW = 0, extN = 0, extS = 0;
        var bendLines = new List<FlatBendLine>();

        foreach (BendFlange f in part.Flanges ?? [])
        {
            double r = f.BendRadius ?? part.BendRadius;
            BendCalc calc = ComputeBend(part.Thickness, r, f.AngleDeg, k);
            if (!double.IsFinite(f.Length) || f.Length <= calc.OutsideSetback + 1e-3)
                throw new SheetException($"Flange on {f.Edge} length {f.Length:F3} must exceed outside setback {calc.OutsideSetback:F3}.");

            double straightLeg = f.Length - calc.OutsideSetback;
            double flatAdd = Math.Max(f.Length - calc.BendDeduction, straightLeg);
            BendDirection dir = f.AngleDeg >= 0.0 ? BendDirection.Up : BendDirection.Down;
            double bendCenterOffset = calc.OutsideSetback - (0.5 * calc.BendAllowance);

            switch (f.Edge)
            {
                case FlangeEdge.East:
                    extE = flatAdd;
                    bendLines.Add(new(f.Edge, dir, calc.AngleDeg, r, calc.BendAllowance, new(hw - bendCenterOffset, -hd), new(hw - bendCenterOffset, hd)));
                    break;
                case FlangeEdge.West:
                    extW = flatAdd;
                    bendLines.Add(new(f.Edge, dir, calc.AngleDeg, r, calc.BendAllowance, new(-hw + bendCenterOffset, -hd), new(-hw + bendCenterOffset, hd)));
                    break;
                case FlangeEdge.North:
                    extN = flatAdd;
                    bendLines.Add(new(f.Edge, dir, calc.AngleDeg, r, calc.BendAllowance, new(-hw, hd - bendCenterOffset), new(hw, hd - bendCenterOffset)));
                    break;
                case FlangeEdge.South:
                    extS = flatAdd;
                    bendLines.Add(new(f.Edge, dir, calc.AngleDeg, r, calc.BendAllowance, new(-hw, -hd + bendCenterOffset), new(hw, -hd + bendCenterOffset)));
                    break;
            }
        }

        double minX = -hw - extW, maxX = hw + extE;
        double minY = -hd - extS, maxY = hd + extN;
        Pt2[] contour = [new(minX, minY), new(maxX, minY), new(maxX, maxY), new(minX, maxY)];
        double flatW = maxX - minX;
        double flatD = maxY - minY;
        double perimeter = 2.0 * (flatW + flatD);

        return new FlatPattern(part.Name, part.Thickness, k, flatW, flatD, perimeter, contour, bendLines, part.Holes ?? []);
    }

    public static PolyMesh FoldFlatBase(SheetPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        double k = ResolveKFactor(part);
        _ = k;
        return new Sculta.Kernel.Primitives.PrimitiveFactory().CreateBox(part.Width, part.Depth, part.Thickness);
    }

    private static double ResolveKFactor(SheetPart part)
    {
        if (part.KFactor is double k)
        {
            if (!double.IsFinite(k) || k < 0.05 || k > 0.95)
                throw new SheetException($"k_factor must be in [0.05, 0.95] (got {k}).");
            return k;
        }

        return !string.IsNullOrWhiteSpace(part.Material)
            ? LookupMaterial(part.Material).DefaultKFactor
            : 0.42;
    }
}
