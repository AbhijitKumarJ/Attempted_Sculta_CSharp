using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Sculta.Mcp;

internal sealed record McpToolResult(
    bool IsError,
    string Text,
    List<byte[]> PngBlocks)
{
    public static McpToolResult Ok(string text, List<byte[]>? pngBlocks = null) =>
        new(IsError: false, text, pngBlocks ?? []);

    public static McpToolResult Error(string message) =>
        new(IsError: true, message, []);
}

internal static class McpProtocolWriter
{
    public const int ParseErrorCode = -32700;
    public const int InvalidRequestCode = -32600;
    public const int MethodNotFoundCode = -32601;
    public const int InvalidParamsCode = -32602;

    public static string BuildInitializeResponse(JsonElement? id) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("result");
            w.WriteString("protocolVersion", McpCliOptions.ProtocolVersion);
            w.WriteStartObject("capabilities");
            w.WriteStartObject("tools");
            w.WriteEndObject();
            w.WriteStartObject("prompts");
            w.WriteEndObject();
            w.WriteStartObject("resources");
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartObject("serverInfo");
            w.WriteString("name", McpCliOptions.ServerName);
            w.WriteString("version", McpCliOptions.ServerVersion);
            w.WriteEndObject();
            w.WriteEndObject();
        });

    public static string BuildPingResponse(JsonElement? id) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("result");
            w.WriteEndObject();
        });

    public static string BuildToolsListResponse(JsonElement? id) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("result");
            w.WritePropertyName("tools");
            McpToolSchema.WriteToolsArray(w);
            w.WriteEndObject();
        });

    public static string BuildPromptsListResponse(JsonElement? id) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("result");
            w.WriteStartArray("prompts");
            w.WriteStartObject();
            w.WriteString("name", "design_part");
            w.WriteString("description", "Start a parametric Sculta-Pipe part with strict manifold verification.");
            w.WriteStartArray("arguments");
            w.WriteStartObject();
            w.WriteString("name", "brief");
            w.WriteString("description", "What to design.");
            w.WriteBoolean("required", false);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        });

    public static string BuildPromptGetResponse(JsonElement? id, string name, string brief) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("result");
            w.WriteString("description", name);
            w.WriteStartArray("messages");
            w.WriteStartObject();
            w.WriteString("role", "user");
            w.WriteStartObject("content");
            w.WriteString("type", "text");
            w.WriteString("text", string.IsNullOrWhiteSpace(brief)
                ? "Design a watertight manifold Sculta-Pipe part using eval(strict=true) and inspect(lint=true)."
                : $"Design a watertight manifold Sculta-Pipe model for: {brief}. Use eval(strict=true) and inspect(lint=true).");
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        });

    public static string BuildResourcesListResponse(JsonElement? id) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("result");
            w.WriteStartArray("resources");
            w.WriteStartObject();
            w.WriteString("uri", "sculta://spec/pipe");
            w.WriteString("name", "Sculta-Pipe spec");
            w.WriteString("description", "Compact Sculta-Pipe 0.6.0 reference.");
            w.WriteString("mimeType", "text/plain");
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        });

    public static string BuildResourceReadResponse(JsonElement? id, string uri, string text) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("result");
            w.WriteStartArray("contents");
            w.WriteStartObject();
            w.WriteString("uri", uri);
            w.WriteString("mimeType", "text/plain");
            w.WriteString("text", text);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        });

    public static string BuildToolCallResponse(JsonElement? id, McpToolResult res) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("result");
            w.WriteStartArray("content");

            w.WriteStartObject();
            w.WriteString("type", "text");
            w.WriteString("text", res.Text);
            w.WriteEndObject();

            if (!res.IsError)
            {
                for (int i = 0; i < res.PngBlocks.Count; i++)
                {
                    byte[] png = res.PngBlocks[i];
                    if (png.Length == 0)
                    {
                        continue;
                    }

                    w.WriteStartObject();
                    w.WriteString("type", "image");
                    w.WriteString("data", Convert.ToBase64String(png));
                    w.WriteString("mimeType", "image/png");
                    w.WriteEndObject();
                }
            }

            w.WriteEndArray();
            w.WriteBoolean("isError", res.IsError);
            w.WriteEndObject();
        });

    public static string BuildErrorResponse(JsonElement? id, int code, string message) =>
        WriteEnvelope(id, w =>
        {
            w.WriteStartObject("error");
            w.WriteNumber("code", code);
            w.WriteString("message", message);
            w.WriteEndObject();
        });

    private static string WriteEnvelope(JsonElement? id, Action<Utf8JsonWriter> writeBody)
    {
        using var ms = new MemoryStream(512);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            if (id is JsonElement idEl && idEl.ValueKind != JsonValueKind.Undefined)
            {
                idEl.WriteTo(w);
            }
            else
            {
                w.WriteNullValue();
            }

            writeBody(w);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
