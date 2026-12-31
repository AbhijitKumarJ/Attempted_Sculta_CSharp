#if SCULTA_BROWSER_WASM
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace Sculta.Wasm;

[SupportedOSPlatform("browser")]
public static partial class ScultaWasmExports
{
    private static readonly WasmSessionRuntime s_runtime = new();

    /// <summary>Boolean nudge policy version, matching upstream sculta (v2).</summary>
    [JSExport]
    public static int BooleanNudgePolicyVersion() => 2;

    [JSExport]
    public static string Spec(int dialectCode, bool gbnf) => s_runtime.Spec(dialectCode, gbnf);

    [JSExport]
    public static string SpecTopic(string topic) => s_runtime.SpecTopic(topic);

    [JSExport]
    public static int CreateSession() => s_runtime.CreateSession();

    [JSExport]
    public static void FreeSession(int sessionId) => s_runtime.FreeSession(sessionId);

    [JSExport]
    public static string SetUnit(int sessionId, string unit) => s_runtime.SetUnit(sessionId, unit);

    [JSExport]
    public static void MarkRendered(int sessionId) => s_runtime.MarkRendered(sessionId);

    [JSExport]
    public static void InsertAsset(int sessionId, string name, byte[] bytes) =>
        s_runtime.InsertAsset(sessionId, name, bytes);

    [JSExport]
    public static string Eval(int sessionId, string code, int dialectCode, bool strict) =>
        s_runtime.Eval(sessionId, code, dialectCode, strict);

    [JSExport]
    public static string Inspect(int sessionId) => s_runtime.Inspect(sessionId);

    [JSExport]
    public static string InspectPart(int sessionId, string partName) =>
        s_runtime.InspectPart(sessionId, partName);

    [JSExport]
    public static string SyncStatus(int sessionId) => s_runtime.SyncStatus(sessionId);

    [JSExport]
    public static string Lint(int sessionId, bool includeRawBox) =>
        s_runtime.Lint(sessionId, includeRawBox);

    [JSExport]
    public static string LintWithProfile(int sessionId, bool includeRawBox, int profileCode) =>
        s_runtime.LintWithProfile(sessionId, includeRawBox, profileCode);

    [JSExport]
    public static string Invariants(int sessionId, string partName) =>
        s_runtime.Invariants(sessionId, partName);

    [JSExport]
    public static string Tx(int sessionId, string action, string tag) =>
        s_runtime.Tx(sessionId, action, tag);

    [JSExport]
    public static byte[] ExportPart(int sessionId, string format, string partName, int size, string view) =>
        s_runtime.ExportPart(sessionId, format, partName, size, view);

    [JSExport]
    public static byte[] ExportPartMode(int sessionId, string format, string partName, int size, string view, string mode) =>
        s_runtime.ExportPart(sessionId, format, partName, size, view, mode);

    [JSExport]
    public static byte[] ExportScene(int sessionId, string format, int size, string view) =>
        s_runtime.ExportScene(sessionId, format, size, view);

    [JSExport]
    public static byte[] ExportSceneMode(int sessionId, string format, int size, string view, string mode) =>
        s_runtime.ExportScene(sessionId, format, size, view, mode);

    [JSExport]
    public static string ExportSceneSvg(int sessionId) =>
        s_runtime.ExportSceneSvg(sessionId);
}

internal static class WasmProgram
{
    // Entry point required for OutputType=Exe browser-wasm AOT AppBundle linking.
    private static void Main()
    {
    }
}
#endif

