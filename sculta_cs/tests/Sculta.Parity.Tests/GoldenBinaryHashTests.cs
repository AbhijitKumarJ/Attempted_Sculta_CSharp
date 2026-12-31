using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Xunit;

namespace Sculta.Parity.Tests;

/// <summary>
/// Byte-identity gate for all export formats. Hashes are the first 16 hex
/// characters of SHA-256, matching the existing benchmark/fuzz convention.
/// </summary>
public sealed class GoldenBinaryHashTests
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
    public void ExportedBytesMatchGoldenHashes(string caseId)
    {
        JsonElement golden = GoldenData.Case(caseId);
        string script = GoldenData.Script(golden.GetProperty("script").GetString()!);
        string target = golden.GetProperty("target").GetString()!;

        ModelingScene scene = new(new ExecutionPolicy { StrictManifold = true });
        Observation obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe, strictOverride: true);
        Assert.True(obs.Ok, obs.Text);

        JsonElement expected = golden.GetProperty("hashes");
        AssertHash(expected, "glb", scene.ExportPartBytes("glb", target));
        AssertHash(expected, "step", scene.ExportPartBytes("step", target));
        AssertHash(expected, "3mf", scene.ExportPartBytes("3mf", target));
        AssertHash(expected, "stl", scene.ExportPartBytes("stl", target));
        AssertHash(expected, "png", scene.RenderPngBytes(512, "quad", scene: false, partName: target));
        AssertHash(expected, "svg", Encoding.UTF8.GetBytes(scene.RenderBlueprintSvg(partName: target)));
    }

    private static void AssertHash(JsonElement expected, string format, byte[] bytes) =>
        Assert.Equal(expected.GetProperty(format).GetString(), ShortHash(bytes));

    internal static string ShortHash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes))[..16];
}
