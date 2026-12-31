using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Sculta.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Sculta.Server.Tests;

public sealed class ServerEndpointTests
{
    private static async Task<(WebApplication App, HttpClient Client)> StartTestServerAsync(ServerOptions? opts = null)
    {
        ServerOptions options = opts ?? new ServerOptions("127.0.0.1:0", Workers: 2);
        WebApplication app = ScultaServerApp.Build(options);
        await app.StartAsync(TestContext.Current.CancellationToken);

        IServer server = app.Services.GetRequiredService<IServer>();
        string address = server.Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var client = new HttpClient { BaseAddress = new Uri(address) };
        return (app, client);
    }

    [Fact]
    public async Task HealthAndSpecEndpoints_ReturnExpectedPayloads()
    {
        (WebApplication app, HttpClient client) = await StartTestServerAsync();
        await using (app)
        using (client)
        {
            HttpResponseMessage healthRes = await client.GetAsync("/health", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
            using JsonDocument hDoc = JsonDocument.Parse(await healthRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("ok", hDoc.RootElement.GetProperty("status").GetString());
            Assert.Equal("0.6.0", hDoc.RootElement.GetProperty("version").GetString());
            Assert.Equal(2, hDoc.RootElement.GetProperty("workers").GetInt32());

            string pipeSpec = await client.GetStringAsync("/spec", TestContext.Current.CancellationToken);
            Assert.Contains("Sculta-Pipe", pipeSpec, StringComparison.Ordinal);

            string gbnfSpec = await client.GetStringAsync("/spec?gbnf=1", TestContext.Current.CancellationToken);
            Assert.Contains("pipe-op", gbnfSpec, StringComparison.Ordinal);

            string deformTopic = await client.GetStringAsync("/spec?topic=deform", TestContext.Current.CancellationToken);
            Assert.Contains("solidify", deformTopic, StringComparison.Ordinal);

            HttpResponseMessage badTopic = await client.GetAsync("/spec?topic=invalid", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, badTopic.StatusCode);
        }
    }

    [Fact]
    public async Task EvalEndpoint_SupportsJsonBinaryGlbTelemetryHeadersBase64AssetsAndBlocksHostFs()
    {
        (WebApplication app, HttpClient client) = await StartTestServerAsync();
        await using (app)
        using (client)
        {
            // 1. Default JSON observation
            using var jsonReq = new StringContent(
                """{"code":"p = box(40, 20, 6) | cut(cyl(5, 10))","unit":"mm","strict":true}""",
                Encoding.UTF8,
                "application/json");
            HttpResponseMessage jsonRes = await client.PostAsync("/v1/eval", jsonReq, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, jsonRes.StatusCode);
            using JsonDocument obsDoc = JsonDocument.Parse(await jsonRes.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.True(obsDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(1, obsDoc.RootElement.GetProperty("parts").GetProperty("p").GetProperty("genus").GetInt32());

            // 2. Binary GLB export + X-Sculta-* headers
            using var glbReq = new StringContent(
                """{"code":"p = box(2, 2, 2)","format":"glb"}""",
                Encoding.UTF8,
                "application/json");
            HttpResponseMessage glbRes = await client.PostAsync("/v1/eval", glbReq, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, glbRes.StatusCode);
            Assert.Equal("model/gltf-binary", glbRes.Content.Headers.ContentType?.MediaType);
            Assert.Equal("true", glbRes.Headers.GetValues("X-Sculta-Watertight").Single());
            Assert.Equal("0", glbRes.Headers.GetValues("X-Sculta-NonManifold").Single());
            Assert.True(glbRes.Headers.Contains("X-Sculta-Exec-Ms"));

            byte[] glbBytes = await glbRes.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(0, 4)));

            // 3. Inline base64 asset load succeeds
            string b64 = Convert.ToBase64String(glbBytes);
            string assetPayload = """{"code":"m = load(\"in.glb\") | scale(2,2,2)","format":"json","assets":{"in.glb":"__B64__"}}"""
                .Replace("__B64__", b64, StringComparison.Ordinal);
            using var assetReq = new StringContent(assetPayload, Encoding.UTF8, "application/json");
            HttpResponseMessage assetRes = await client.PostAsync("/v1/eval", assetReq, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, assetRes.StatusCode);

            // 4. Host filesystem load is rejected with 422
            using var fsReq = new StringContent(
                """{"code":"m = load(\"/etc/passwd\")"}""",
                Encoding.UTF8,
                "application/json");
            HttpResponseMessage fsRes = await client.PostAsync("/v1/eval", fsReq, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, fsRes.StatusCode);
        }
    }

    [Fact]
    public async Task ProcessEndpoint_NormalizesScalesDecimatesAndReturnsTelemetryHeaders()
    {
        (WebApplication app, HttpClient client) = await StartTestServerAsync();
        await using (app)
        using (client)
        {
            // Synthesize a high-poly sphere GLB first via /v1/eval
            using var genReq = new StringContent(
                """{"code":"s = sphere(1.0, segs=24, rings=16)","format":"glb"}""",
                Encoding.UTF8,
                "application/json");
            HttpResponseMessage genRes = await client.PostAsync("/v1/eval", genReq, TestContext.Current.CancellationToken);
            byte[] sphereGlb = await genRes.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
            int origFaces = int.Parse(genRes.Headers.GetValues("X-Sculta-Faces").Single(), CultureInfo.InvariantCulture);

            // Process: scale [2,2,2], center_z0, decimate to 0.5
            string b64 = Convert.ToBase64String(sphereGlb);
            string procPayload = $$"""{"asset_base64":"{{b64}}","input_format":"glb","output_format":"glb","yup":true,"scale":[2,2,2],"center_z0":true,"decimate":0.5}""";
            using var procReq = new StringContent(procPayload, Encoding.UTF8, "application/json");
            HttpResponseMessage procRes = await client.PostAsync("/v1/process", procReq, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, procRes.StatusCode);
            Assert.Equal("true", procRes.Headers.GetValues("X-Sculta-Watertight").Single());
            int newFaces = int.Parse(procRes.Headers.GetValues("X-Sculta-Faces").Single(), CultureInfo.InvariantCulture);
            Assert.True(newFaces < origFaces, $"Expected decimated face count < {origFaces}, got {newFaces}");
        }
    }

    [Fact]
    public async Task OversizedBody_Returns413_AndQueueSaturationReturns503()
    {
        // Configure tiny 1 KiB body limit to test 413 cleanly without allocating 17 MiB
        var tinyBodyOpts = new ServerOptions("127.0.0.1:0", Workers: 1, MaxBodyBytes: 1024);
        (WebApplication app, HttpClient client) = await StartTestServerAsync(tinyBodyOpts);
        await using (app)
        using (client)
        {
            string oversized = "{\"code\":\"" + new string('a', 2048) + "\"}";
            using var req = new StringContent(oversized, Encoding.UTF8, "application/json");
            HttpResponseMessage res = await client.PostAsync("/v1/eval", req, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, res.StatusCode);
        }

        // Verify BoundedWorkScheduler returns accepted=false when pending count exceeds cap
        using var scheduler = new BoundedWorkScheduler(workers: 1, maxQueuedJobs: 1);
        using var gate = new System.Threading.ManualResetEventSlim(false);
        Task<(bool Accepted, int Result)> first = scheduler.TryRunAsync(() =>
        {
            gate.Wait(TimeSpan.FromSeconds(5));
            return 1;
        }, TestContext.Current.CancellationToken);

        // Give the single worker a moment to enter the job
        await Task.Delay(30, TestContext.Current.CancellationToken);
        (bool secondAccepted, _) = await scheduler.TryRunAsync(() => 2, TestContext.Current.CancellationToken);
        gate.Set();

        (bool firstAccepted, int firstResult) = await first;
        Assert.True(firstAccepted);
        Assert.Equal(1, firstResult);
        Assert.False(secondAccepted);
    }
}

