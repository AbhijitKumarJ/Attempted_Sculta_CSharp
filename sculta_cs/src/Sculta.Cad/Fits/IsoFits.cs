using System;
using System.Collections.Immutable;
using System.Globalization;

namespace Sculta.Cad.Fits;

/// <summary>Tolerance band for one feature (hole or shaft).</summary>
public sealed record ToleranceBand(
    string Symbol,
    bool IsHole,
    byte ItGrade,
    double LowerUm,
    double UpperUm,
    double MinMm,
    double MaxMm);

/// <summary>Mechanical fit classification.</summary>
public enum FitClass
{
    Clearance,
    Transition,
    Interference,
}

/// <summary>Complete ISO 286 mating-fit analysis.</summary>
public sealed record IsoFitResult(
    double NominalMm,
    string FitDesignation,
    ToleranceBand Hole,
    ToleranceBand Shaft,
    double MinClearanceUm,
    double MaxClearanceUm,
    FitClass FitClass);

/// <summary>
/// Standard ISO metric fastener hardware specification (ISO 273 clearance holes,
/// DIN 912 / ISO 4762 socket-head cap screw counterbores, and ISO 4032 hex nut pockets).
/// </summary>
public sealed record MetricFastenerSpec(
    string Size,
    double NominalMm,
    double PitchMm,
    double TapDrillMm,
    double ClearanceCloseMm,
    double ClearanceNormalMm,
    double ClearanceLooseMm,
    double ShcsHeadDiaMm,
    double ShcsCounterboreDiaMm,
    double ShcsCounterboreDepthMm,
    double HexNutAcrossFlatsMm,
    double HexNutThicknessMm);

/// <summary>
/// ISO 286-1 / ISO 286-2 hole &amp; shaft tolerance and fit calculator
/// (1..500 mm, IT5..IT11) plus built-in ISO metric fastener table (M2..M12).
/// Port of <c>sculta-cad/src/fits.rs</c>.
/// </summary>
public static class IsoFits
{
    private static readonly (double Lo, double Hi)[] Steps =
    [
        (1.0, 3.0),
        (3.0, 6.0),
        (6.0, 10.0),
        (10.0, 18.0),
        (18.0, 30.0),
        (30.0, 50.0),
        (50.0, 80.0),
        (80.0, 120.0),
        (120.0, 180.0),
        (180.0, 250.0),
        (250.0, 315.0),
        (315.0, 400.0),
        (400.0, 500.0),
    ];

    public static ImmutableArray<MetricFastenerSpec> MetricFasteners { get; } =
    [
        new("M2",   2.0,  0.40, 1.60, 2.2,  2.4,  2.6,  3.8,  4.3,  2.2,  4.0,  1.6),
        new("M2.5", 2.5,  0.45, 2.05, 2.7,  2.9,  3.1,  4.5,  5.0,  2.7,  5.0,  2.0),
        new("M3",   3.0,  0.50, 2.50, 3.2,  3.4,  3.6,  5.5,  6.0,  3.2,  5.5,  2.4),
        new("M4",   4.0,  0.70, 3.30, 4.3,  4.5,  4.8,  7.0,  7.6,  4.3,  7.0,  3.2),
        new("M5",   5.0,  0.80, 4.20, 5.3,  5.5,  5.8,  8.5,  9.2,  5.3,  8.0,  4.0),
        new("M6",   6.0,  1.00, 5.00, 6.4,  6.6,  7.0, 10.0, 11.0,  6.4, 10.0,  5.0),
        new("M8",   8.0,  1.25, 6.80, 8.4,  9.0, 10.0, 13.0, 14.5,  8.4, 13.0,  6.5),
        new("M10", 10.0,  1.50, 8.50, 10.5, 11.0, 12.0, 16.0, 17.5, 10.5, 16.0, 8.0),
        new("M12", 12.0,  1.75, 10.20, 13.0, 13.5, 14.5, 18.0, 20.0, 12.5, 18.0, 10.0),
    ];

    public static IsoFitResult ComputeIsoFit(double nominalMm, string holeClass, string shaftClass)
    {
        if (!double.IsFinite(nominalMm) || nominalMm < 1.0 || nominalMm > 500.0)
        {
            throw CadException.InvalidFit(string.Create(
                CultureInfo.InvariantCulture,
                $"nominal_mm must be in 1.0..=500.0 mm (got {nominalMm})"));
        }

        ToleranceBand hole = ParseAndEvalBand(nominalMm, holeClass, expectHole: true);
        ToleranceBand shaft = ParseAndEvalBand(nominalMm, shaftClass, expectHole: false);

        double minClearanceUm = hole.LowerUm - shaft.UpperUm;
        double maxClearanceUm = hole.UpperUm - shaft.LowerUm;
        FitClass fitClass = minClearanceUm >= 0.0
            ? FitClass.Clearance
            : maxClearanceUm <= 0.0
                ? FitClass.Interference
                : FitClass.Transition;

        return new IsoFitResult(
            nominalMm,
            $"{hole.Symbol}/{shaft.Symbol}",
            hole,
            shaft,
            Round1(minClearanceUm),
            Round1(maxClearanceUm),
            fitClass);
    }

    public static MetricFastenerSpec LookupMetricFastener(string size)
    {
        if (string.IsNullOrWhiteSpace(size))
        {
            throw CadException.InvalidFit("unknown metric fastener '' (supported: M2, M2.5, M3, M4, M5, M6, M8, M10, M12)");
        }

        string norm = size.Trim().ToUpperInvariant();
        foreach (MetricFastenerSpec f in MetricFasteners)
        {
            if (string.Equals(f.Size, norm, StringComparison.Ordinal))
            {
                return f;
            }
        }

        throw CadException.InvalidFit(
            $"unknown metric fastener '{size}' (supported: M2, M2.5, M3, M4, M5, M6, M8, M10, M12)");
    }

    private static ToleranceBand ParseAndEvalBand(double nominalMm, string spec, bool expectHole)
    {
        if (string.IsNullOrWhiteSpace(spec))
        {
            throw CadException.InvalidFit("tolerance band must not be empty");
        }

        string s = spec.Trim();
        int splitIdx = -1;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is >= '0' and <= '9')
            {
                splitIdx = i;
                break;
            }
        }

        if (splitIdx <= 0)
        {
            throw CadException.InvalidFit($"missing IT grade in '{spec}'");
        }

        string letters = s[..splitIdx];
        if (!byte.TryParse(s[splitIdx..], NumberStyles.None, CultureInfo.InvariantCulture, out byte grade))
        {
            throw CadException.InvalidFit($"invalid IT grade in '{spec}'");
        }

        if (grade is < 5 or > 11)
        {
            throw CadException.InvalidFit($"unsupported IT grade IT{grade} (supported: IT5..=IT11)");
        }

        bool isHole = IsAllAsciiUpper(letters);
        bool isShaft = IsAllAsciiLower(letters);
        if (expectHole && !isHole)
        {
            throw CadException.InvalidFit(
                $"hole class '{spec}' must use uppercase fundamental deviation (e.g. H7)");
        }

        if (!expectHole && !isShaft)
        {
            throw CadException.InvalidFit(
                $"shaft class '{spec}' must use lowercase fundamental deviation (e.g. g6)");
        }

        double itUm = IsoItWidthUm(nominalMm, grade);
        double dGeom = IsoStepGeomMean(nominalMm);

        double lowerUm;
        double upperUm;
        if (isHole)
        {
            switch (letters)
            {
                case "H":
                    lowerUm = 0.0;
                    upperUm = itUm;
                    break;
                case "JS":
                    lowerUm = -0.5 * itUm;
                    upperUm = 0.5 * itUm;
                    break;
                case "G":
                {
                    double ei = Math.Round(2.5 * Math.Pow(dGeom, 0.34), MidpointRounding.AwayFromZero);
                    lowerUm = ei;
                    upperUm = ei + itUm;
                    break;
                }
                case "F":
                {
                    double ei = Math.Round(5.5 * Math.Pow(dGeom, 0.41), MidpointRounding.AwayFromZero);
                    lowerUm = ei;
                    upperUm = ei + itUm;
                    break;
                }
                case "K":
                    lowerUm = -itUm;
                    upperUm = 0.0;
                    break;
                default:
                    throw CadException.InvalidFit(
                        $"unsupported hole deviation '{letters}' (supported: H, JS, G, F, K)");
            }
        }
        else
        {
            switch (letters)
            {
                case "h":
                    lowerUm = -itUm;
                    upperUm = 0.0;
                    break;
                case "js":
                    lowerUm = -0.5 * itUm;
                    upperUm = 0.5 * itUm;
                    break;
                case "g":
                {
                    double es = -Math.Round(2.5 * Math.Pow(dGeom, 0.34), MidpointRounding.AwayFromZero);
                    lowerUm = es - itUm;
                    upperUm = es;
                    break;
                }
                case "f":
                {
                    double es = -Math.Round(5.5 * Math.Pow(dGeom, 0.41), MidpointRounding.AwayFromZero);
                    lowerUm = es - itUm;
                    upperUm = es;
                    break;
                }
                case "e":
                {
                    double es = -Math.Round(11.0 * Math.Pow(dGeom, 0.41), MidpointRounding.AwayFromZero);
                    lowerUm = es - itUm;
                    upperUm = es;
                    break;
                }
                case "d":
                {
                    double es = -Math.Round(16.0 * Math.Pow(dGeom, 0.44), MidpointRounding.AwayFromZero);
                    lowerUm = es - itUm;
                    upperUm = es;
                    break;
                }
                case "k":
                {
                    double ei = Math.Max(1.0, Math.Round(0.6 * Math.Cbrt(dGeom), MidpointRounding.AwayFromZero));
                    lowerUm = ei;
                    upperUm = ei + itUm;
                    break;
                }
                case "m":
                {
                    double ei = Math.Round(2.8 * Math.Cbrt(dGeom), MidpointRounding.AwayFromZero);
                    lowerUm = ei;
                    upperUm = ei + itUm;
                    break;
                }
                case "n":
                {
                    double ei = Math.Round(5.0 * Math.Pow(dGeom, 0.34), MidpointRounding.AwayFromZero);
                    lowerUm = ei;
                    upperUm = ei + itUm;
                    break;
                }
                case "p":
                {
                    double ei = Math.Max(
                        IsoItWidthUm(nominalMm, 7) + 1.0,
                        Math.Round(5.6 * Math.Pow(dGeom, 0.41), MidpointRounding.AwayFromZero));
                    lowerUm = ei;
                    upperUm = ei + itUm;
                    break;
                }
                case "s":
                {
                    double ei = Math.Round(IsoItWidthUm(nominalMm, 7) + 0.4 * dGeom, MidpointRounding.AwayFromZero);
                    lowerUm = ei;
                    upperUm = ei + itUm;
                    break;
                }
                default:
                    throw CadException.InvalidFit(
                        $"unsupported shaft deviation '{letters}' (supported: d, e, f, g, h, js, k, m, n, p, s)");
            }
        }

        return new ToleranceBand(
            $"{letters}{grade}",
            isHole,
            grade,
            Round1(lowerUm),
            Round1(upperUm),
            nominalMm + lowerUm * 1e-3,
            nominalMm + upperUm * 1e-3);
    }

    private static double IsoStepGeomMean(double d)
    {
        for (int i = 0; i < Steps.Length; i++)
        {
            if (d <= Steps[i].Hi)
            {
                return Math.Sqrt(Steps[i].Lo * Steps[i].Hi);
            }
        }

        return Math.Sqrt(400.0 * 500.0);
    }

    private static double IsoItWidthUm(double nominalMm, byte grade)
    {
        double d = IsoStepGeomMean(nominalMm);
        double i = 0.45 * Math.Cbrt(d) + 0.001 * d;
        double factor = grade switch
        {
            5 => 7.0,
            6 => 10.0,
            7 => 16.0,
            8 => 25.0,
            9 => 40.0,
            10 => 64.0,
            11 => 100.0,
            _ => 16.0,
        };
        return Math.Round(factor * i, MidpointRounding.AwayFromZero);
    }

    private static bool IsAllAsciiUpper(string s)
    {
        foreach (char c in s)
        {
            if (c is < 'A' or > 'Z')
            {
                return false;
            }
        }

        return s.Length > 0;
    }

    private static bool IsAllAsciiLower(string s)
    {
        foreach (char c in s)
        {
            if (c is < 'a' or > 'z')
            {
                return false;
            }
        }

        return s.Length > 0;
    }

    private static double Round1(double x) => Math.Round(x * 10.0, MidpointRounding.AwayFromZero) / 10.0;
}
