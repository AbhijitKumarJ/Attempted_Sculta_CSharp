using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Sculta.Parity.Tests;

/// <summary>
/// Optional live differential against a Rust sculta 0.4.7 binary. Absent
/// SCULTA_RUST_BIN is a documented skip, not a failure — the offline golden
/// suite remains the CI-independent gate.
/// </summary>
public sealed class RustDifferentialTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (string id in GoldenData.CaseIds)
        {
            yield return [id];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesRustInvariantsWhenBinaryAvailable(string caseId)
    {
        string? rustBin = Environment.GetEnvironmentVariable("SCULTA_RUST_BIN");
        if (string.IsNullOrWhiteSpace(rustBin))
        {
            return; // goldens-only mode (owner decision Q5)
        }

        JsonElement golden = GoldenData.Case(caseId);
        string relative = golden.GetProperty("script").GetString()!;
        string script = Path.Combine(GoldenData.RepositoryRoot(), "tests", "Sculta.Parity.Tests",
            "Corpora", relative.Replace('/', Path.DirectorySeparatorChar));

        using JsonDocument rust = RunJson(rustBin, script, ["eval", "--strict", "--json"]);
        using JsonDocument csharp = RunJson("dotnet", script, BuildCSharpArgs());

        JsonElement rustRoot = rust.RootElement;
        JsonElement csharpRoot = csharp.RootElement;
        Assert.Equal(csharpRoot.GetProperty("ok").GetBoolean(), rustRoot.GetProperty("ok").GetBoolean());
        Assert.True(csharpRoot.GetProperty("ok").GetBoolean(), $"C# eval failed: {csharpRoot.GetRawText()}");

        JsonElement parts = csharpRoot.GetProperty("parts");
        foreach (JsonProperty part in parts.EnumerateObject())
        {
            JsonElement rustPart = rustRoot.GetProperty("parts").GetProperty(part.Name);
            JsonElement csharpPart = part.Value;
            Assert.Equal(csharpPart.GetProperty("watertight").GetBoolean(), rustPart.GetProperty("watertight").GetBoolean());
            Assert.Equal(csharpPart.GetProperty("non_manifold_edges").GetInt32(), rustPart.GetProperty("non_manifold_edges").GetInt32());
            Assert.Equal(csharpPart.GetProperty("boundary_edges").GetInt32(), rustPart.GetProperty("boundary_edges").GetInt32());
            Assert.Equal(csharpPart.GetProperty("genus").GetInt32(), rustPart.GetProperty("genus").GetInt32());

            double expectedVolume = rustPart.GetProperty("volume").GetDouble();
            double actualVolume = csharpPart.GetProperty("volume").GetDouble();
            Assert.True(Math.Abs(expectedVolume - actualVolume) <= Math.Max(1e-6, Math.Abs(expectedVolume) * 1e-4),
                $"{caseId}/{part.Name}: volume C#={actualVolume:R} Rust={expectedVolume:R}");

            AssertArrayClose(rustPart.GetProperty("bbox_min"), csharpPart.GetProperty("bbox_min"), caseId, "bbox_min");
            AssertArrayClose(rustPart.GetProperty("bbox_max"), csharpPart.GetProperty("bbox_max"), caseId, "bbox_max");
        }
    }

    private static string[] BuildCSharpArgs()
    {
        string dll = Path.Combine(GoldenData.RepositoryRoot(), "src", "Sculta.Cli", "bin",
            "Release", "net10.0", "sculta.dll");
        return [dll, "eval", "--strict", "--json"];
    }

    private static JsonDocument RunJson(string executable, string script, string[]? prefix = null)
    {
        ProcessStartInfo psi = new(executable)
        {
            WorkingDirectory = GoldenData.RepositoryRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (prefix is not null)
        {
            foreach (string arg in prefix) psi.ArgumentList.Add(arg);
        }
        psi.ArgumentList.Add(script);

        using Process? process = Process.Start(psi);
        Assert.NotNull(process);
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(120_000), $"{executable} timed out.");
        Assert.True(process.ExitCode == 0,
            $"{executable} failed (exit {process.ExitCode}): {stdout}\n{stderr}");
        return JsonDocument.Parse(stdout);
    }

    private static void AssertArrayClose(JsonElement expected, JsonElement actual, string caseId, string key)
    {
        Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
        for (int i = 0; i < expected.GetArrayLength(); i++)
        {
            Assert.True(Math.Abs(expected[i].GetDouble() - actual[i].GetDouble()) <= 1e-5,
                $"{caseId}: {key}[{i}] C#={actual[i].GetDouble():R} Rust={expected[i].GetDouble():R}");
        }
    }
}
