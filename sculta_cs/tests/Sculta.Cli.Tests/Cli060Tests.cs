using System;
using System.IO;
using System.Text.Json;
using Sculta.Cli;
using Xunit;

namespace Sculta.Cli.Tests;

public sealed class Cli060Tests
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
    public void Doctor_Reports_Version_And_Formats()
    {
        var (code, stdout, _) = Invoke(["doctor", "--json"]);
        Assert.Equal(CliExitCode.Success, code);
        using JsonDocument doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("0.6.0", doc.RootElement.GetProperty("version").GetString());
        Assert.True(doc.RootElement.GetProperty("import_formats").GetArrayLength() >= 15);
        Assert.True(doc.RootElement.GetProperty("export_formats").GetArrayLength() >= 15);
    }

    [Fact]
    public void Convert_Subcommand_RoundTrips_Sculta_To_Obj_To_Ply_And_Stl()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"sculta_cli_conv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            string scultaPath = Path.Combine(tmp, "part.sculta");
            string objPath = Path.Combine(tmp, "part.obj");
            string plyPath = Path.Combine(tmp, "part.ply");
            string stlPath = Path.Combine(tmp, "part.stl");
            File.WriteAllText(scultaPath, "p = box(2, 3, 4)");

            var (c1, _, _) = Invoke(["convert", scultaPath, objPath]);
            Assert.Equal(CliExitCode.Success, c1);
            Assert.True(File.Exists(objPath));

            var (c2, out2, _) = Invoke(["convert", "--ascii", "--json", objPath, plyPath]);
            Assert.Equal(CliExitCode.Success, c2);
            using (JsonDocument doc = JsonDocument.Parse(out2))
            {
                Assert.Equal("obj", doc.RootElement.GetProperty("input_format").GetString());
                Assert.Equal("ply", doc.RootElement.GetProperty("output_format").GetString());
            }
            Assert.Contains("format ascii 1.0", File.ReadAllText(plyPath), StringComparison.Ordinal);

            var (c3, _, _) = Invoke(["convert", "--to-unit", "mm", plyPath, stlPath]);
            Assert.Equal(CliExitCode.Success, c3);
            Assert.True(new FileInfo(stlPath).Length > 84);
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }

    [Fact]
    public void Ledger_Subcommand_Accounts_Five_Buckets()
    {
        const string journal = """
            {"tool":"eval","ok":true,"images":1,"stale_render":false,"stale_export":true,"args":{"code":"p = box(1,1,1)","out":["a.png"]},"text":"OK rev=r1"}
            {"tool":"eval","ok":false,"images":0,"args":{"code":"bad("},"text":"parse error"}
            {"tool":"inspect","ok":true,"images":0,"args":{"topic":"patterns"},"text":"patterns doc content"}
            {"tool":"export","ok":true,"images":0,"args":{"path":"out.glb"},"text":"exported 1024 bytes"}
            """;

        var (code, stdout, _) = Invoke(["ledger", "--json", "-"], stdinText: journal);
        Assert.Equal(CliExitCode.Success, code);
        using JsonDocument doc = JsonDocument.Parse(stdout);
        JsonElement root = doc.RootElement;
        Assert.Equal(4, root.GetProperty("records").GetInt32());
        Assert.Equal(1, root.GetProperty("errors").GetInt32());
        Assert.Equal(1, root.GetProperty("inline_images").GetInt32());
        Assert.True(root.GetProperty("stale_export_end").GetBoolean());
        JsonElement buckets = root.GetProperty("buckets");
        Assert.True(buckets.GetProperty("skill_docs").GetInt32() > 0);
        Assert.True(buckets.GetProperty("script_source").GetInt32() > 0);
        Assert.True(buckets.GetProperty("retries_after_errors").GetInt32() > 0);
        Assert.True(buckets.GetProperty("diagnostics_renders").GetInt32() >= 350);
        Assert.True(buckets.GetProperty("exports").GetInt32() > 0);
    }

    [Fact]
    public void Spec_Topics_060_Are_Served()
    {
        foreach (string topic in new[] { "patterns", "stdlib", "limits" })
        {
            var (code, stdout, _) = Invoke(["spec", "--topic", topic]);
            Assert.Equal(CliExitCode.Success, code);
            Assert.False(string.IsNullOrWhiteSpace(stdout));
        }
    }
}
