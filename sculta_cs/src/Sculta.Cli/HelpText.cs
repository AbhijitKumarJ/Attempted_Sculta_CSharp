namespace Sculta.Cli;

internal static class HelpText
{
    public const string Version = "0.6.0";

    public static string VersionLine => $"sculta {Version}";

    public static string UsageFor(string? subcommand) => subcommand?.ToLowerInvariant() switch
    {
        null or "" => Usage,
        "eval" => "Usage: sculta eval [--scene] [--out FILE] [--render PNG] [--view VIEW] [--mode shaded|section|wire|scale] [--size 512] [--draw SVG] [--unit UNIT] [--strict|--no-strict] [--no-nudges] [--no-fs] [--allow-import-dir DIR] [--critique] [--profile general|mechanical|print|visual] [--raw-box] [--json] [--dialect pipe|compact] [--] [file|-]",
        "convert" => "Usage: sculta convert [--from FMT] [--to FMT] [--from-unit UNIT] [--to-unit|--unit|-u UNIT] [--from-up auto|y|z] [--to-up auto|y|z] [--ascii|--binary] [--merge] [--repair] [--extrude DEPTH] [--section Z] [--voxel-res N] [--size PX] [--view VIEW] [--dialect pipe|compact] [--json] [--out|-o FILE] <input> [output]",
        "ledger" => "Usage: sculta ledger [--json] [--schema-tokens N] [--skill-file FILE]... [--vision-tokens-per-image N] [session.jsonl|-]",
        "doctor" => "Usage: sculta doctor [--json]",
        "lint" => "Usage: sculta lint [--unit UNIT] [--strict|--no-strict] [--no-nudges] [--no-fs] [--allow-import-dir DIR] [--profile general|mechanical|print|visual] [--raw-box] [--json] [--dialect pipe|compact] [--] [file|-]",
        "inspect" => "Usage: sculta inspect [--part NAME] [--unit UNIT] [--strict|--no-strict] [--no-fs] [--allow-import-dir DIR] [--json] [--dialect pipe|compact] [--] [file|-]",
        "render" => "Usage: sculta render [--scene] [--no-fs] [--allow-import-dir DIR] [--size 512] [--view quad|front|back|right|left|top|iso] [--mode shaded|section|wire|scale] --out preview.png [--] [file|-]",
        "draw" => "Usage: sculta draw [--scene] [--no-fs] [--allow-import-dir DIR] --out blueprint.svg [--] [file|-]",
        "spec" => "Usage: sculta spec [--dialect pipe|compact] [--topic patterns|deform|curves|uv|remesh|scene|normals|stdlib|limits] [--gbnf]",
        "version" => "Usage: sculta version | --version | -V",
        _ => throw new CliUsageException($"unknown subcommand '{subcommand}'. Run `sculta --help`."),
    };

    public static string Usage =>
        $"""
        sculta {Version} — headless 3D polyhedral modeling engine for AI agents

        USAGE:
          sculta eval [--scene] [--out FILE] [--render PNG] [--view VIEW] [--mode shaded|section|wire|scale] [--size 512] [--draw SVG] [--unit UNIT] [--strict|--no-strict] [--no-nudges] [--no-fs] [--allow-import-dir DIR] [--critique] [--profile general|mechanical|print|visual] [--raw-box] [--json] [--dialect pipe|compact] [--] [file|-]
          sculta convert [--from FMT] [--to FMT] [--from-unit UNIT] [--to-unit|--unit|-u UNIT] [--from-up auto|y|z] [--to-up auto|y|z] [--ascii|--binary] [--merge] [--repair] [--extrude DEPTH] [--section Z] [--voxel-res N] [--size PX] [--view VIEW] [--dialect pipe|compact] [--json] [--out|-o FILE] <input> [output]
          sculta ledger [--json] [--schema-tokens N] [--skill-file FILE]... [--vision-tokens-per-image N] [session.jsonl|-]
          sculta doctor [--json]
          sculta inspect [--part NAME] [--unit UNIT] [--strict|--no-strict] [--no-fs] [--allow-import-dir DIR] [--json] [--dialect pipe|compact] [--] [file|-]
          sculta lint [--unit UNIT] [--strict|--no-strict] [--no-nudges] [--no-fs] [--allow-import-dir DIR] [--profile general|mechanical|print|visual] [--raw-box] [--json] [--dialect pipe|compact] [--] [file|-]
          sculta render [--scene] [--no-fs] [--allow-import-dir DIR] [--size 512] [--view quad|front|back|right|left|top|iso] [--mode shaded|section|wire|scale] --out preview.png [--] [file|-]
          sculta draw [--scene] [--no-fs] [--allow-import-dir DIR] --out blueprint.svg [--] [file|-]
          sculta spec [--dialect pipe|compact] [--topic patterns|deform|curves|uv|remesh|scene|normals|stdlib|limits] [--gbnf]
          sculta help [subcommand]
          sculta version | --version | -V

        KEY OPTIONS:
          --scene                 Export/render/draw ALL named parts together
                                  (default without --scene exports ONLY the last-modified part)
          --out, -o FILE          Export mesh (.glb, .obj, .stl, .3mf, .step, .blend)
          --render PNG            Render studio preview PNG (combine with --scene for full assembly)
          --view VIEW             Preview angle: quad|front|back|right|left|top|iso (default: quad)
          --size PX               Preview PNG size in pixels (default: 512)
          --draw SVG              Emit 3-view orthographic blueprint SVG (combine with --scene for full assembly)
          --unit, -u UNIT         Model unit: m|cm|mm|um|in|ft (default: m)
          --strict/--no-strict    Enforce watertight manifold geometry (default: --strict)
          --no-fs                 Disable filesystem mesh imports via load(...)
          --allow-import-dir DIR  Restrict load(...) filesystem imports to DIR (alias: --fs-root)
          --critique              Append deterministic craftsmanship lint & assembly contact diagnostics
          --profile P             Lint profile: general (default), mechanical, print (implies --critique)
          --raw-box               Include raw un-beveled box advisory in lint output
          --json                  Emit machine-readable JSON observation to stdout
          --dialect, -d DIALECT   Modeling dialect: pipe (default) or compact

        EXIT CODES:
          0  Success
          1  Script, I/O, or export error
          2  Invalid CLI usage or flag
          3  Strict manifold/invariant check failed
        """;
}
