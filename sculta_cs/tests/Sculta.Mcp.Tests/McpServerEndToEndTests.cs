using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Sculta.Mcp;
using Xunit;

namespace Sculta.Mcp.Tests;

public sealed class McpServerEndToEndTests
{
    [Fact]
    public void NineRequestWorkflow_CoversFusedEvalInspectTxBatchedExportLintAndJournal()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"sculta_mcp_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);

        try
        {
            string isoPng = Path.Combine(tmp, "scene_iso.png");
            string sceneGlb = Path.Combine(tmp, "scene.glb");
            string frontPng = Path.Combine(tmp, "front.png");
            string partGlb = Path.Combine(tmp, "part.glb");
            string blueprintSvg = Path.Combine(tmp, "drawing.svg");
            string logPath = Path.Combine(tmp, "session.jsonl");

            var options = new McpCliOptions(
                ShowHelp: false,
                ShowVersion: false,
                LogPath: logPath,
                AllowFsImport: true,
                FsImportRoot: null,
                Roots: []);

            string Esc(string p) => JsonEncodedText.Encode(p).ToString();

            string evalLine = """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"eval","arguments":{"code":"p0 = box(1,1,1,at=(0,0,0))\np1 = box(1,1,1,at=(3,0,0))\np2 = box(1,1,1,at=(6,0,0))","scene":true,"view":"iso","size":128,"out":["__ISO_PNG__","__SCENE_GLB__","__BLUEPRINT_SVG__"]}}}"""
                .Replace("__ISO_PNG__", Esc(isoPng), StringComparison.Ordinal)
                .Replace("__SCENE_GLB__", Esc(sceneGlb), StringComparison.Ordinal)
                .Replace("__BLUEPRINT_SVG__", Esc(blueprintSvg), StringComparison.Ordinal);

            string exportLine = """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"export","arguments":{"paths":["__FRONT_PNG__","__PART_GLB__"],"scene":true,"view":"front","size":128}}}"""
                .Replace("__FRONT_PNG__", Esc(frontPng), StringComparison.Ordinal)
                .Replace("__PART_GLB__", Esc(partGlb), StringComparison.Ordinal);

            string script = string.Join('\n',
            [
                // 1. initialize
                """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""",
                // notification (must emit ZERO responses)
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                // 2. tools/list
                """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
                // 3. fused eval + out[] (iso PNG + GLB + SVG)
                evalLine,
                // 4. inspect(topic="deform")
                """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"inspect","arguments":{"topic":"deform"}}}""",
                // 5. inspect(part="p2") single-part drill-down
                """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"inspect","arguments":{"part":"p2"}}}""",
                // 6. tx checkpoint
                """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"tx","arguments":{"action":"checkpoint","tag":"v1"}}}""",
                // 7. delta-first incremental eval editing only p1 -> collapses p0, p2 & flags stale render/export
                """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"eval","arguments":{"code":"p1 = box(2,1,1,at=(3,0,0))"}}}""",
                // 8. batched export(paths[]) with named front view + GLB
                exportLine,
                // 9. inspect(lint=true)
                """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"inspect","arguments":{"lint":true}}}""",
            ]);

            using var stdin = new StringReader(script);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var loop = new McpServerLoop(options, stderr);
            int rc = loop.Run(stdin, stdout);

            Assert.Equal(0, rc);
            Assert.Equal(string.Empty, stderr.ToString());

            string[] responseLines = stdout.ToString()
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(9, responseLines.Length);

            using JsonDocument r1 = JsonDocument.Parse(responseLines[0]);
            Assert.Equal("2024-11-05", r1.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());

            // Verify exactly 4 tools in strict order
            using JsonDocument r2 = JsonDocument.Parse(responseLines[1]);
            JsonElement tools = r2.RootElement.GetProperty("result").GetProperty("tools");
            string[] names = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
            Assert.Equal(["eval", "inspect", "tx", "export"], names);

            // Compactness sanity check (< 3,200 UTF-8 chars correlates well below 800 o200k tokens)
            Assert.True(McpToolSchema.ToolsArrayJson.Length < 3_200,
                $"Tools schema unexpectedly bloated: {McpToolSchema.ToolsArrayJson.Length} chars");

            // Responses 3..9 must all report isError: false
            for (int idx = 2; idx < 9; idx++)
            {
                using JsonDocument r = JsonDocument.Parse(responseLines[idx]);
                Assert.False(r.RootElement.GetProperty("result").GetProperty("isError").GetBoolean(), responseLines[idx]);
            }

            // Response 3: fused eval + out[] -> text + inline base64 PNG
            using JsonDocument r3 = JsonDocument.Parse(responseLines[2]);
            JsonElement c3 = r3.RootElement.GetProperty("result").GetProperty("content");
            Assert.Equal(2, c3.GetArrayLength());
            string r3Text = c3[0].GetProperty("text").GetString()!;
            Assert.Contains("WT=ok", r3Text, StringComparison.Ordinal);
            Assert.Contains("scene iso preview", r3Text, StringComparison.Ordinal);
            Assert.Equal("image", c3[1].GetProperty("type").GetString());
            Assert.Equal("image/png", c3[1].GetProperty("mimeType").GetString());
            byte[] decodedPng3 = Convert.FromBase64String(c3[1].GetProperty("data").GetString()!);
            Assert.Equal([0x89, 0x50, 0x4E, 0x47], decodedPng3[..4]);

            // Response 4: lazy topic spec
            using JsonDocument r4 = JsonDocument.Parse(responseLines[3]);
            Assert.Contains("solidify", r4.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);

            // Response 5: single-part drill-down omits p0/p1 and includes sync:
            using JsonDocument r5 = JsonDocument.Parse(responseLines[4]);
            string partText = r5.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.Contains("p2:", partText, StringComparison.Ordinal);
            Assert.DoesNotContain("p0:", partText, StringComparison.Ordinal);
            Assert.Contains("sync: rev=", partText, StringComparison.Ordinal);

            // Response 7: delta-first incremental eval collapses p0, p2 & emits stale render/export
            using JsonDocument r7 = JsonDocument.Parse(responseLines[6]);
            string incText = r7.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.Contains("unchanged(2): p0, p2 (all WT=ok)", incText, StringComparison.Ordinal);
            Assert.Contains("(stale)", incText, StringComparison.Ordinal);

            // Response 8: batched export(paths[]) returns inline front PNG + writes GLB
            using JsonDocument r8 = JsonDocument.Parse(responseLines[7]);
            JsonElement c8 = r8.RootElement.GetProperty("result").GetProperty("content");
            Assert.Equal(2, c8.GetArrayLength());
            Assert.Equal("image", c8[1].GetProperty("type").GetString());
            Assert.True(new FileInfo(isoPng).Length > 200);
            Assert.True(new FileInfo(frontPng).Length > 200);
            Assert.True(new FileInfo(sceneGlb).Length > 200);
            Assert.True(new FileInfo(partGlb).Length > 200);
            Assert.True(new FileInfo(blueprintSvg).Length > 200);

            // Response 9: inspect(lint=true) reports clean lint
            using JsonDocument r9 = JsonDocument.Parse(responseLines[8]);
            string lintText = r9.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.Contains("OK lint: 0 findings", lintText, StringComparison.Ordinal);

            // Verify JSONL session journal (7 tool calls: r1..r7)
            string[] journalLines = File.ReadAllLines(logPath);
            Assert.Equal(7, journalLines.Length);
            using JsonDocument j1 = JsonDocument.Parse(journalLines[0]);
            using JsonDocument j5 = JsonDocument.Parse(journalLines[4]); // incremental eval -> stale
            using JsonDocument j6 = JsonDocument.Parse(journalLines[5]); // batched export -> clears staleness
            Assert.Equal("r1", j1.RootElement.GetProperty("rec").GetString());
            Assert.Equal(1, j1.RootElement.GetProperty("images").GetInt32());
            Assert.True(j5.RootElement.GetProperty("stale_render").GetBoolean());
            Assert.False(j6.RootElement.GetProperty("stale_render").GetBoolean());
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);
        }
    }

    [Fact]
    public void JsonRpcProtocolErrors_AndToolErrorScent_ReturnExactCodes()
    {
        var options = new McpCliOptions(false, false, null, AllowFsImport: false, FsImportRoot: null, Roots: []);
        using var stderr = new StringWriter();
        var loop = new McpServerLoop(options, stderr);

        // -32700 Parse error
        string? parseErr = loop.ProcessLine("{broken json");
        using (JsonDocument d = JsonDocument.Parse(parseErr!))
        {
            Assert.Equal(-32700, d.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        // -32600 Invalid Request
        string? invalidReq = loop.ProcessLine("""{"jsonrpc":"2.0","id":"req-1"}""");
        using (JsonDocument d = JsonDocument.Parse(invalidReq!))
        {
            Assert.Equal("req-1", d.RootElement.GetProperty("id").GetString());
            Assert.Equal(-32600, d.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        // -32601 Method not found
        string? notFound = loop.ProcessLine("""{"jsonrpc":"2.0","id":10,"method":"unknown/method"}""");
        using (JsonDocument d = JsonDocument.Parse(notFound!))
        {
            Assert.Equal(-32601, d.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        // -32602 Invalid params
        string? badParams = loop.ProcessLine("""{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{}}""");
        using (JsonDocument d = JsonDocument.Parse(badParams!))
        {
            Assert.Equal(-32602, d.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        // Tool-level error scent: unknown tool & bad tx action & disabled FS import
        string? unknownTool = loop.ProcessLine("""{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"evl","arguments":{}}}""");
        using (JsonDocument d = JsonDocument.Parse(unknownTool!))
        {
            Assert.True(d.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Contains("did you mean 'eval'", d.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        }

        string? fsBlocked = loop.ProcessLine("""{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"eval","arguments":{"code":"a = load(\"secret.obj\")"}}}""");
        using (JsonDocument d = JsonDocument.Parse(fsBlocked!))
        {
            Assert.True(d.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Contains("disabled", d.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
