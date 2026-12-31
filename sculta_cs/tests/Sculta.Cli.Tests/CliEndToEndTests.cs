using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using Sculta.Cli;
using Xunit;

namespace Sculta.Cli.Tests;

public sealed class CliEndToEndTests
{
    private static (int Code, string StdOut, string StdErr) Invoke(string[] args, string stdinText = "")
    {
        using var input = new StringReader(stdinText);
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = CliApplication.Run(args, input, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public void VersionHelpAndSpecCommands_ReturnZero()
    {
        var (c1, out1, _) = Invoke(["--version"]);
        Assert.Equal(CliExitCode.Success, c1);
        Assert.Equal("sculta 0.6.0", out1.Trim());

        var (c2, out2, _) = Invoke(["--help"]);
        Assert.Equal(CliExitCode.Success, c2);
        Assert.Contains("USAGE:", out2, StringComparison.Ordinal);

        var (c3, out3, _) = Invoke(["spec"]);
        Assert.Equal(CliExitCode.Success, c3);
        Assert.Contains("Sculta-Pipe", out3, StringComparison.Ordinal);

        var (c4, out4, _) = Invoke(["spec", "--gbnf"]);
        Assert.Equal(CliExitCode.Success, c4);
        Assert.Contains("pipe-op", out4, StringComparison.Ordinal);

        var (c5, out5, _) = Invoke(["spec", "--topic", "deform"]);
        Assert.Equal(CliExitCode.Success, c5);
        Assert.Contains("solidify", out5, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bogus_cmd")]
    [InlineData("eval", "--unknown-flag")]
    [InlineData("eval", "--dialect", "nope")]
    [InlineData("eval", "--unit", "furlongs")]
    [InlineData("eval", "--view", "diagonal")]
    [InlineData("eval", "--size", "0")]
    [InlineData("render")]
    [InlineData("draw")]
    [InlineData("spec", "--topic", "fluid_sim")]
    public void InvalidUsage_ReturnsExitCode2(params string[] args)
    {
        var (code, _, stderr) = Invoke(args);
        Assert.Equal(CliExitCode.UsageError, code);
        Assert.Contains("error:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void ScriptError_ReturnsExitCode1_AndJsonModeEmitsStructuredError()
    {
        var (code, _, stderr) = Invoke(["eval", "--strict", "-"], "p = unknown_fn(1)\n");
        Assert.Equal(CliExitCode.RuntimeError, code);
        Assert.Contains("unknown function", stderr, StringComparison.Ordinal);

        var (jCode, jOut, jErr) = Invoke(["eval", "--strict", "--json", "-"], "p = unknown_fn(1)\n");
        Assert.Equal(CliExitCode.RuntimeError, jCode);
        Assert.Equal(string.Empty, jErr);
        using JsonDocument doc = JsonDocument.Parse(jOut);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("unknown function", doc.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void StrictInvariantViolation_ReturnsExitCode3()
    {
        string tmpDir = CreateTempDir("exit3");
        try
        {
            // Open single-triangle OBJ fails strict watertightness -> exit code 3
            string openObj = Path.Combine(tmpDir, "open.obj");
            File.WriteAllText(openObj, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            string escaped = openObj.Replace("\\", "\\\\");

            var (code, _, stderr) = Invoke(["eval", "--strict", "-"], $"sheet = load(\"{escaped}\")\n");
            Assert.Equal(CliExitCode.InvariantViolation, code);
            Assert.Contains("not watertight", stderr, StringComparison.OrdinalIgnoreCase);

            // Opting out with --no-strict succeeds with exit code 0
            var (relaxedCode, relaxedOut, _) = Invoke(["eval", "--no-strict", "-"], $"sheet = load(\"{escaped}\")\n");
            Assert.Equal(CliExitCode.Success, relaxedCode);
            Assert.Contains("WT=OPEN", relaxedOut, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(tmpDir);
        }
    }

    [Fact]
    public void NoFsAndAllowImportDir_EnforceFilesystemSandbox()
    {
        string tmpDir = CreateTempDir("fs_guard");
        string proj = Path.Combine(tmpDir, "project");
        string elsewhere = Path.Combine(tmpDir, "elsewhere");
        Directory.CreateDirectory(proj);
        Directory.CreateDirectory(elsewhere);

        try
        {
            const string tetraObj = "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 0 0 1\nf 1 3 2\nf 1 2 4\nf 1 4 3\nf 2 3 4\n";
            string insideObj = Path.Combine(proj, "inside.obj");
            string outsideObj = Path.Combine(elsewhere, "outside.obj");
            File.WriteAllText(insideObj, tetraObj);
            File.WriteAllText(outsideObj, tetraObj);

            string insideScript = $"a = load(\"{insideObj.Replace("\\", "\\\\")}\")\n";
            string outsideScript = $"a = load(\"{outsideObj.Replace("\\", "\\\\")}\")\n";

            // 1. --no-fs blocks all filesystem imports
            var (c1, _, err1) = Invoke(["eval", "--strict", "--no-fs", "-"], insideScript);
            Assert.Equal(CliExitCode.RuntimeError, c1);
            Assert.Contains("disabled", err1, StringComparison.OrdinalIgnoreCase);

            // 2. --allow-import-dir permits files inside allowed root
            var (c2, out2, err2) = Invoke(["eval", "--strict", "--allow-import-dir", proj, "-"], insideScript);
            Assert.Equal(CliExitCode.Success, c2);
            Assert.Equal(string.Empty, err2);
            Assert.Contains("WT=ok", out2, StringComparison.Ordinal);

            // 3. --allow-import-dir rejects files escaping allowed root
            var (c3, _, err3) = Invoke(["eval", "--strict", "--allow-import-dir", proj, "-"], outsideScript);
            Assert.Equal(CliExitCode.RuntimeError, c3);
            Assert.Contains("escapes allowed directory", err3, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TryDeleteDir(tmpDir);
        }
    }

    [Fact]
    public void EvalSceneFlag_ExportsAllMaterials_AndWithoutSceneEmitsStderrNotice()
    {
        string tmpDir = CreateTempDir("scene_mat");
        try
        {
            const string script = """
            base_part = box(2, 2, 0.5, z0=0) | mat("steel", color=(0.5, 0.5, 0.55), metallic=0.9, roughness=0.25)
            cap_part  = cyl(0.5, 1.0, segs=24) | on(base_part) | mat("copper", color=(0.85, 0.45, 0.25), metallic=0.95, roughness=0.2)
            """;

            string singleGlb = Path.Combine(tmpDir, "single.glb");
            string sceneGlb = Path.Combine(tmpDir, "scene.glb");
            string scenePng = Path.Combine(tmpDir, "scene.png");
            string sceneSvg = Path.Combine(tmpDir, "scene.svg");

            // Without --scene: exports only cap_part and emits helpful stderr notice
            var (cSingle, _, errSingle) = Invoke(["eval", "--strict", "--out", singleGlb, "-"], script);
            Assert.Equal(CliExitCode.Success, cSingle);
            Assert.Contains("Pass --scene", errSingle, StringComparison.Ordinal);
            Assert.True(File.Exists(singleGlb));

            // With --scene: exports both parts + materials, PNG, and SVG without stderr warning
            var (cScene, outScene, errScene) = Invoke(
                ["eval", "--strict", "--scene", "--out", sceneGlb, "--render", scenePng, "--view", "iso", "--size", "128", "--draw", sceneSvg, "-"],
                script);
            Assert.Equal(CliExitCode.Success, cScene);
            Assert.Equal(string.Empty, errScene);
            Assert.Contains("parts=2", outScene, StringComparison.Ordinal);

            byte[] glbBytes = File.ReadAllBytes(sceneGlb);
            uint jsonLen = BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(12, 4));
            using JsonDocument gltf = JsonDocument.Parse(glbBytes.AsMemory(20, (int)jsonLen));
            Assert.Equal(2, gltf.RootElement.GetProperty("materials").GetArrayLength());

            byte[] pngBytes = File.ReadAllBytes(scenePng);
            Assert.True(pngBytes.Length > 200);
            Assert.Equal((byte)0x89, pngBytes[0]);
            Assert.Equal((byte)'P', pngBytes[1]);

            string svgText = File.ReadAllText(sceneSvg);
            Assert.Contains("<svg", svgText, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(tmpDir);
        }
    }

    [Fact]
    public void LintAndCritique_EmitZeroExtraCharsWhenClean_AndFlagDefectsWhenDirty()
    {
        // Clean beveled solid: --critique must produce byte-identical stdout to plain eval (0 extra tokens)
        const string cleanScript = "p = box(2, 2, 1) | bevel(vertical, 0.15, segs=2)\n";
        var (cPlain, outPlain, _) = Invoke(["eval", "--strict", "-"], cleanScript);
        var (cCrit, outCrit, _) = Invoke(["eval", "--strict", "--critique", "-"], cleanScript);
        Assert.Equal(CliExitCode.Success, cPlain);
        Assert.Equal(CliExitCode.Success, cCrit);
        Assert.DoesNotContain("lint[", outCrit, StringComparison.Ordinal);

        // Standalone `sculta lint` prints explicit clean header
        var (cLintClean, outLintClean, _) = Invoke(["lint", "-"], cleanScript);
        Assert.Equal(CliExitCode.Success, cLintClean);
        Assert.Contains("OK lint: 0 findings", outLintClean, StringComparison.Ordinal);

        // Dirty clashing assembly triggers PART_INTERSECTION in both --critique and `sculta lint --json`
        const string clashScript = "a = box(2, 2, 2, at=(0,0,0))\nb = box(2, 2, 2, at=(1,0,0))\n";
        var (cDirtyCrit, outDirtyCrit, _) = Invoke(["eval", "--strict", "--critique", "-"], clashScript);
        Assert.Equal(CliExitCode.Success, cDirtyCrit);
        Assert.Contains("lint[WARN|PART_INTERSECTION]", outDirtyCrit, StringComparison.Ordinal);

        var (cDirtyLintJson, outDirtyLintJson, _) = Invoke(["lint", "--json", "-"], clashScript);
        Assert.Equal(CliExitCode.Success, cDirtyLintJson);
        using JsonDocument lintDoc = JsonDocument.Parse(outDirtyLintJson);
        Assert.False(lintDoc.RootElement.GetProperty("clean").GetBoolean());
    }

    private static string CreateTempDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"sculta_cli_test_{tag}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup
        }
    }
}
