using System;
using System.IO;
using System.Text.Json;
using Sculta.Addons.Print.Cli;
using Sculta.Addons.Print.Dfm;
using Sculta.Addons.Print.Loading;
using Sculta.Addons.Print.Mcp;
using Sculta.Addons.Print.Units;
using Sculta.Primitives.Units;
using Xunit;

namespace Sculta.Addons.Print.Tests;

public sealed class PrintM6DeltaTests
{
    [Theory]
    [InlineData("glb", "m")]
    [InlineData(".GLB", "m")]
    [InlineData("gltf", "m")]
    [InlineData(".gltf", "m")]
    [InlineData("3mf", "mm")]
    [InlineData("step", "mm")]
    [InlineData("stp", "mm")]
    [InlineData("stl", "mm")]
    [InlineData("obj", "mm")]
    [InlineData("", "mm")]
    public void ExportFormatOutputUnit_MatchesSpec(string ext, string expected)
    {
        Assert.Equal(expected, PrintUnitBridge.ExportFormatOutputUnit(ext));
    }

    [Fact]
    public void LoadedGeometry_CarriesMeshUnit_ForScripts()
    {
        LoadedGeometry geom = PrintInputLoader.LoadFormaScript(
            "units(\"mm\"); b = box(20, 20, 10, z0=0)",
            "unit_test.sculta",
            UnitMode.Auto);

        Assert.Equal(LengthUnit.Millimeter, geom.MeshUnit);
        Assert.Equal(1.0, geom.UnitScale.ScaleToMm, precision: 9);
    }

    [Fact]
    public void Cli_DetailModes_IncludeFaces_And_ExportOutputUnit()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sculta_print_wp17_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string script = "b = box(0.030, 0.030, 0.015, z0=0)";

            // summary
            using var summaryOut = new StringWriter();
            Assert.Equal(0, PrintCliRunner.Run(["check", "--script", script, "--json", "--detail", "summary"], TextReader.Null, summaryOut, TextWriter.Null));
            using (JsonDocument doc = JsonDocument.Parse(summaryOut.ToString()))
            {
                Assert.True(doc.RootElement.GetProperty("printable").GetBoolean());
                Assert.True(doc.RootElement.TryGetProperty("issue_count", out _));
                Assert.False(doc.RootElement.TryGetProperty("face_severities", out _));
                Assert.False(doc.RootElement.TryGetProperty("issues", out _));
            }

            // compact (default)
            using var compactOut = new StringWriter();
            Assert.Equal(0, PrintCliRunner.Run(["check", "--script", script, "--json", "--detail=compact"], TextReader.Null, compactOut, TextWriter.Null));
            using (JsonDocument doc = JsonDocument.Parse(compactOut.ToString()))
            {
                Assert.True(doc.RootElement.TryGetProperty("issues", out _));
                Assert.True(doc.RootElement.TryGetProperty("stats", out _));
                Assert.False(doc.RootElement.TryGetProperty("face_severities", out _));
            }

            // full via --include-faces
            using var fullOut = new StringWriter();
            Assert.Equal(0, PrintCliRunner.Run(["check", "--script", script, "--json", "--include-faces"], TextReader.Null, fullOut, TextWriter.Null));
            using (JsonDocument doc = JsonDocument.Parse(fullOut.ToString()))
            {
                Assert.True(doc.RootElement.TryGetProperty("face_severities", out JsonElement sevs));
                Assert.True(sevs.GetArrayLength() > 0);
            }

            // export --json includes format & output_unit
            string outGlb = Path.Combine(tempDir, "part.glb");
            string out3mf = Path.Combine(tempDir, "part.3mf");

            using var glbOut = new StringWriter();
            Assert.Equal(0, PrintCliRunner.Run(["export", "--script", script, "--out", outGlb, "--json"], TextReader.Null, glbOut, TextWriter.Null));
            using (JsonDocument doc = JsonDocument.Parse(glbOut.ToString()))
            {
                Assert.Equal("glb", doc.RootElement.GetProperty("format").GetString());
                Assert.Equal("m", doc.RootElement.GetProperty("output_unit").GetString());
            }

            using var mfOut = new StringWriter();
            Assert.Equal(0, PrintCliRunner.Run(["export", "--script", script, "--out", out3mf, "--json"], TextReader.Null, mfOut, TextWriter.Null));
            using (JsonDocument doc = JsonDocument.Parse(mfOut.ToString()))
            {
                Assert.Equal("3mf", doc.RootElement.GetProperty("format").GetString());
                Assert.Equal("mm", doc.RootElement.GetProperty("output_unit").GetString());
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DfmReport_CompactAndSummaryRecords_ProjectCorrectly()
    {
        LoadedGeometry geom = PrintInputLoader.LoadFormaScript(
            "w = box(0.030, 0.030, 0.0003, z0=0)",
            "thin.sculta",
            UnitMode.Auto);
        var printer = Profiles.PrintCatalog.GetPrinter(Profiles.PrintCatalog.DefaultPrinterId);
        var material = Profiles.PrintCatalog.DefaultMaterialForPrinter(printer);
        DfmReport report = DfmAuditor.Audit(geom, printer, material, DfmOptions.Default);

        CompactDfmReport compact = CompactDfmReport.From(report);
        Assert.Equal(report.Printable, compact.Printable);
        Assert.Equal(report.Issues.Length, compact.Issues.Length);

        SummaryDfmReport summary = SummaryDfmReport.From(report);
        Assert.Equal(report.Printable, summary.Printable);
        Assert.Equal(report.Issues.Length, summary.IssueCount);
    }

    [Fact]
    public void Mcp_RootConfinement_RejectsEscapes_And_InvalidFlagsExit2()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"sculta_print_root_{Guid.NewGuid():N}");
        string allowed = Path.Combine(tempRoot, "allowed");
        string outside = Path.Combine(tempRoot, "outside");
        Directory.CreateDirectory(allowed);
        Directory.CreateDirectory(outside);

        try
        {
            string badRootExitErr = Path.Combine(tempRoot, "does_not_exist");
            using var err1 = new StringWriter();
            Assert.Equal(2, PrintCliRunner.Run(["--mcp", "--root", badRootExitErr], TextReader.Null, TextWriter.Null, err1));
            Assert.Contains("not a folder", err1.ToString());

            using var err2 = new StringWriter();
            Assert.Equal(2, PrintCliRunner.Run(["--mcp", "--bogus"], TextReader.Null, TextWriter.Null, err2));
            Assert.Contains("only accepts --root", err2.ToString());

            string outsideScript = Path.Combine(outside, "secret.sculta");
            File.WriteAllText(outsideScript, "b = box(0.02, 0.02, 0.01, z0=0)");
            string outsideOut = Path.Combine(outside, "escape.3mf");

            // Read outside root rejected
            string readReq = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "tools/call",
                @params = new { name = "print_check", arguments = new { path = outsideScript } },
            });
            string? readResp = PrintMcpServer.HandleJsonRpcRequest(readReq, [allowed]);
            using (JsonDocument doc = JsonDocument.Parse(readResp!))
            {
                Assert.True(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
                Assert.Contains("outside the allowed --root", doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
            }

            // Write outside root rejected before writing
            string writeReq = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/call",
                @params = new
                {
                    name = "print_export",
                    arguments = new { script = "b = box(0.02, 0.02, 0.01, z0=0)", @out = outsideOut },
                },
            });
            string? writeResp = PrintMcpServer.HandleJsonRpcRequest(writeReq, [allowed]);
            using (JsonDocument doc = JsonDocument.Parse(writeResp!))
            {
                Assert.True(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
                Assert.Contains("outside the allowed --root", doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
            }

            Assert.False(File.Exists(outsideOut));

            // In-root write succeeds and emits output_unit
            string okOut = Path.Combine(allowed, "ok.glb");
            string okReq = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new
                {
                    name = "print_export",
                    arguments = new { script = "b = box(0.02, 0.02, 0.01, z0=0)", @out = okOut },
                },
            });
            string? okResp = PrintMcpServer.HandleJsonRpcRequest(okReq, [allowed]);
            using (JsonDocument doc = JsonDocument.Parse(okResp!))
            {
                Assert.False(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
                using JsonDocument payload = JsonDocument.Parse(doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
                Assert.Equal("m", payload.RootElement.GetProperty("output_unit").GetString());
            }

            Assert.True(File.Exists(okOut));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
