using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Application.Sessions;

namespace Sculta.Mcp;

internal sealed class McpSessionJournal
{
    private readonly string? _logPath;
    private readonly TextWriter _stderr;
    private int _recSeq;

    public McpSessionJournal(string? logPath, TextWriter stderr)
    {
        _logPath = string.IsNullOrWhiteSpace(logPath) ? null : logPath;
        _stderr = stderr;
    }

    public bool IsEnabled => _logPath is not null;

    public void Record(
        string tool,
        JsonElement args,
        ModelingScene scene,
        McpToolResult result,
        double elapsedMs)
    {
        if (_logPath is null)
        {
            return;
        }

        _recSeq++;
        string firstLine = ExtractSummaryLine(result.Text);
        int imageCount = result.IsError ? 0 : result.PngBlocks.Count;
        double roundedMs = Math.Round(elapsedMs, 2);

        using var ms = new MemoryStream(512);
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("rec", $"r{_recSeq}");
            w.WriteString("tool", tool);
            w.WriteNumber("rev", scene.Revision);
            w.WriteNumber("ms", roundedMs);
            w.WriteBoolean("ok", !result.IsError);
            w.WriteBoolean("stale_render", scene.IsStaleSinceRender);
            w.WriteBoolean("stale_export", scene.IsStaleSinceExport);
            w.WriteNumber("images", imageCount);

            w.WritePropertyName("args");
            if (args.ValueKind != JsonValueKind.Undefined)
            {
                args.WriteTo(w);
            }
            else
            {
                w.WriteStartObject();
                w.WriteEndObject();
            }

            w.WriteString("summary", firstLine);
            w.WriteString("text", result.Text);
            w.WriteEndObject();
        }

        string line = Encoding.UTF8.GetString(ms.ToArray()) + "\n";

        try
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(_logPath));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.AppendAllText(_logPath, line, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            // Non-fatal: journaling failures must never disrupt the stdio JSON-RPC session
            _stderr.WriteLine($"warn: failed to append MCP journal '{_logPath}': {ex.Message}");
        }
    }

    private static string ExtractSummaryLine(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        int nl = text.IndexOf('\n');
        return nl >= 0 ? text[..nl].TrimEnd('\r') : text;
    }
}
