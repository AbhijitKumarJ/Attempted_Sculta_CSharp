using System;
using System.Globalization;

namespace Sculta.Fem;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.WriteLine("sculta-fem 0.6.0 — lightweight static linear-elastic H8 voxel FEM sanity checker");
            Console.WriteLine("Usage: sculta-fem materials");
            return 0;
        }

        if (args[0] == "materials")
        {
            foreach (FemMaterial m in StaticFemSolver.Materials)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{m.Id,-10} E={m.YoungsModulusMpa,8:F0}MPa nu={m.PoissonsRatio:F3} yield={m.YieldStrengthMpa,4:F0}MPa  {m.Name}"));
            }
            return 0;
        }

        Console.Error.WriteLine("error: invalid arguments. Run `sculta-fem --help`.");
        return 2;
    }
}
