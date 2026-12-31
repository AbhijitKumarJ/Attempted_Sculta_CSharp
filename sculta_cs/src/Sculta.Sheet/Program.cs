using System;
using System.Globalization;

namespace Sculta.Sheet;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.WriteLine("sculta-sheet 0.6.0 — sheet metal bend math & R12 DXF flat-pattern unfold");
            Console.WriteLine("Usage: sculta-sheet bend <thickness> <inside_radius> <angle_deg> <k_factor>");
            Console.WriteLine("       sculta-sheet materials");
            return 0;
        }

        if (args[0] == "materials")
        {
            foreach (SheetMaterial m in SheetMetalService.Materials)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{m.Id,-14} k={m.DefaultKFactor:F2} min_r={m.MinBendRadiusRatio:F1}t rho={m.DensityGCm3:F2}g/cm3  {m.Name}"));
            }
            return 0;
        }

        if (args[0] == "bend" && args.Length == 5)
        {
            BendCalc b = SheetMetalService.ComputeBend(
                double.Parse(args[1], CultureInfo.InvariantCulture),
                double.Parse(args[2], CultureInfo.InvariantCulture),
                double.Parse(args[3], CultureInfo.InvariantCulture),
                double.Parse(args[4], CultureInfo.InvariantCulture));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"BA={b.BendAllowance:F4} OSSB={b.OutsideSetback:F4} BD={b.BendDeduction:F4} Rn={b.NeutralRadius:F4}"));
            return 0;
        }

        Console.Error.WriteLine("error: invalid arguments. Run `sculta-sheet --help`.");
        return 2;
    }
}
