using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Sculta.Application.Observations;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Units;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Sculta.Server;

internal static class ScultaServerApp
{
    private static readonly HashSet<string> ValidInputFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "glb", "obj", "stl",
    };

    private static readonly HashSet<string> ValidOutputFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "json", "text", "glb", "obj", "stl", "3mf", "step", "stp", "png", "svg",
    };

    public static WebApplication Build(
        ServerOptions options,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseUrls(options.Url);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = options.MaxBodyBytes;
            kestrel.Limits.MaxRequestHeaderCount = ServerOptions.MaxHeaderCount;
            kestrel.Limits.MaxRequestHeadersTotalSize = ServerOptions.MaxHeaderBytes;
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
            kestrel.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
        });

        builder.Services.ConfigureHttpJsonOptions(json =>
        {
            json.SerializerOptions.TypeInfoResolverChain.Insert(0, ServerJsonContext.Default);
        });

        var scheduler = new BoundedWorkScheduler(options.Workers, options.MaxQueuedJobs);
        builder.Services.AddSingleton(scheduler);
        builder.Services.AddSingleton(options);

        configureBuilder?.Invoke(builder);

        WebApplication app = builder.Build();

        // Catch oversized bodies (413) and unexpected server faults (500) cleanly as JSON
        app.Use(async (ctx, next) =>
        {
            try
            {
                await next(ctx).ConfigureAwait(false);
            }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                await WriteJsonErrorAsync(ctx, StatusCodes.Status413PayloadTooLarge, "request body exceeds 16 MiB limit")
                    .ConfigureAwait(false);
            }
            catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status431RequestHeaderFieldsTooLarge)
            {
                await WriteJsonErrorAsync(ctx, StatusCodes.Status431RequestHeaderFieldsTooLarge, "request headers too large")
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonErrorAsync(ctx, StatusCodes.Status500InternalServerError, $"internal error: {ex.Message}")
                    .ConfigureAwait(false);
            }
        });

        app.MapGet("/health", (ServerOptions cfg) =>
            Results.Json(
                new HealthResponse("ok", ServerOptions.ServerVersion, cfg.Workers),
                ServerJsonContext.Default.HealthResponse));

        app.MapGet("/spec", (HttpContext ctx) => HandleSpec(ctx));

        app.MapPost("/v1/eval", (HttpContext ctx, BoundedWorkScheduler work, ServerOptions cfg) =>
            HandleEvalAsync(ctx, work, cfg));

        app.MapPost("/v1/process", (HttpContext ctx, BoundedWorkScheduler work, ServerOptions cfg) =>
            HandleProcessAsync(ctx, work, cfg));

        return app;
    }

    private static IResult HandleSpec(HttpContext ctx)
    {
        string? topic = ctx.Request.Query["topic"].ToString();
        if (!string.IsNullOrWhiteSpace(topic))
        {
            try
            {
                return Results.Text(SpecCatalog.GetTopic(topic), "text/plain; charset=utf-8");
            }
            catch (ArgumentException ex)
            {
                return Results.Json(
                    new ErrorResponse(false, ex.Message),
                    ServerJsonContext.Default.ErrorResponse,
                    statusCode: StatusCodes.Status400BadRequest);
            }
        }

        string gbnfRaw = ctx.Request.Query["gbnf"].ToString();
        bool gbnf = gbnfRaw is "1" or "true" or "yes";

        string dialectRaw = ctx.Request.Query["dialect"].ToString();
        Dialect dialect;
        try
        {
            dialect = DialectParser.Parse(string.IsNullOrWhiteSpace(dialectRaw) ? "pipe" : dialectRaw);
        }
        catch (ArgumentException ex)
        {
            return Results.Json(
                new ErrorResponse(false, ex.Message),
                ServerJsonContext.Default.ErrorResponse,
                statusCode: StatusCodes.Status400BadRequest);
        }

        return Results.Text(SpecCatalog.GetSpec(dialect, gbnf), "text/plain; charset=utf-8");
    }

    private static async Task HandleEvalAsync(
        HttpContext ctx,
        BoundedWorkScheduler scheduler,
        ServerOptions options)
    {
        if (ctx.Request.ContentLength is long cl && cl > options.MaxBodyBytes)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status413PayloadTooLarge, "request body exceeds 16 MiB limit")
                .ConfigureAwait(false);
            return;
        }

        EvalRequest? req;
        try
        {
            req = await ReadJsonBodyAsync(ctx, options.MaxBodyBytes, ServerJsonContext.Default.EvalRequest)
                .ConfigureAwait(false);
        }
        catch (PayloadTooLargeException)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status413PayloadTooLarge, "request body exceeds 16 MiB limit")
                .ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, $"invalid JSON request: {ex.Message}")
                .ConfigureAwait(false);
            return;
        }

        if (req is null || string.IsNullOrWhiteSpace(req.Code))
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, "'code' is required")
                .ConfigureAwait(false);
            return;
        }

        string format = (req.Format ?? "json").Trim().ToLowerInvariant();
        if (!ValidOutputFormats.Contains(format))
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, $"unsupported format '{format}'")
                .ConfigureAwait(false);
            return;
        }

        Dialect dialect;
        LengthUnit unit;
        try
        {
            dialect = DialectParser.Parse(req.Dialect ?? "pipe");
            unit = string.IsNullOrWhiteSpace(req.Unit)
                ? LengthUnit.Meter
                : LengthUnitExtensions.Parse(req.Unit);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, ex.Message).ConfigureAwait(false);
            return;
        }

        var decodedAssets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (req.Assets is not null)
        {
            foreach (KeyValuePair<string, string> kv in req.Assets)
            {
                try
                {
                    decodedAssets[kv.Key] = Convert.FromBase64String(kv.Value);
                }
                catch (FormatException)
                {
                    await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, $"invalid base64 in asset '{kv.Key}'")
                        .ConfigureAwait(false);
                    return;
                }
            }
        }

        int size = req.Size ?? 512;
        if (size <= 0 || size > 4096)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, "'size' must be between 1 and 4096")
                .ConfigureAwait(false);
            return;
        }

        string view = (req.View ?? "quad").Trim().ToLowerInvariant();
        bool strict = req.Strict ?? true;
        bool exportScene = req.Scene ?? false;

        (bool accepted, EvalOutcome? outcome) = await scheduler.TryRunAsync(
            () => ExecuteEvalWork(req.Code!, dialect, unit, strict, format, exportScene, req.Part, size, view, decodedAssets),
            ctx.RequestAborted).ConfigureAwait(false);

        if (!accepted)
        {
            ctx.Response.Headers["Retry-After"] = "1";
            await WriteJsonErrorAsync(ctx, StatusCodes.Status503ServiceUnavailable, "worker queue saturated")
                .ConfigureAwait(false);
            return;
        }

        await WriteOutcomeAsync(ctx, outcome!).ConfigureAwait(false);
    }

    private static async Task HandleProcessAsync(
        HttpContext ctx,
        BoundedWorkScheduler scheduler,
        ServerOptions options)
    {
        if (ctx.Request.ContentLength is long cl && cl > options.MaxBodyBytes)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status413PayloadTooLarge, "request body exceeds 16 MiB limit")
                .ConfigureAwait(false);
            return;
        }

        ProcessRequest? req;
        try
        {
            req = await ReadJsonBodyAsync(ctx, options.MaxBodyBytes, ServerJsonContext.Default.ProcessRequest)
                .ConfigureAwait(false);
        }
        catch (PayloadTooLargeException)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status413PayloadTooLarge, "request body exceeds 16 MiB limit")
                .ConfigureAwait(false);
            return;
        }
        catch (Exception ex)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, $"invalid JSON request: {ex.Message}")
                .ConfigureAwait(false);
            return;
        }

        if (req is null || string.IsNullOrWhiteSpace(req.AssetBase64))
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, "'asset_base64' is required")
                .ConfigureAwait(false);
            return;
        }

        string inFmt = (req.InputFormat ?? "glb").Trim().TrimStart('.').ToLowerInvariant();
        if (!ValidInputFormats.Contains(inFmt))
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, $"unsupported input_format '{inFmt}'")
                .ConfigureAwait(false);
            return;
        }

        string outFmt = (req.OutputFormat ?? "glb").Trim().TrimStart('.').ToLowerInvariant();
        if (outFmt is "json" or "text" || !ValidOutputFormats.Contains(outFmt))
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, $"unsupported output_format '{outFmt}'")
                .ConfigureAwait(false);
            return;
        }

        byte[] rawBytes;
        try
        {
            rawBytes = Convert.FromBase64String(req.AssetBase64);
        }
        catch (FormatException)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, "invalid base64 in 'asset_base64'")
                .ConfigureAwait(false);
            return;
        }

        (double Sx, double Sy, double Sz)? scale = null;
        if (req.Scale is JsonElement scaleEl && scaleEl.ValueKind != JsonValueKind.Null)
        {
            if (!TryParseScale(scaleEl, out (double Sx, double Sy, double Sz) parsedScale, out string? scaleErr))
            {
                await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, scaleErr!).ConfigureAwait(false);
                return;
            }

            scale = parsedScale;
        }

        if (req.Decimate is double dec && (!double.IsFinite(dec) || dec <= 0.0 || dec > 1.0))
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, "'decimate' must be in (0, 1]")
                .ConfigureAwait(false);
            return;
        }

        if (req.TargetFaces is int tf && tf <= 0)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, "'target_faces' must be positive")
                .ConfigureAwait(false);
            return;
        }

        LengthUnit unit;
        try
        {
            unit = string.IsNullOrWhiteSpace(req.Unit)
                ? LengthUnit.Meter
                : LengthUnitExtensions.Parse(req.Unit);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, ex.Message).ConfigureAwait(false);
            return;
        }

        int size = req.Size ?? 512;
        if (size <= 0 || size > 4096)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, "'size' must be between 1 and 4096")
                .ConfigureAwait(false);
            return;
        }

        (bool accepted, EvalOutcome? outcome) = await scheduler.TryRunAsync(
            () => ExecuteProcessWork(rawBytes, inFmt, outFmt, unit, size, req.Yup, scale, req.CenterZ0 ?? false, req.Decimate, req.TargetFaces),
            ctx.RequestAborted).ConfigureAwait(false);

        if (!accepted)
        {
            ctx.Response.Headers["Retry-After"] = "1";
            await WriteJsonErrorAsync(ctx, StatusCodes.Status503ServiceUnavailable, "worker queue saturated")
                .ConfigureAwait(false);
            return;
        }

        await WriteOutcomeAsync(ctx, outcome!).ConfigureAwait(false);
    }

    private static EvalOutcome ExecuteEvalWork(
        string code,
        Dialect dialect,
        LengthUnit unit,
        bool strict,
        string format,
        bool exportScene,
        string? partName,
        int size,
        string view,
        Dictionary<string, byte[]> assets)
    {
        long start = Stopwatch.GetTimestamp();
        var policy = ExecutionPolicy.CreateSandboxedServer();
        policy.StrictManifold = strict;

        var scene = new ModelingScene(policy) { Unit = unit };
        foreach (KeyValuePair<string, byte[]> kv in assets)
        {
            scene.Assets[kv.Key] = kv.Value;
        }

        Observation obs;
        try
        {
            obs = ScriptEvaluator.Evaluate(scene, code, dialect, strictOverride: strict);
        }
        catch (Exception ex)
        {
            return EvalOutcome.Error(StatusCodes.Status422UnprocessableEntity, ex.Message);
        }

        double elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        if (format == "json")
        {
            byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(obs, ServerJsonContext.Default.Observation);
            return EvalOutcome.Payload("application/json; charset=utf-8", jsonBytes, elapsedMs, null);
        }

        if (format == "text")
        {
            return EvalOutcome.Payload("text/plain; charset=utf-8", Encoding.UTF8.GetBytes(obs.Text), elapsedMs, null);
        }

        if (obs.BooleanApproximate)
        {
            // A known-perturbed Boolean must be reviewed as JSON before any
            // binary/preview artifact is delivered.
            return EvalOutcome.Error(
                StatusCodes.Status422UnprocessableEntity,
                BooleanApproximation.Code + ": request format=json to review the shifted Boolean before exporting");
        }

        try
        {
            byte[] bytes = ExportPayload(scene, format, exportScene, partName, size, view, "SCULTA MODEL");
            MeshInvariants? inv = ResolveTelemetryInvariants(scene, obs, partName);
            return EvalOutcome.Payload(ContentTypeFor(format), bytes, Stopwatch.GetElapsedTime(start).TotalMilliseconds, inv);
        }
        catch (Exception ex)
        {
            return EvalOutcome.Error(StatusCodes.Status400BadRequest, ex.Message);
        }
    }

    private static EvalOutcome ExecuteProcessWork(
        byte[] rawBytes,
        string inFmt,
        string outFmt,
        LengthUnit unit,
        int size,
        bool? yup,
        (double Sx, double Sy, double Sz)? scale,
        bool centerZ0,
        double? decimateRatio,
        int? targetFaces)
    {
        long start = Stopwatch.GetTimestamp();
        var policy = ExecutionPolicy.CreateSandboxedServer();
        policy.StrictManifold = false;

        var scene = new ModelingScene(policy) { Unit = unit };
        string assetKey = $"__process_input.{inFmt}";
        scene.Assets[assetKey] = rawBytes;

        // Build deterministic Sculta-Pipe transform pipeline so Sculta.Server stays within Layer 5 boundaries
        var script = new StringBuilder(192);
        string yupArg = yup is bool y ? (y ? ", yup=true" : ", yup=false") : string.Empty;
        script.Append($"item = load(\"{assetKey}\"{yupArg})");

        if (scale is (double sx, double sy, double sz))
        {
            script.Append(string.Create(CultureInfo.InvariantCulture,
                $" | scale({sx:G17}, {sy:G17}, {sz:G17})"));
        }

        if (centerZ0)
        {
            script.Append(" | align(x, center, 0) | align(y, center, 0) | align_z0(0)");
        }

        if (decimateRatio is double ratio)
        {
            script.Append(string.Create(CultureInfo.InvariantCulture, $" | decimate(ratio={ratio:G17})"));
        }

        if (targetFaces is int tf)
        {
            script.Append(string.Create(CultureInfo.InvariantCulture, $" | decimate(faces={tf})"));
        }

        Observation obs;
        try
        {
            obs = ScriptEvaluator.Evaluate(scene, script.ToString(), Dialect.Pipe, strictOverride: false);
        }
        catch (Exception ex)
        {
            return EvalOutcome.Error(StatusCodes.Status422UnprocessableEntity, ex.Message);
        }

        try
        {
            byte[] bytes = ExportPayload(scene, outFmt, exportScene: false, partName: "item", size: size, view: "quad", svgTitle: "PROCESSED ITEM");
            MeshInvariants? inv = obs.Parts.GetValueOrDefault("item");
            return EvalOutcome.Payload(ContentTypeFor(outFmt), bytes, Stopwatch.GetElapsedTime(start).TotalMilliseconds, inv);
        }
        catch (Exception ex)
        {
            return EvalOutcome.Error(StatusCodes.Status400BadRequest, ex.Message);
        }
    }

    private static byte[] ExportPayload(
        ModelingScene scene,
        string format,
        bool exportScene,
        string? partName,
        int size,
        string view,
        string svgTitle) =>
        format switch
        {
            "png" => scene.RenderPngBytes(size: size, view: view, scene: exportScene, partName: partName),
            "svg" => Encoding.UTF8.GetBytes(scene.RenderBlueprintSvg(scene: exportScene, partName: partName, title: svgTitle)),
            _ => exportScene
                ? scene.ExportSceneBytes(format)
                : scene.ExportPartBytes(format, partName),
        };

    private static MeshInvariants? ResolveTelemetryInvariants(
        ModelingScene scene,
        Observation obs,
        string? partName)
    {
        string? key = !string.IsNullOrWhiteSpace(partName) ? partName : scene.LastModifiedPartName;
        if (key is not null && obs.Parts.TryGetValue(key, out MeshInvariants? inv))
        {
            return inv;
        }

        foreach (MeshInvariants first in obs.Parts.Values)
        {
            return first;
        }

        return null;
    }

    private static bool TryParseScale(
        JsonElement el,
        out (double Sx, double Sy, double Sz) scale,
        out string? error)
    {
        scale = default;
        error = null;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double uniform))
        {
            scale = (uniform, uniform, uniform);
        }
        else if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() == 3 &&
                 el[0].TryGetDouble(out double sx) &&
                 el[1].TryGetDouble(out double sy) &&
                 el[2].TryGetDouble(out double sz))
        {
            scale = (sx, sy, sz);
        }
        else
        {
            error = "'scale' must be a non-zero number or 3-element array [sx, sy, sz]";
            return false;
        }

        if (!double.IsFinite(scale.Sx) || !double.IsFinite(scale.Sy) || !double.IsFinite(scale.Sz) ||
            Math.Abs(scale.Sx) <= 1e-6 || Math.Abs(scale.Sy) <= 1e-6 || Math.Abs(scale.Sz) <= 1e-6)
        {
            error = "'scale' values must be finite and non-zero";
            return false;
        }

        return true;
    }

    private static async Task<T?> ReadJsonBodyAsync<T>(
        HttpContext ctx,
        int maxBytes,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        using var ms = new MemoryStream();
        byte[] buf = new byte[16384];
        int total = 0;

        while (true)
        {
            int read = await ctx.Request.Body.ReadAsync(buf, ctx.RequestAborted).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                throw new PayloadTooLargeException();
            }

            ms.Write(buf, 0, read);
        }

        ms.Position = 0;
        return JsonSerializer.Deserialize(ms, typeInfo);
    }

    private static async Task WriteOutcomeAsync(HttpContext ctx, EvalOutcome outcome)
    {
        if (outcome.ErrorMessage is not null)
        {
            await WriteJsonErrorAsync(ctx, outcome.StatusCode, outcome.ErrorMessage).ConfigureAwait(false);
            return;
        }

        ctx.Response.StatusCode = outcome.StatusCode;
        ctx.Response.ContentType = outcome.ContentType;
        ctx.Response.Headers["X-Sculta-Exec-Ms"] = outcome.ExecMs.ToString("F2", CultureInfo.InvariantCulture);

        if (outcome.Invariants is MeshInvariants inv)
        {
            ctx.Response.Headers["X-Sculta-Watertight"] = inv.Watertight ? "true" : "false";
            ctx.Response.Headers["X-Sculta-NonManifold"] = inv.NonManifoldEdges.ToString(CultureInfo.InvariantCulture);
            ctx.Response.Headers["X-Sculta-Verts"] = inv.Verts.ToString(CultureInfo.InvariantCulture);
            ctx.Response.Headers["X-Sculta-Faces"] = inv.Faces.ToString(CultureInfo.InvariantCulture);
        }

        await ctx.Response.Body.WriteAsync(outcome.Body, ctx.RequestAborted).ConfigureAwait(false);
    }

    private static async Task WriteJsonErrorAsync(HttpContext ctx, int statusCode, string message)
    {
        ctx.Response.StatusCode = statusCode;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
            new ErrorResponse(false, message),
            ServerJsonContext.Default.ErrorResponse);
        await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted).ConfigureAwait(false);
    }

    private static string ContentTypeFor(string format) => format switch
    {
        "glb" => "model/gltf-binary",
        "stl" => "model/stl",
        "3mf" => "model/3mf",
        "step" or "stp" => "application/step",
        "png" => "image/png",
        "svg" => "image/svg+xml; charset=utf-8",
        _ => "text/plain; charset=utf-8",
    };

    private sealed class PayloadTooLargeException : Exception;

    private sealed record EvalOutcome(
        int StatusCode,
        string ContentType,
        byte[] Body,
        double ExecMs,
        MeshInvariants? Invariants,
        string? ErrorMessage)
    {
        public static EvalOutcome Payload(string contentType, byte[] body, double execMs, MeshInvariants? inv) =>
            new(StatusCodes.Status200OK, contentType, body, execMs, inv, null);

        public static EvalOutcome Error(int statusCode, string message) =>
            new(statusCode, "application/json; charset=utf-8", [], 0.0, null, message);
    }
}

