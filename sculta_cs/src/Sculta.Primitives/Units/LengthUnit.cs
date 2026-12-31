using System;

namespace Sculta.Primitives.Units;

/// <summary>Model length unit. Geometry is unitless internally; this declares the meaning of one model unit.</summary>
public enum LengthUnit : byte
{
    Meter = 0,
    Centimeter = 1,
    Millimeter = 2,
    Micrometer = 3,
    Inch = 4,
    Foot = 5
}

public static class LengthUnitExtensions
{
    extension(LengthUnit unit)
    {
        public double MetersPerUnit => unit switch
        {
            LengthUnit.Meter => 1.0,
            LengthUnit.Centimeter => 1e-2,
            LengthUnit.Millimeter => 1e-3,
            LengthUnit.Micrometer => 1e-6,
            LengthUnit.Inch => 0.0254,
            LengthUnit.Foot => 0.3048,
            _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, "Unknown length unit.")
        };

        public double MillimetersPerUnit => unit.MetersPerUnit * 1000.0;

        public string ShortCode => unit switch
        {
            LengthUnit.Meter => "m",
            LengthUnit.Centimeter => "cm",
            LengthUnit.Millimeter => "mm",
            LengthUnit.Micrometer => "um",
            LengthUnit.Inch => "in",
            LengthUnit.Foot => "ft",
            _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, "Unknown length unit.")
        };

        /// <summary>Value of the 3MF core-spec <c>model/@unit</c> attribute.</summary>
        public string ThreeMfName => unit switch
        {
            LengthUnit.Meter => "meter",
            LengthUnit.Centimeter => "centimeter",
            LengthUnit.Millimeter => "millimeter",
            LengthUnit.Micrometer => "micron",
            LengthUnit.Inch => "inch",
            LengthUnit.Foot => "foot",
            _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, "Unknown length unit.")
        };

        public double FromMeters(double meters) => meters / unit.MetersPerUnit;

        public double ToMeters(double value) => value * unit.MetersPerUnit;
    }

    public static bool TryParse(ReadOnlySpan<char> value, out LengthUnit unit)
    {
        ReadOnlySpan<char> trimmed = value.Trim();
        if (Matches(trimmed, "m", "meter", "meters", "metre", "metres"))
        {
            unit = LengthUnit.Meter;
            return true;
        }
        if (Matches(trimmed, "cm", "centimeter", "centimeters", "centimetre", "centimetres"))
        {
            unit = LengthUnit.Centimeter;
            return true;
        }
        if (Matches(trimmed, "mm", "millimeter", "millimeters", "millimetre", "millimetres"))
        {
            unit = LengthUnit.Millimeter;
            return true;
        }
        if (Matches(trimmed, "um", "\u00b5m", "micron", "microns", "micrometer", "micrometers", "micrometre", "micrometres"))
        {
            unit = LengthUnit.Micrometer;
            return true;
        }
        if (Matches(trimmed, "in", "inch", "inches"))
        {
            unit = LengthUnit.Inch;
            return true;
        }
        if (Matches(trimmed, "ft", "foot", "feet"))
        {
            unit = LengthUnit.Foot;
            return true;
        }

        unit = default;
        return false;
    }

    public static LengthUnit Parse(ReadOnlySpan<char> value) =>
        TryParse(value, out LengthUnit unit)
            ? unit
            : throw new FormatException($"Unknown length unit '{value}'. Expected one of: m, cm, mm, um, in, ft.");

    private static bool Matches(ReadOnlySpan<char> value, params string[] candidates)
    {
        for (int i = 0; i < candidates.Length; i++)
        {
            if (value.Equals(candidates[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
