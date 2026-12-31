using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Sculta.Application.Policies;
using Sculta.Application.Sessions;
using Sculta.Cad.Cli;
using Sculta.Cad.CncDfm;
using Sculta.Cad.Fits;
using Sculta.Cad.Mcp;
using Sculta.Cad.Nurbs;
using Sculta.Cad.Params;
using Sculta.Cad.SpatialProbe;
using Sculta.Cad.StepImport;
using Sculta.IO.Exporters;
using Sculta.Kernel.Invariants;
using Sculta.Language;
using Sculta.Primitives.Diagnostics;
using Sculta.Primitives.Math;
using Sculta.Primitives.Topology;
using Xunit;

namespace Sculta.Cad.Tests;

public sealed class CadPipelineTests
{
    private static readonly MeshInvariantsVerifier Verifier = new();

    [Fact]
    public void StepAnalyticExportAndImportRoundtrip_PreservesAnalyticSurfaces()
    {
        const string script = """
            units("mm")
            base = box(40, 30, 10) | cut(cyl(5, 20, segs=32))
            pin = cyl(4.5, 18, segs=32) | move(0, 0, 4)
            """;
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        var obs = ScriptEvaluator.Evaluate(scene, script, Dialect.Pipe);
        Assert.True(obs.Ok, obs.Text);

        var named = new List<(string Name, PolyMesh Mesh)>();
        foreach (string name in scene.PartNames)
        {
            Assert.True(scene.TryGetPart(name, out PolyMesh? mesh) && mesh is not null);
            named.Add((name, mesh));
        }

        byte[] stepBytes = AnalyticStepExporter.ExportSceneBytes(named, scene.Unit);
        StepDocumentSummary summary = StepImporter.InspectBytes(stepBytes);
        Assert.Equal("mm", summary.Unit);
        Assert.Equal(2, summary.Solids.Length);
        Assert.True(summary.TotalSurfaces.GetValueOrDefault("Plane") >= 6);
        Assert.True(summary.TotalSurfaces.GetValueOrDefault("Cylinder") >= 2);

        StepImportedScene imported = StepImporter.ImportBytes(stepBytes);
        Assert.Equal(2, imported.Scene.PartNames.Count);
        foreach (string name in imported.Scene.PartNames)
        {
            Assert.True(imported.Scene.TryGetPart(name, out PolyMesh? mesh) && mesh is not null);
            Assert.True(mesh.Faces.Length >= 6);
            Assert.False(mesh.Surfaces.IsDefaultOrEmpty);
        }
    }

    [Fact]
    public void StepImport_ReportsSkippedFacesAndOpenParts_AndCliStrictExits3()
    {
        var scene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        Assert.True(ScriptEvaluator.Evaluate(scene, "units(\"mm\")\nb = box(20, 30, 40)", Dialect.Pipe).Ok);
        Assert.True(scene.TryGetPart("b", out PolyMesh? boxMesh) && boxMesh is not null);

        string good = Encoding.UTF8.GetString(AnalyticStepExporter.ExportSceneBytes([("b", boxMesh)], scene.Unit));
        StepImportedScene clean = StepImporter.ImportBytes(Encoding.UTF8.GetBytes(good));
        Assert.True(clean.Scene.TryGetPart("b", out PolyMesh? cleanB) && cleanB is not null);
        MeshInvariants cleanInv = Verifier.Compute(cleanB);
        Assert.True(
            clean.IsWatertight,
            $"{clean.DefectSummary()} | V={cleanInv.Verts} F={cleanInv.Faces} B={cleanInv.BoundaryEdges} NM={cleanInv.NonManifoldEdges} NMV={cleanInv.NonManifoldVerts} vol={cleanInv.Volume} WT={cleanInv.Watertight} g={cleanInv.Genus}");
        Assert.Empty(clean.SkippedFaces);
        Assert.Empty(clean.OpenParts);

        int at = good.IndexOf("=PLANE(", StringComparison.Ordinal);
        Assert.True(at >= 0);
        int end = good.IndexOf(';', at);
        string bad = good[..at] + "=SURFACE_OF_LINEAR_EXTRUSION('',#999998,#999999)" + good[end..];

        StepImportedScene lossy = StepImporter.ImportBytes(Encoding.UTF8.GetBytes(bad));
        Assert.False(lossy.IsWatertight);
        Assert.Equal(1, lossy.SkippedFaces["SURFACE_OF_LINEAR_EXTRUSION"]);
        Assert.NotEmpty(lossy.OpenParts);
        Assert.Contains("SURFACE_OF_LINEAR_EXTRUSION=1", lossy.DefectSummary());

        string tempDir = Path.Combine(Path.GetTempPath(), $"sculta_cad_step_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string badPath = Path.Combine(tempDir, "bad.step");
            string strictOut = Path.Combine(tempDir, "strict.glb");
            string looseOut = Path.Combine(tempDir, "loose.glb");
            File.WriteAllText(badPath, bad);

            using var strictErr = new StringWriter();
            using var strictStdout = new StringWriter();
            int strictCode = CadCliRunner.Run(["import-step", badPath, "--out", strictOut, "--json"], TextReader.Null, strictStdout, strictErr);
            Assert.Equal(3, strictCode);
            Assert.False(File.Exists(strictOut));
            Assert.Contains("SURFACE_OF_LINEAR_EXTRUSION=1", strictErr.ToString());

            using var looseErr = new StringWriter();
            int looseCode = CadCliRunner.Run(["import-step", badPath, "--out", looseOut, "--no-strict", "--json"], TextReader.Null, TextWriter.Null, looseErr);
            Assert.Equal(0, looseCode);
            Assert.True(File.Exists(looseOut));
            Assert.Contains("warning: incomplete STEP import", looseErr.ToString());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void NurbsCoonsPatch_EvaluatesAndTessellates()
    {
        NurbsSurface patch = NurbsSurface.CoonsPatch(
            [new Vec3(0, 0, 0), new Vec3(5, 0, 2), new Vec3(10, 0, 0)],
            [new Vec3(0, 10, 0), new Vec3(5, 10, 2), new Vec3(10, 10, 0)],
            [new Vec3(0, 0, 0), new Vec3(0, 5, 1), new Vec3(0, 10, 0)],
            [new Vec3(10, 0, 0), new Vec3(10, 5, 1), new Vec3(10, 10, 0)]);

        (Vec3 mid, Vec3 n) = patch.EvalPointAndNormal(0.5, 0.5);
        Assert.InRange(mid.X, 4.999, 5.001);
        Assert.InRange(mid.Y, 4.999, 5.001);
        Assert.True(mid.Z > 1.0);
        Assert.True(Math.Abs(n.Z) > 0.9);

        PolyMesh mesh = patch.Tessellate(new NurbsTessOptions(8, 8));
        Assert.Equal(81, mesh.Vertices.Length);
        Assert.Equal(64, mesh.Faces.Length);
    }

    [Fact]
    public void CncDfm_AuditsCleanFlangeAndDeepBore()
    {
        var cleanScene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        Assert.True(ScriptEvaluator.Evaluate(cleanScene, "units(\"mm\")\nplate = box(60, 40, 10) | cut(cyl(5.0, 20, segs=32))", Dialect.Pipe).Ok);
        var cleanReports = CncDfmAuditor.AuditScene(cleanScene, new CncOptions(CncMachine.ThreeAxis, CncMaterial.Alu6061, 1.0, 1.0));
        Assert.Single(cleanReports);
        Assert.NotEqual(CncCheckStatus.Fail, cleanReports[0].Overall);
        Assert.Equal(6, cleanReports[0].Checks.Length);

        var deepScene = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        Assert.True(ScriptEvaluator.Evaluate(deepScene, "units(\"mm\")\nblock = box(30, 30, 40) | cut(cyl(1.5, 50, segs=32))", Dialect.Pipe).Ok);
        var deepReports = CncDfmAuditor.AuditScene(deepScene, CncOptions.Default);
        CncCheck? boreCheck = null;
        foreach (CncCheck c in deepReports[0].Checks)
        {
            if (c.Id == "bore_depth_ratio") boreCheck = c;
        }

        Assert.NotNull(boreCheck);
        Assert.Equal(CncCheckStatus.Fail, boreCheck!.Status);
        Assert.Equal(CncCheckStatus.Fail, deepReports[0].Overall);
    }

    [Fact]
    public void Iso286Fits_AndMetricFasteners_MatchExpectedStandards()
    {
        IsoFitResult clearance = IsoFits.ComputeIsoFit(20.0, "H7", "g6");
        Assert.Equal(FitClass.Clearance, clearance.FitClass);
        Assert.True(clearance.MinClearanceUm > 0.0);

        IsoFitResult transition = IsoFits.ComputeIsoFit(20.0, "H7", "k6");
        Assert.Equal(FitClass.Transition, transition.FitClass);

        IsoFitResult interference = IsoFits.ComputeIsoFit(20.0, "H7", "p6");
        Assert.Equal(FitClass.Interference, interference.FitClass);
        Assert.True(interference.MaxClearanceUm < 0.0);

        MetricFastenerSpec m3 = IsoFits.LookupMetricFastener("m3");
        Assert.Equal(2.5, m3.TapDrillMm, precision: 6);
        Assert.Equal(3.4, m3.ClearanceNormalMm, precision: 6);
        Assert.Equal(9, IsoFits.MetricFasteners.Length);
    }

    [Fact]
    public void Params_ExtractBoundsDriftAndEval()
    {
        const string script = """
            units("mm")
            width = 50.0    # [20..120, step=1] mm: Outer flange width
            bore_r = 6.0    # [2..20, step=0.5] mm: Center bore radius
            thick = 8.0     # [4..25] mm: Plate thickness

            flange = box(width, 30, thick) | cut(cyl(bore_r, thick * 2, segs=32))
            """;

        ParamSchema schema = ParamSchemaService.ExtractParams(script);
        Assert.Equal(3, schema.Params.Length);
        Assert.Equal("width", schema.Params[0].Name);
        Assert.Equal(20.0, schema.Params[0].Min);
        Assert.Equal(120.0, schema.Params[0].Max);
        Assert.Equal(1.0, schema.Params[0].Step);
        Assert.Equal("mm", schema.Params[0].Unit);

        Assert.Throws<CadException>(() =>
            ParamSchemaService.ApplyParamOverrides(script, new Dictionary<string, double> { ["width"] = 250.0 }, enforceBounds: true));

        var overrides = new Dictionary<string, double> { ["width"] = 80.0, ["bore_r"] = 10.0 };
        ParamEvalResult res = ParamSchemaService.EvalWithParams(script, overrides, enforceBounds: true, strictManifold: true);
        Assert.True(res.Schema.Params[0].Drifted);
        Assert.True(res.Scene.TryGetPart("flange", out PolyMesh? mesh) && mesh is not null);
        MeshInvariants inv = Verifier.Compute(mesh);
        double dx = inv.BboxMax[0] - inv.BboxMin[0];
        Assert.InRange(dx, 79.99, 80.01);

        var deltas = ParamSchemaService.DiffParams(schema, overrides);
        Assert.Equal(2, deltas.Length);
    }

    [Fact]
    public void SpatialProbe_ClassifiesBoreAndTracksNamedAnchors()
    {
        var v1 = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        Assert.True(ScriptEvaluator.Evaluate(v1, "units(\"mm\")\nplate = box(40, 40, 10) | cut(cyl(8.0, 20, segs=32))", Dialect.Pipe).Ok);

        SurfaceProbeResult hit = SpatialProbeService.ProbeSceneSurface(v1, [7.9, 0.0, 0.0]);
        Assert.Equal(ProbedSurfaceType.Cylinder, hit.Surface.Kind);
        Assert.InRange(hit.Surface.Diameter!.Value, 15.99, 16.01);
        Assert.True(hit.Surface.ConcaveBore);

        NamedAnchor[] anchors =
        [
            new("top_datum", "plate", [15.0, 0.0, 5.0], [0.0, 0.0, 1.0]),
            new("bore_wall", "plate", [8.0, 0.0, 0.0]),
        ];
        var v1Checks = SpatialProbeService.VerifyAnchors(v1, anchors, posTol: 0.25, detachTol: 4.5, normalTolDeg: 10.0);
        Assert.Equal(AnchorStatus.OnSurface, v1Checks[0].Status);
        Assert.Equal(AnchorStatus.OnSurface, v1Checks[1].Status);

        var v2 = new ModelingScene(new ExecutionPolicy { StrictManifold = true });
        Assert.True(ScriptEvaluator.Evaluate(v2, "units(\"mm\")\nplate = box(20, 40, 10) | cut(cyl(9.0, 20, segs=32))", Dialect.Pipe).Ok);
        var v2Checks = SpatialProbeService.VerifyAnchors(v2, anchors, posTol: 0.25, detachTol: 4.5, normalTolDeg: 10.0);
        Assert.Equal(AnchorStatus.Detached, v2Checks[0].Status);
        Assert.Equal(AnchorStatus.Drifted, v2Checks[1].Status);
    }

    [Fact]
    public void Mcp_Exposes6Tools_AndExecutesFit_AndEnforcesRoots()
    {
        string? listResp = CadMcpServer.HandleJsonRpcRequest("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        using (JsonDocument doc = JsonDocument.Parse(listResp!))
        {
            JsonElement tools = doc.RootElement.GetProperty("result").GetProperty("tools");
            Assert.Equal(6, tools.GetArrayLength());
        }

        string? fitResp = CadMcpServer.HandleJsonRpcRequest(
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"cad_iso_fit","arguments":{"nominal_mm":12.0,"hole":"H7","shaft":"g6"}}}""");
        using (JsonDocument doc = JsonDocument.Parse(fitResp!))
        {
            JsonElement res = doc.RootElement.GetProperty("result");
            Assert.False(res.GetProperty("isError").GetBoolean());
            string txt = res.GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.Contains("H7/g6", txt);
            Assert.Contains("Clearance", txt, StringComparison.OrdinalIgnoreCase);
        }

        string tempBase = Path.Combine(Path.GetTempPath(), $"sculta_cad_mcp_{Guid.NewGuid():N}");
        string allowed = Path.Combine(tempBase, "root");
        string outside = Path.Combine(tempBase, "outside");
        Directory.CreateDirectory(allowed);
        Directory.CreateDirectory(outside);
        try
        {
            // Invalid MCP flag exits 2.
            using var err = new StringWriter();
            Assert.Equal(2, CadCliRunner.Run(["--mcp", "--roots", allowed], TextReader.Null, TextWriter.Null, err));

            string outsideOut = Path.Combine(outside, "escape.glb");
            string refusedReq = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 3,
                method = "tools/call",
                @params = new { name = "cad_params", arguments = new { input = "p = box(10, 10, 10)", @out = outsideOut } },
            });
            string? refusedResp = CadMcpServer.HandleJsonRpcRequest(refusedReq, [allowed]);
            using (JsonDocument doc = JsonDocument.Parse(refusedResp!))
            {
                Assert.True(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
                Assert.Contains("outside the allowed --root", doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
            }

            Assert.False(File.Exists(outsideOut));

            string okOut = Path.Combine(allowed, "ok.glb");
            string okReq = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 4,
                method = "tools/call",
                @params = new { name = "cad_params", arguments = new { input = "p = box(10, 10, 10)", @out = okOut } },
            });
            string? okResp = CadMcpServer.HandleJsonRpcRequest(okReq, [allowed]);
            using (JsonDocument doc = JsonDocument.Parse(okResp!))
            {
                Assert.False(doc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            }

            Assert.True(File.Exists(okOut));
        }
        finally
        {
            if (Directory.Exists(tempBase)) Directory.Delete(tempBase, recursive: true);
        }
    }

    [Fact]
    public void Cli_FitAndHardwareJson_AndVersionWork()
    {
        using var fitOut = new StringWriter();
        Assert.Equal(0, CadCliRunner.Run(["fit", "20", "H7", "g6", "--json"], TextReader.Null, fitOut, TextWriter.Null));
        using (JsonDocument doc = JsonDocument.Parse(fitOut.ToString()))
        {
            Assert.Equal("clearance", doc.RootElement.GetProperty("fit_class").GetString(), ignoreCase: true);
        }

        using var hwOut = new StringWriter();
        Assert.Equal(0, CadCliRunner.Run(["hardware", "M4", "--json"], TextReader.Null, hwOut, TextWriter.Null));
        using (JsonDocument doc = JsonDocument.Parse(hwOut.ToString()))
        {
            Assert.Equal("M4", doc.RootElement.GetProperty("size").GetString());
            Assert.Equal(3.3, doc.RootElement.GetProperty("tap_drill_mm").GetDouble(), precision: 6);
        }

        using var verOut = new StringWriter();
        Assert.Equal(0, CadCliRunner.Run(["--version"], TextReader.Null, verOut, TextWriter.Null));
        Assert.Contains("sculta-cad 0.1.0", verOut.ToString());
    }
}
