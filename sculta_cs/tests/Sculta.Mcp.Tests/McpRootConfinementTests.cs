using System;
using System.IO;
using System.Text.Json;
using Sculta.Mcp;
using Xunit;

namespace Sculta.Mcp.Tests;

public sealed class McpRootConfinementTests
{
    [Fact]
    public void RootArgs_FailClosedOnInvalidFolderOrBlankEnv()
    {
        string missing = Path.Combine(Path.GetTempPath(), "sculta-mcp-missing-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<ArgumentException>(() => McpCliOptions.Parse(["--root"], _ => null));
        Assert.Throws<ArgumentException>(() => McpCliOptions.Parse(["--root="], _ => null));
        Assert.Throws<ArgumentException>(() => McpCliOptions.Parse(["--root", missing], _ => null));
        Assert.Throws<ArgumentException>(() => McpCliOptions.Parse([], key => key == "SCULTA_MCP_ROOT" ? missing : null));
    }

    [Fact]
    public void Export_RefusesWholeBatchWhenAnyPathEscapesRoot()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "sculta-mcp-roots-" + Guid.NewGuid().ToString("N"));
        string allowed = Path.Combine(baseDir, "allowed");
        string outside = Path.Combine(baseDir, "outside");
        Directory.CreateDirectory(allowed);
        Directory.CreateDirectory(outside);

        try
        {
            var opts = McpCliOptions.Parse(["--root", allowed], _ => null);
            var loop = new McpServerLoop(opts, TextWriter.Null);

            string? evalResp = loop.ProcessLine("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"eval","arguments":{"code":"p = box(1,1,1)"}}}""");
            Assert.NotNull(evalResp);

            string insidePath = Path.Combine(allowed, "ok.stl");
            string escapePath = Path.Combine(allowed, "..", "outside", "bad.stl");
            string escapedJson = JsonSerializer.Serialize(new[] { insidePath, escapePath });
            string? expResp = loop.ProcessLine(
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"export\",\"arguments\":{\"paths\":" + escapedJson + "}}}");

            Assert.NotNull(expResp);
            Assert.Contains("\"isError\":true", expResp, StringComparison.Ordinal);
            Assert.Contains("outside the allowed --root", expResp, StringComparison.Ordinal);
            Assert.False(File.Exists(insidePath));
            Assert.False(File.Exists(Path.Combine(outside, "bad.stl")));
        }
        finally
        {
            try
            {
                Directory.Delete(baseDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
