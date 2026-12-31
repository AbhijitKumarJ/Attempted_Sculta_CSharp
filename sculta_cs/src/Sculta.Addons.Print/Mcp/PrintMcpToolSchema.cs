namespace Sculta.Addons.Print.Mcp;

public static class PrintMcpToolSchema
{
    public const string ProtocolVersion = "2024-11-05";
    public const string ServerName = "sculta-print";
    public const string ServerVersion = "0.6.0";

    /// <summary>
    /// Compact single-line tools/list JSON array (~360 tokens by the conservative
    /// character/word estimator used by the CLI/MCP acceptance test). The schema
    /// must stay on one line because the stdio transport is newline-delimited.
    /// </summary>
    public const string ToolsListJson = """[{"name":"print_check","description":"Run 9-check print DFM on .sculta/.glb/.stl/.obj or script; optional heatmap PNG.","inputSchema":{"type":"object","properties":{"path":{"type":"string"},"script":{"type":"string"},"printer":{"type":"string"},"material":{"type":"string"},"unit":{"type":"string","enum":["auto","m","mm"]},"heatmap":{"type":"string"},"size":{"type":"integer"}}}},{"name":"print_prep","description":"Auto-orient onto z0=0, audit, and optionally export or heatmap.","inputSchema":{"type":"object","properties":{"path":{"type":"string"},"script":{"type":"string"},"printer":{"type":"string"},"material":{"type":"string"},"unit":{"type":"string","enum":["auto","m","mm"]},"out":{"type":"string"},"heatmap":{"type":"string"},"modifiers":{"type":"array","items":{"type":"string"}}}}},{"name":"print_export","description":"Export millimeter multi-color .3mf or .step/.stl/.obj/.glb.","inputSchema":{"type":"object","required":["out"],"properties":{"path":{"type":"string"},"script":{"type":"string"},"out":{"type":"string"},"printer":{"type":"string"},"material":{"type":"string"},"unit":{"type":"string","enum":["auto","m","mm"]},"orient":{"type":"boolean"},"modifiers":{"type":"array","items":{"type":"string"}}}}},{"name":"print_profiles","description":"List or inspect 18 printers, 9 materials, 6 heat-set inserts.","inputSchema":{"type":"object","properties":{"tech":{"type":"string","enum":["fdm","msla","sls"]},"printer":{"type":"string"},"material":{"type":"string"},"insert":{"type":"string"}}}}]""";
}
