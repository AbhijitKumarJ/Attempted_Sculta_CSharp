using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sculta.Cli;

internal sealed record LedgerBuckets(
    [property: JsonPropertyName("skill_docs")] int SkillDocs,
    [property: JsonPropertyName("script_source")] int ScriptSource,
    [property: JsonPropertyName("retries_after_errors")] int RetriesAfterErrors,
    [property: JsonPropertyName("diagnostics_renders")] int DiagnosticsRenders,
    [property: JsonPropertyName("exports")] int Exports)
{
    public int Total => SkillDocs + ScriptSource + RetriesAfterErrors + DiagnosticsRenders + Exports;

    public (string Name, int Tokens) Largest()
    {
        (string Name, int Tokens)[] entries =
        [
            ("skill_docs", SkillDocs),
            ("script_source", ScriptSource),
            ("retries_after_errors", RetriesAfterErrors),
            ("diagnostics_renders", DiagnosticsRenders),
            ("exports", Exports),
        ];

        (string Name, int Tokens) best = ("none", 0);
        foreach (var e in entries)
        {
            if (e.Tokens > best.Tokens)
            {
                best = e;
            }
        }

        return best;
    }
}

internal sealed record LedgerReport(
    [property: JsonPropertyName("records")] int Records,
    [property: JsonPropertyName("errors")] int Errors,
    [property: JsonPropertyName("retries")] int Retries,
    [property: JsonPropertyName("inline_images")] int InlineImages,
    [property: JsonPropertyName("stale_render_end")] bool StaleRenderEnd,
    [property: JsonPropertyName("stale_export_end")] bool StaleExportEnd,
    [property: JsonPropertyName("largest_bucket")] string LargestBucket,
    [property: JsonPropertyName("total_direct_tokens")] int TotalDirectTokens,
    [property: JsonPropertyName("buckets")] LedgerBuckets Buckets);

/// <summary>
/// Five-bucket token ledger analyzer for Sculta MCP JSONL journals (upstream <c>sculta-cli/src/ledger.rs</c>).
/// </summary>
internal static class SessionLedger
{
    public const int DefaultMcpSchemaTokens = 900;
    public const int DefaultVisionTokensPerImage = 350;

    public static LedgerReport AnalyzeJsonl(
        string rawJsonl,
        int schemaTokens = DefaultMcpSchemaTokens,
        IReadOnlyList<string>? skillFiles = null,
        int? visionTokensPerImage = null)
    {
        int skillDocs = schemaTokens;
        int scriptSource = 0;
        int retriesAfterErrors = 0;
        int diagnosticsRenders = 0;
        int exports = 0;

        if (skillFiles is not null)
        {
            foreach (string path in skillFiles)
            {
                if (File.Exists(path))
                {
                    skillDocs += EstimateTokens(File.ReadAllText(path));
                }
            }
        }

        int records = 0;
        int errors = 0;
        int retries = 0;
        int inlineImages = 0;
        bool prevFailed = false;
        bool staleRenderEnd = false;
        bool staleExportEnd = false;
        int visPerImg = visionTokensPerImage ?? DefaultVisionTokensPerImage;

        string[] lines = rawJsonl.Split('\n');
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;

            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) continue;
            records++;

            string tool = GetString(root, "tool");
            bool ok = !root.TryGetProperty("ok", out JsonElement okEl) || okEl.ValueKind != JsonValueKind.False;
            string text = GetString(root, "text");
            int images = root.TryGetProperty("images", out JsonElement imgEl) && imgEl.TryGetInt32(out int ic) ? ic : 0;
            inlineImages += images;

            if (root.TryGetProperty("stale_render", out JsonElement srEl) && srEl.ValueKind == JsonValueKind.True) staleRenderEnd = true;
            else if (srEl.ValueKind == JsonValueKind.False) staleRenderEnd = false;

            if (root.TryGetProperty("stale_export", out JsonElement seEl) && seEl.ValueKind == JsonValueKind.True) staleExportEnd = true;
            else if (seEl.ValueKind == JsonValueKind.False) staleExportEnd = false;

            JsonElement args = root.TryGetProperty("args", out JsonElement argsEl) ? argsEl : default;
            int argsTokens = args.ValueKind == JsonValueKind.Object ? EstimateTokens(args.GetRawText()) : 0;
            int textTokens = EstimateTokens(text);
            int codeTokens = args.ValueKind == JsonValueKind.Object ? EstimateTokens(GetString(args, "code")) : 0;

            bool isRetry = !ok || prevFailed;
            if (!ok)
            {
                errors++;
                retriesAfterErrors += argsTokens + textTokens;
                prevFailed = true;
                continue;
            }

            if (prevFailed)
            {
                retries++;
                retriesAfterErrors += argsTokens;
                prevFailed = false;
            }

            switch (tool)
            {
                case "eval":
                    scriptSource += codeTokens > 0 ? codeTokens : argsTokens;
                    diagnosticsRenders += textTokens + (images * visPerImg);
                    if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("out", out _))
                    {
                        exports += 12;
                    }
                    break;

                case "inspect":
                    if (args.ValueKind == JsonValueKind.Object && !string.IsNullOrEmpty(GetString(args, "topic")))
                    {
                        skillDocs += textTokens;
                    }
                    else
                    {
                        diagnosticsRenders += textTokens;
                    }
                    break;

                case "export":
                case "print_export":
                    exports += argsTokens + textTokens;
                    diagnosticsRenders += images * visPerImg;
                    break;

                case "print_profiles":
                    skillDocs += textTokens;
                    break;

                default:
                    diagnosticsRenders += argsTokens + textTokens + (images * visPerImg);
                    break;
            }
        }

        var buckets = new LedgerBuckets(skillDocs, scriptSource, retriesAfterErrors, diagnosticsRenders, exports);
        var largest = buckets.Largest();
        return new LedgerReport(
            Records: records,
            Errors: errors,
            Retries: retries,
            InlineImages: inlineImages,
            StaleRenderEnd: staleRenderEnd,
            StaleExportEnd: staleExportEnd,
            LargestBucket: largest.Name,
            TotalDirectTokens: buckets.Total,
            Buckets: buckets);
    }

    public static string FormatText(LedgerReport r)
    {
        var sb = new StringBuilder();
        sb.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"ledger: records={r.Records} errors={r.Errors} retries={r.Retries} images={r.InlineImages} total={r.TotalDirectTokens} tok (largest={r.LargestBucket})\n");
        sb.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"  skill_docs:           {r.Buckets.SkillDocs}\n");
        sb.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"  script_source:        {r.Buckets.ScriptSource}\n");
        sb.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"  retries_after_errors: {r.Buckets.RetriesAfterErrors}\n");
        sb.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"  diagnostics_renders:  {r.Buckets.DiagnosticsRenders}\n");
        sb.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"  exports:              {r.Buckets.Exports}");
        if (r.StaleRenderEnd || r.StaleExportEnd)
        {
            sb.Append(System.Globalization.CultureInfo.InvariantCulture,
                $"\n  stale: render={r.StaleRenderEnd} export={r.StaleExportEnd}");
        }

        return sb.ToString();
    }

    private static int EstimateTokens(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        return (Encoding.UTF8.GetByteCount(s) + 3) / 4;
    }

    private static string GetString(JsonElement obj, string prop) =>
        obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(prop, out JsonElement el) &&
        el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : string.Empty;
}
