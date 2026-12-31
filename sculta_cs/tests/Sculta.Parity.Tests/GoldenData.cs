using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace Sculta.Parity.Tests;

/// <summary>
/// Loads the embedded golden baselines and the script corpora copied to the
/// test output directory. Goldens are C# M0 baselines; the upstream Rust
/// targets are kept separately for the M2/M3 parity gates.
/// </summary>
internal static class GoldenData
{
    private static readonly JsonDocument s_metrics = Load("Sculta.Parity.Golden.CanonicalMetrics.json");
    private static readonly JsonDocument s_upstream = Load("Sculta.Parity.Golden.UpstreamCsgTargets.json");
    private static readonly JsonDocument s_pending = Load("Sculta.Parity.Golden.Pending.json");

    public static IReadOnlyList<string> CaseIds =>
        [.. s_metrics.RootElement.GetProperty("cases").EnumerateArray()
            .Select(c => c.GetProperty("id").GetString()!)];

    public static JsonElement Case(string id) =>
        s_metrics.RootElement.GetProperty("cases").EnumerateArray()
            .First(c => string.Equals(c.GetProperty("id").GetString(), id, StringComparison.Ordinal));

    public static JsonElement Upstream => s_upstream.RootElement;

    public static JsonElement Pending => s_pending.RootElement;

    public static string Script(string relativePath) => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Corpora", relativePath.Replace('/', Path.DirectorySeparatorChar)));

    public static string RepositoryRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sculta.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (Sculta.slnx) not found.");
    }

    public static void AssertInt(JsonElement expected, string key, int actual) =>
        Assert.Equal(expected.GetProperty(key).GetInt32(), actual);

    public static void AssertBool(JsonElement expected, string key, bool actual) =>
        Assert.Equal(expected.GetProperty(key).GetBoolean(), actual);

    public static void AssertDouble(JsonElement expected, string key, double actual, double tolerance = 1e-9) =>
        Assert.True(Math.Abs(expected.GetProperty(key).GetDouble() - actual) <= tolerance,
            $"{key}: expected {expected.GetProperty(key).GetDouble():R}, actual {actual:R}");

    public static void AssertDoubleArray(JsonElement expected, string key, double[] actual, double tolerance = 1e-9)
    {
        JsonElement values = expected.GetProperty(key);
        Assert.Equal(values.GetArrayLength(), actual.Length);
        for (int i = 0; i < actual.Length; i++)
        {
            Assert.True(Math.Abs(values[i].GetDouble() - actual[i]) <= tolerance,
                $"{key}[{i}]: expected {values[i].GetDouble():R}, actual {actual[i]:R}");
        }
    }

    private static JsonDocument Load(string logicalName)
    {
        Assembly assembly = typeof(GoldenData).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Embedded resource '{logicalName}' not found.");
        return JsonDocument.Parse(stream);
    }
}
