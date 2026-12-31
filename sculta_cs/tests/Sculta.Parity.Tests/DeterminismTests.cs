using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Xunit;

namespace Sculta.Parity.Tests;

/// <summary>
/// Determinism across threads and across separate CLI processes.
/// </summary>
public sealed class DeterminismTests
{
    private const string GateCase = "gate_flange_bore";

    [Fact]
    public void ExportIsByteIdenticalAcrossThreads()
    {
        string script = GoldenData.Script(GoldenData.Case(GateCase).GetProperty("script").GetString()!);
        ConcurrentBag<byte[]> results = [];
        Parallel.For(0, 4, _ => results.Add(BuildAndExport(script)));

        byte[] expected = BuildAndExport(script);
        foreach (byte[] actual in results)
        {
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void ExportIsByteIdenticalAcrossProcesses()
    {
        string scriptPath = Path.Combine(GoldenData.RepositoryRoot(), "tests", "Sculta.Parity.Tests",
            "Corpora", "supported", "gate_flange_bore.sculta");
        string cliProject = Path.Combine(GoldenData.RepositoryRoot(), "src", "Sculta.Cli", "Sculta.Cli.csproj");
        string first = Path.Combine(Path.GetTempPath(), $"sculta_parity_a_{Guid.NewGuid():N}.glb");
        string second = Path.Combine(Path.GetTempPath(), $"sculta_parity_b_{Guid.NewGuid():N}.glb");

        try
        {
            RunCli(cliProject, first, scriptPath);
            RunCli(cliProject, second, scriptPath);
            Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second));
        }
        finally
        {
            if (File.Exists(first)) File.Delete(first);
            if (File.Exists(second)) File.Delete(second);
        }
    }

    private static byte[] BuildAndExport(string script)
    {
        ModelingScene scene = new(new ExecutionPolicy { StrictManifold = true });
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);
        return scene.ExportPartBytes("glb", "flange");
    }

    private static void RunCli(string cliProject, string output, string script)
    {
        ProcessStartInfo psi = new("dotnet")
        {
            WorkingDirectory = GoldenData.RepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("run");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("Release");
        psi.ArgumentList.Add("--no-build");
        psi.ArgumentList.Add("--project");
        psi.ArgumentList.Add(cliProject);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add("eval");
        psi.ArgumentList.Add("--strict");
        psi.ArgumentList.Add("--out");
        psi.ArgumentList.Add(output);
        psi.ArgumentList.Add(script);

        using Process? process = Process.Start(psi);
        Assert.NotNull(process);
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), "CLI process timed out.");
        Assert.True(process.ExitCode == 0, $"CLI failed (exit {process.ExitCode}): {stdout}\n{stderr}");
        Assert.True(File.Exists(output), $"CLI wrote no output: {stdout}\n{stderr}");
    }
}
