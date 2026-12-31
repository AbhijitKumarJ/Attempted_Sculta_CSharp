using System;
using System.Globalization;
using BenchmarkDotNet.Running;

namespace Sculta.Benchmarks;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--parity", StringComparison.OrdinalIgnoreCase))
        {
            double? gateMs = ParseDoubleArg(args, "--gate-ms");
            return PerfBenchParityRunner.RunKernelSuite(gateMaxCaseMs: gateMs, verifyGlbDeterminism: true);
        }

        if (args.Length > 0 && args[0].Equals("--session", StringComparison.OrdinalIgnoreCase))
        {
            return PerfBenchParityRunner.RunTenPartSessionBenchmark();
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        return 0;
    }

    private static double? ParseDoubleArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                return value;
            }
        }

        return null;
    }
}
