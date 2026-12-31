using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Language;

namespace Sculta.Mcp;

internal static class McpToolSchema
{
    private static readonly Lazy<string> s_toolsArrayJson = new(BuildToolsArrayJson);

    public static string ToolsArrayJson => s_toolsArrayJson.Value;

    public static void WriteToolsArray(Utf8JsonWriter w)
    {
        w.WriteStartArray();

        // 1. eval — embeds compact Sculta-Pipe spec (~485 tokens) + fused out[] export/render
        w.WriteStartObject();
        w.WriteString("name", "eval");
        w.WriteString("description", $"Sculta-Pipe; out[] exports.\n{SpecCatalog.SpecPipe}");
        w.WriteStartObject("inputSchema");
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        WriteSimpleProp(w, "code", "string");
        WriteSimpleProp(w, "strict", "boolean");
        WriteStringArrayProp(w, "out");
        WriteSimpleProp(w, "scene", "boolean");
        WriteSimpleProp(w, "inline", "boolean");
        WriteSimpleProp(w, "mode", "string");
        WriteSimpleProp(w, "size", "integer");
        WriteSimpleProp(w, "view", "string");
        w.WriteEndObject();
        w.WriteStartArray("required");
        w.WriteStringValue("code");
        w.WriteEndArray();
        w.WriteEndObject();
        w.WriteEndObject();

        // 2. inspect — invariants, single-part drill-down, Layer A lint, or lazy topic spec
        w.WriteStartObject();
        w.WriteString("name", "inspect");
        w.WriteString("description", "Invariants, lint, or topic spec.");
        w.WriteStartObject("inputSchema");
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        w.WriteStartObject("topic");
        w.WriteString("type", "string");
        w.WriteStartArray("enum");
        w.WriteStringValue("patterns");
        w.WriteStringValue("deform");
        w.WriteStringValue("curves");
        w.WriteStringValue("uv");
        w.WriteStringValue("normals");
        w.WriteStringValue("remesh");
        w.WriteStringValue("scene");
        w.WriteStringValue("stdlib");
        w.WriteStringValue("limits");
        w.WriteEndArray();
        w.WriteString("description", "Spec topic.");
        w.WriteEndObject();
        WriteSimpleProp(w, "part", "string");
        WriteSimpleProp(w, "lint", "boolean");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();

        // 3. tx — O(1) copy-on-write snapshot control
        w.WriteStartObject();
        w.WriteString("name", "tx");
        w.WriteString("description", "CoW snapshot.");
        w.WriteStartObject("inputSchema");
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        w.WriteStartObject("action");
        w.WriteString("type", "string");
        w.WriteStartArray("enum");
        w.WriteStringValue("checkpoint");
        w.WriteStringValue("rollback");
        w.WriteStringValue("undo");
        w.WriteStringValue("reset");
        w.WriteEndArray();
        w.WriteEndObject();
        WriteSimpleProp(w, "tag", "string");
        w.WriteEndObject();
        w.WriteStartArray("required");
        w.WriteStringValue("action");
        w.WriteEndArray();
        w.WriteEndObject();
        w.WriteEndObject();

        // 4. export — single path or batched paths[] across 8 formats + 7 named camera views
        w.WriteStartObject();
        w.WriteString("name", "export");
        w.WriteString("description", "Export .glb/.step/.3mf/.stl/.obj/.svg/.blend/.png.");
        w.WriteStartObject("inputSchema");
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        WriteSimpleProp(w, "path", "string");
        WriteStringArrayProp(w, "paths");
        WriteSimpleProp(w, "part", "string");
        WriteSimpleProp(w, "scene", "boolean", "All parts.");
        WriteSimpleProp(w, "inline", "boolean", "Embed PNG.");
        WriteSimpleProp(w, "mode", "string", "shaded|section|wire|scale");
        WriteSimpleProp(w, "size", "integer", "PNG px.");
        WriteSimpleProp(w, "view", "string", "quad|front|back|right|left|top|iso");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteEndArray();
    }

    private static void WriteSimpleProp(
        Utf8JsonWriter w,
        string name,
        string type,
        string? description = null)
    {
        w.WriteStartObject(name);
        w.WriteString("type", type);
        if (description is not null)
        {
            w.WriteString("description", description);
        }

        w.WriteEndObject();
    }

    private static void WriteStringArrayProp(Utf8JsonWriter w, string name)
    {
        w.WriteStartObject(name);
        w.WriteString("type", "array");
        w.WriteStartObject("items");
        w.WriteString("type", "string");
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static string BuildToolsArrayJson()
    {
        using var ms = new MemoryStream(2048);
        using (var w = new Utf8JsonWriter(ms))
        {
            WriteToolsArray(w);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
