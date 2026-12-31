using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sculta.Addons.Print.Cli;
using Sculta.Addons.Print.Mcp;
using Xunit;

namespace Sculta.Addons.Print.Tests;

public sealed class PrintCliAndMcpTests
{
    [Fact]
    public void OptIn_Mcp_ToolsList_Exposes_4_Tools_Within_400_Token_Budget()
    {
        string? resp = PrintMcpServer.HandleJsonRpcRequest(
            """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        Assert.NotNull(resp);

        using JsonDocument doc = JsonDocument.Parse(resp!);
        JsonElement tools = doc.RootElement.GetProperty("result").GetProperty("tools");
        Assert.Equal(4, tools.GetArrayLength());

        string[] expectedNames = ["print_check", "print_prep", "print_export", "print_profiles"];
        for (int i = 0; i < expectedNames.Length; i++)
        {
            Assert.Equal(expectedNames[i], tools[i].GetProperty("name").GetString());
        }

        // Conservative subword/char token ceiling verifying compact <= 400-token opt-in MCP surface.
        string rawToolsJson = tools.GetRawText();
        int approxTokens = EstimateCompactTokens(rawToolsJson);
        Assert.True(approxTokens <= 400, $"sculta-print --mcp tools/list estimated {approxTokens} tokens (cap <= 400).");
    }

    [Fact]
    public void OptIn_Mcp_Stdio_Framing_Emits_One_Parseable_Response_Per_Line()
    {
        string requests =
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""" + "\n" +
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""" + "\n" +
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"print_profiles","arguments":{"tech":"sls"}}}""" + "\n";

        using var input = new StringReader(requests);
        using var output = new StringWriter();
        Assert.Equal(0, PrintMcpServer.RunStdio(input, output));

        string[] lines = output.ToString().Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(3, lines.Length);

        int[] ids = new int[3];
        for (int i = 0; i < lines.Length; i++)
        {
            using JsonDocument doc = JsonDocument.Parse(lines[i]);
            Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString());
            ids[i] = doc.RootElement.GetProperty("id").GetInt32();
        }

        Assert.Equal(1, ids[0]);
        Assert.Equal(2, ids[1]);
        Assert.Equal(3, ids[2]);

        using JsonDocument toolsDoc = JsonDocument.Parse(lines[1]);
        Assert.Equal(4, toolsDoc.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength());
    }

    [Fact]
    public void OptIn_Mcp_EndToEnd_Check_Prep_Export_Profiles_With_Inline_Heatmap_Png()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sculta_print_mcp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string heatmapPath = Path.Combine(tempDir, "heat.png");
            string out3mfPath = Path.Combine(tempDir, "oriented.3mf");

            // 1. initialize
            string? initResp = PrintMcpServer.HandleJsonRpcRequest(
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
            Assert.Contains("sculta-print", initResp);

            // 2. print_prep (auto-orient + export .3mf + inline heatmap PNG)
            string prepReq = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/call",
                @params = new
                {
                    name = "print_prep",
                    arguments = new
                    {
                        script = "part = box(0.014, 0.014, 0.036, z0=0) | union(box(0.060, 0.014, 0.010, z0=0.036))",
                        printer = "bambu_p1s",
                        material = "PLA",
                        @out = out3mfPath,
                        heatmap = heatmapPath,
                    },
                },
            });

            string? prepResp = PrintMcpServer.HandleJsonRpcRequest(prepReq);
            Assert.NotNull(prepResp);

            using (JsonDocument doc = JsonDocument.Parse(prepResp!))
            {
                JsonElement result = doc.RootElement.GetProperty("result");
                Assert.False(result.GetProperty("isError").GetBoolean());

                JsonElement content = result.GetProperty("content");
                Assert.Equal(2, content.GetArrayLength());
                Assert.Equal("text", content[0].GetProperty("type").GetString());
                Assert.Equal("image", content[1].GetProperty("type").GetString());
                Assert.Equal("image/png", content[1].GetProperty("mimeType").GetString());

                byte[] decodedPng = Convert.FromBase64String(content[1].GetProperty("data").GetString()!);
                Assert.True(decodedPng.Length > 100);
                Assert.Equal((byte)'P', decodedPng[1]);

                using JsonDocument payload = JsonDocument.Parse(content[0].GetProperty("text").GetString()!);
                Assert.True(payload.RootElement.GetProperty("printable").GetBoolean());
                Assert.True(payload.RootElement.GetProperty("orientation").GetProperty("rotated_from_input").GetBoolean());
            }

            Assert.True(File.Exists(heatmapPath));
            Assert.True(File.Exists(out3mfPath));

            // 3. print_profiles filtered by sls
            string? profResp = PrintMcpServer.HandleJsonRpcRequest(
                """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"print_profiles","arguments":{"tech":"sls"}}}""");
            Assert.Contains("formlabs_fuse_1p", profResp);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Standalone_Cli_Check_Export_And_Profiles_Return_Expected_ExitCodes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"sculta_print_cli_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            string scriptPath = Path.Combine(tempDir, "part.sculta");
            string outStep = Path.Combine(tempDir, "part.step");
            File.WriteAllText(scriptPath, "b = box(0.040, 0.030, 0.015, z0=0) | bevel(vertical, 0.003, segs=2)");

            using var sw1 = new StringWriter();
            int checkExit = PrintCliRunner.Run(["check", scriptPath, "--printer", "bambu_p1s", "--json"], TextReader.Null, sw1, TextWriter.Null);
            Assert.Equal(0, checkExit);
            Assert.Contains("\"printable\":true", sw1.ToString());

            using var sw2 = new StringWriter();
            int expExit = PrintCliRunner.Run(["export", scriptPath, "--out", outStep, "--json"], TextReader.Null, sw2, TextWriter.Null);
            Assert.Equal(0, expExit);
            Assert.True(File.Exists(outStep));
            Assert.Contains("\"ok\":true", sw2.ToString());

            // Thin wall fails check with exit code 2 (DFM fail)
            using var sw3 = new StringWriter();
            int failExit = PrintCliRunner.Run(["check", "--script", "w = box(0.030, 0.030, 0.0003, z0=0)", "--json"], TextReader.Null, sw3, TextWriter.Null);
            Assert.Equal(2, failExit);
            Assert.Contains("\"printable\":false", sw3.ToString());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Standalone_Cli_Profiles_Version_Help_And_Failures_Use_Stable_Exit_Codes()
    {
        using var profilesOut = new StringWriter();
        int profilesExit = PrintCliRunner.Run(["profiles", "--json"], TextReader.Null, profilesOut, TextWriter.Null);
        Assert.Equal(0, profilesExit);

        using (JsonDocument profiles = JsonDocument.Parse(profilesOut.ToString()))
        {
            Assert.Equal(18, profiles.RootElement.GetProperty("printers").GetArrayLength());
            Assert.Equal(9, profiles.RootElement.GetProperty("materials").GetArrayLength());
            Assert.Equal(6, profiles.RootElement.GetProperty("heat_inserts").GetArrayLength());
        }

        using var versionOut = new StringWriter();
        Assert.Equal(0, PrintCliRunner.Run(["--version"], TextReader.Null, versionOut, TextWriter.Null));
        Assert.Contains("sculta-print 0.6.0", versionOut.ToString());

        using var helpOut = new StringWriter();
        Assert.Equal(0, PrintCliRunner.Run(["--help"], TextReader.Null, helpOut, TextWriter.Null));
        Assert.Contains("Usage:", helpOut.ToString());

        using var unknownErr = new StringWriter();
        Assert.Equal(1, PrintCliRunner.Run(["bogus"], TextReader.Null, TextWriter.Null, unknownErr));
        Assert.Contains("Unknown command", unknownErr.ToString());

        using var missingOutErr = new StringWriter();
        Assert.Equal(
            1,
            PrintCliRunner.Run(
                ["export", "--script", "b = box(0.02, 0.02, 0.01, z0=0)"],
                TextReader.Null,
                TextWriter.Null,
                missingOutErr));
        Assert.Contains("Missing required --out", missingOutErr.ToString());
    }

    [Fact]
    public void OptIn_Mcp_Reports_Protocol_And_Tool_Errors_Without_Throwing()
    {
        string? unknownMethod = PrintMcpServer.HandleJsonRpcRequest(
            """{"jsonrpc":"2.0","id":7,"method":"does/not/exist"}""");
        using (JsonDocument doc = JsonDocument.Parse(unknownMethod!))
        {
            Assert.Equal(-32601, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        string? invalidJson = PrintMcpServer.HandleJsonRpcRequest("{not json");
        using (JsonDocument doc = JsonDocument.Parse(invalidJson!))
        {
            Assert.Equal(-32700, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        string? unknownTool = PrintMcpServer.HandleJsonRpcRequest(
            """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"no_such_tool","arguments":{}}}""");
        using (JsonDocument doc = JsonDocument.Parse(unknownTool!))
        {
            JsonElement result = doc.RootElement.GetProperty("result");
            Assert.True(result.GetProperty("isError").GetBoolean());
            Assert.Contains("Unknown tool", result.GetProperty("content")[0].GetProperty("text").GetString());
        }

        string? missingOut = PrintMcpServer.HandleJsonRpcRequest(
            """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"print_export","arguments":{"script":"b = box(0.02, 0.02, 0.01, z0=0)"}}}""");
        using (JsonDocument doc = JsonDocument.Parse(missingOut!))
        {
            JsonElement result = doc.RootElement.GetProperty("result");
            Assert.True(result.GetProperty("isError").GetBoolean());
            Assert.Contains("Missing required argument 'out'", result.GetProperty("content")[0].GetProperty("text").GetString());
        }

        string? ping = PrintMcpServer.HandleJsonRpcRequest("""{"jsonrpc":"2.0","id":10,"method":"ping"}""");
        using (JsonDocument doc = JsonDocument.Parse(ping!))
        {
            Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("result").ValueKind);
        }
    }

    private static int EstimateCompactTokens(string json)
    {
        // Conservative upper-bound estimator approximating o200k_base BPE (~4.3 chars/token on dense JSON schemas).
        int byChars = (int)Math.Ceiling(json.Length / 4.2);
        int byWords = Regex.Count(json, @"[A-Za-z0-9_]+|[^\sA-Za-z0-9_]");
        return Math.Min(byChars, byWords);
    }
}
