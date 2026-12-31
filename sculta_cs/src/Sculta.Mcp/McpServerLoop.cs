using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;

namespace Sculta.Mcp;

internal sealed class McpServerLoop
{
    private readonly ModelingScene _scene;
    private readonly McpSessionJournal _journal;

    public McpServerLoop(McpCliOptions options, TextWriter stderr)
    {
        var policy = ExecutionPolicy.CreateLocalDefault();
        policy.AllowFsImport = options.AllowFsImport;
        policy.FsImportRoot = options.FsImportRoot;
        policy.FsImportRoots = options.Roots;

        _scene = new ModelingScene(policy);
        _journal = new McpSessionJournal(options.LogPath, stderr);
    }

    public int Run(TextReader stdin, TextWriter stdout)
    {
        string? line;
        while ((line = stdin.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string? response = ProcessLine(line);
            if (response is not null)
            {
                stdout.WriteLine(response);
                stdout.Flush();
            }
        }

        return 0;
    }

    internal string? ProcessLine(string line)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            return McpProtocolWriter.BuildErrorResponse(
                id: null,
                code: McpProtocolWriter.ParseErrorCode,
                message: $"Parse error: {ex.Message}");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return McpProtocolWriter.BuildErrorResponse(
                    id: null,
                    code: McpProtocolWriter.InvalidRequestCode,
                    message: "Invalid Request: JSON-RPC message must be an object.");
            }

            bool hasId = root.TryGetProperty("id", out JsonElement idEl);
            JsonElement? id = hasId ? idEl : null;

            if (!root.TryGetProperty("method", out JsonElement methodEl) ||
                methodEl.ValueKind != JsonValueKind.String)
            {
                return McpProtocolWriter.BuildErrorResponse(
                    id: id,
                    code: McpProtocolWriter.InvalidRequestCode,
                    message: "Invalid Request: missing string 'method'.");
            }

            string method = methodEl.GetString() ?? string.Empty;

            // JSON-RPC 2.0 notifications carry no "id" and must not emit a response
            if (!hasId)
            {
                return null;
            }

            return method switch
            {
                "initialize" => McpProtocolWriter.BuildInitializeResponse(id),
                "ping" => McpProtocolWriter.BuildPingResponse(id),
                "tools/list" => McpProtocolWriter.BuildToolsListResponse(id),
                "tools/call" => HandleToolsCall(id, root),
                "prompts/list" => McpProtocolWriter.BuildPromptsListResponse(id),
                "prompts/get" => HandlePromptsGet(id, root),
                "resources/list" => McpProtocolWriter.BuildResourcesListResponse(id),
                "resources/read" => HandleResourcesRead(id, root),
                _ => McpProtocolWriter.BuildErrorResponse(
                    id: id,
                    code: McpProtocolWriter.MethodNotFoundCode,
                    message: $"Method not found: '{method}'."),
            };
        }
    }

    private string HandleToolsCall(JsonElement? id, JsonElement request)
    {
        if (!request.TryGetProperty("params", out JsonElement paramEl) ||
            paramEl.ValueKind != JsonValueKind.Object)
        {
            return McpProtocolWriter.BuildErrorResponse(
                id: id,
                code: McpProtocolWriter.InvalidParamsCode,
                message: "Invalid params: 'params' must be an object.");
        }

        if (!paramEl.TryGetProperty("name", out JsonElement nameEl) ||
            nameEl.ValueKind != JsonValueKind.String)
        {
            return McpProtocolWriter.BuildErrorResponse(
                id: id,
                code: McpProtocolWriter.InvalidParamsCode,
                message: "Invalid params: missing string tool 'name'.");
        }

        string toolName = nameEl.GetString() ?? string.Empty;
        JsonElement argsEl = paramEl.TryGetProperty("arguments", out JsonElement a) ? a : default;

        long start = Stopwatch.GetTimestamp();
        McpToolResult result = McpToolDispatcher.Dispatch(_scene, toolName, argsEl);
        double elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        _journal.Record(toolName, argsEl, _scene, result, elapsedMs);
        return McpProtocolWriter.BuildToolCallResponse(id, result);
    }

    private static string HandlePromptsGet(JsonElement? id, JsonElement request)
    {
        string name = "design_part";
        string brief = string.Empty;
        if (request.TryGetProperty("params", out JsonElement p) && p.ValueKind == JsonValueKind.Object)
        {
            if (p.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String)
                name = n.GetString() ?? "design_part";
            if (p.TryGetProperty("arguments", out JsonElement a) && a.ValueKind == JsonValueKind.Object &&
                a.TryGetProperty("brief", out JsonElement b) && b.ValueKind == JsonValueKind.String)
                brief = b.GetString() ?? string.Empty;
        }
        return McpProtocolWriter.BuildPromptGetResponse(id, name, brief);
    }

    private static string HandleResourcesRead(JsonElement? id, JsonElement request)
    {
        string uri = string.Empty;
        if (request.TryGetProperty("params", out JsonElement p) && p.ValueKind == JsonValueKind.Object &&
            p.TryGetProperty("uri", out JsonElement u) && u.ValueKind == JsonValueKind.String)
        {
            uri = u.GetString() ?? string.Empty;
        }
        if (uri == "sculta://spec/pipe")
        {
            return McpProtocolWriter.BuildResourceReadResponse(id, uri, Sculta.Language.SpecCatalog.SpecPipe);
        }
        return McpProtocolWriter.BuildErrorResponse(id, McpProtocolWriter.InvalidParamsCode, $"Unknown resource URI '{uri}'.");
    }
}
