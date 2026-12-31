using System;
using System.IO;
using System.Text.Json;
using Sculta.Mcp;
using Xunit;

namespace Sculta.Mcp.Tests;

public sealed class Mcp060Tests
{
    private static McpServerLoop CreateLoop()
    {
        var opts = new McpCliOptions(
            ShowHelp: false,
            ShowVersion: false,
            LogPath: null,
            AllowFsImport: true,
            FsImportRoot: null,
            Roots: []);
        return new McpServerLoop(opts, TextWriter.Null);
    }

    [Fact]
    public void Prompts_And_Resources_Capabilities_Work()
    {
        McpServerLoop loop = CreateLoop();

        string? initResp = loop.ProcessLine("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        using (JsonDocument doc = JsonDocument.Parse(initResp!))
        {
            JsonElement caps = doc.RootElement.GetProperty("result").GetProperty("capabilities");
            Assert.True(caps.TryGetProperty("tools", out _));
            Assert.True(caps.TryGetProperty("prompts", out _));
            Assert.True(caps.TryGetProperty("resources", out _));
        }

        string? promptsResp = loop.ProcessLine("""{"jsonrpc":"2.0","id":2,"method":"prompts/list"}""");
        Assert.Contains("design_part", promptsResp!, StringComparison.Ordinal);

        string? promptGet = loop.ProcessLine("""{"jsonrpc":"2.0","id":3,"method":"prompts/get","params":{"name":"design_part","arguments":{"brief":"gear bracket"}}}""");
        Assert.Contains("gear bracket", promptGet!, StringComparison.Ordinal);

        string? resList = loop.ProcessLine("""{"jsonrpc":"2.0","id":4,"method":"resources/list"}""");
        Assert.Contains("sculta://spec/pipe", resList!, StringComparison.Ordinal);

        string? resRead = loop.ProcessLine("""{"jsonrpc":"2.0","id":5,"method":"resources/read","params":{"uri":"sculta://spec/pipe"}}""");
        Assert.Contains("Sculta-Pipe", resRead!, StringComparison.Ordinal);
    }

    [Fact]
    public void Eval_InlineFalse_Skips_Base64_Png_Block_And_Inspect_Serves_060_Topics()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"sculta_mcp060_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            string pngPath = Path.Combine(tmp, "out.png");
            string escPng = JsonEncodedText.Encode(pngPath).ToString();
            McpServerLoop loop = CreateLoop();

            string? evalResp = loop.ProcessLine(
                """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"eval","arguments":{"code":"p = box(2,2,2)","inline":false,"mode":"wire","size":128,"view":"iso","out":["__PNG__"]}}}"""
                    .Replace("__PNG__", escPng, StringComparison.Ordinal));
            Assert.True(File.Exists(pngPath));
            using (JsonDocument doc = JsonDocument.Parse(evalResp!))
            {
                JsonElement content = doc.RootElement.GetProperty("result").GetProperty("content");
                Assert.Equal(1, content.GetArrayLength());
            }

            foreach (string topic in new[] { "patterns", "stdlib", "limits" })
            {
                string? topicResp = loop.ProcessLine(
                    """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"inspect","arguments":{"topic":"__TOPIC__"}}}"""
                        .Replace("__TOPIC__", topic, StringComparison.Ordinal));
                using JsonDocument tDoc = JsonDocument.Parse(topicResp!);
                Assert.False(tDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            }
        }
        finally
        {
            Directory.Delete(tmp, recursive: true);
        }
    }
}
