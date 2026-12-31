using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Wasm;
using Xunit;

namespace Sculta.Wasm.Tests;

public sealed class WasmRuntimeTests
{
    [Fact]
    public void SessionLifecycle_TxRollbackUnitAndExports_WorkEndToEnd()
    {
        var rt = new WasmSessionRuntime();
        Assert.Contains("Sculta-Pipe", rt.Spec(0, false), StringComparison.Ordinal);
        Assert.Contains("pipe-op", rt.Spec(0, true), StringComparison.Ordinal);
        Assert.Contains("solidify", rt.SpecTopic("deform"), StringComparison.Ordinal);

        int s = rt.CreateSession();
        Assert.Equal(1, rt.ActiveSessionCount);

        Assert.Equal("mm", rt.SetUnit(s, "mm"));
        string eval1 = rt.Eval(s, "a = box(20, 20, 10, z0=0)");
        using (JsonDocument d = JsonDocument.Parse(eval1))
        {
            Assert.True(d.RootElement.GetProperty("ok").GetBoolean());
            Assert.Contains("unit=mm", d.RootElement.GetProperty("text").GetString(), StringComparison.Ordinal);
        }

        Assert.Contains("OK checkpoint 'v1'", rt.Tx(s, "checkpoint", "v1"), StringComparison.Ordinal);

        _ = rt.Eval(s, "b = cyl(5, 10) | on(a)");
        using (JsonDocument d = JsonDocument.Parse(rt.Inspect(s)))
        {
            Assert.Contains("parts=2", d.RootElement.GetProperty("text").GetString(), StringComparison.Ordinal);
        }

        // Export scene artifacts (GLB, STEP, 3MF, STL, OBJ, named PNG view, SVG)
        byte[] glb = rt.ExportScene(s, "glb");
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(0, 4)));

        string step = Encoding.ASCII.GetString(rt.ExportScene(s, "step"));
        Assert.Contains("SI_UNIT(.MILLI.,.METRE.)", step, StringComparison.Ordinal);

        byte[] threeMf = rt.ExportScene(s, "3mf");
        Assert.Equal(0x04034B50u, BinaryPrimitives.ReadUInt32LittleEndian(threeMf.AsSpan(0, 4)));

        byte[] stl = rt.ExportScene(s, "stl");
        Assert.True(stl.Length > 84);

        string obj = Encoding.UTF8.GetString(rt.ExportScene(s, "obj"));
        Assert.Contains("o a\n", obj, StringComparison.Ordinal);
        Assert.Contains("o b\n", obj, StringComparison.Ordinal);

        byte[] png = rt.ExportScene(s, "png", size: 96, view: "iso");
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);

        string svg = rt.ExportSceneSvg(s);
        Assert.Contains("<svg", svg, StringComparison.Ordinal);

        // Sync status is fresh immediately after render + export
        using (JsonDocument syncFresh = JsonDocument.Parse(rt.SyncStatus(s)))
        {
            Assert.False(syncFresh.RootElement.GetProperty("stale_render").GetBoolean());
            Assert.False(syncFresh.RootElement.GetProperty("stale_export").GetBoolean());
        }

        // Rollback advances revision -> marks prior render/export stale and restores parts=1
        string rb = rt.Tx(s, "rollback", "v1");
        Assert.Contains("parts=1", rb, StringComparison.Ordinal);
        using (JsonDocument syncStale = JsonDocument.Parse(rt.SyncStatus(s)))
        {
            Assert.True(syncStale.RootElement.GetProperty("stale_render").GetBoolean());
            Assert.True(syncStale.RootElement.GetProperty("stale_export").GetBoolean());
        }

        // Single-part inspect + invariants + lint
        string partText = rt.InspectPart(s, "a");
        Assert.Contains("a:", partText, StringComparison.Ordinal);
        Assert.Contains("sync: rev=", partText, StringComparison.Ordinal);

        using (JsonDocument invDoc = JsonDocument.Parse(rt.Invariants(s, "a")))
        {
            Assert.True(invDoc.RootElement.GetProperty("watertight").GetBoolean());
        }

        using (JsonDocument lintDoc = JsonDocument.Parse(rt.Lint(s, includeRawBox: true)))
        {
            Assert.False(lintDoc.RootElement.GetProperty("clean").GetBoolean());
            Assert.Contains("RAW_BOX", lintDoc.RootElement.GetProperty("text").GetString(), StringComparison.Ordinal);
        }

        rt.FreeSession(s);
        Assert.Equal(0, rt.ActiveSessionCount);
        Assert.Throws<KeyNotFoundException>(() => rt.Inspect(s));
    }

    [Fact]
    public void WasmSandbox_AlwaysDisablesHostFilesystemImports_EvenAfterReset()
    {
        var rt = new WasmSessionRuntime();
        int s = rt.CreateSession();

        Assert.Throws<UnauthorizedAccessException>(() => rt.Eval(s, "m = load(\"secret.obj\")"));

        Assert.Equal("OK scene reset", rt.Tx(s, "reset"));
        Assert.Throws<UnauthorizedAccessException>(() => rt.Eval(s, "m = load(\"secret.obj\")"));

        rt.FreeSession(s);
    }

    [Fact]
    public void WebStandardJsWrapper_ContainsZeroNodeBuiltinsAndImplementsTrapEviction()
    {
        string jsPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "sculta-wasm.mjs");
        Assert.True(File.Exists(jsPath), $"Expected JS bridge at '{jsPath}'.");

        string js = File.ReadAllText(jsPath);
        Assert.DoesNotContain("node:", js, StringComparison.Ordinal);
        Assert.Contains("WebAssembly.RuntimeError", js, StringComparison.Ordinal);
        Assert.Contains("_trapped", js, StringComparison.Ordinal);
    }
}

