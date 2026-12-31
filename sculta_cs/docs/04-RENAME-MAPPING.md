# 04 — Forma → Sculta rename mapping

The upstream rename is mechanical: **no semantic type was renamed beyond the
project namespace**. Case-insensitive search for the standalone word `forma`
in `sculta-0.4.7` returns zero hits (only `formal`, `format`, `information`,
`conformal`, …). We mirror that: one atomic rename commit, no behavioral
change, no compatibility shims unless the owner chooses otherwise (doc 08).

> Verification command after M0 (passed):
> `grep -rniE '\bforma\b' --exclude-dir=.git --exclude-dir=bin --exclude-dir=obj --exclude='0[0-8]-*.md' --exclude='README.md' .`
> returns **zero** hits. The migration-plan docs (`docs/0[0-8]-*.md`,
> `docs/README.md`) intentionally describe the old names and are the only
> remaining mentions. Word boundaries avoid `format`/`information`.

## 1. Build and project identity

| Forma | Sculta | Location |
| --- | --- | --- |
| `Forma.slnx` | `Sculta.slnx` | root; all build commands |
| `Forma.Net` | `Sculta.Net` | `Directory.Build.props` `Product`/`Authors`, README title, ADRs |
| `Forma.Primitives/Kernel/IO/Application/Language/Wasm` | `Sculta.Primitives/Kernel/IO/Application/Language/Wasm` | project dirs, assembly names, root namespaces |
| `Forma.Cli` → binary `forma` | `Sculta.Cli` → binary `sculta` | `Forma.Cli.csproj:4` |
| `Forma.Mcp` → `forma-mcp` | `Sculta.Mcp` → `sculta-mcp` | `Forma.Mcp.csproj:4` |
| `Forma.Server` → `forma-server` | `Sculta.Server` → `sculta-server` | `Forma.Server.csproj:3` |
| `Forma.Addons.Print` → `forma-print` | `Sculta.Addons.Print` → `sculta-print` | `Forma.Addons.Print.csproj:4` |
| `Forma.Benchmarks` | `Sculta.Benchmarks` | benchmarks project |
| `Forma.*.Tests` (12) | `Sculta.*.Tests` + `Sculta.Cad.Tests` + `Sculta.Parity.Tests` | tests projects, all IVT declarations |
| `FormaEnableWasm` | `ScultaEnableWasm` | `Forma.Wasm.csproj:10–18` |
| `FORMA_BROWSER_WASM` | `SCULTA_BROWSER_WASM` | `FormaWasmExports.cs:1` |
| `WasmMainJSPath=wwwroot/forma-wasm.mjs` | `wwwroot/sculta-wasm.mjs` | `Forma.Wasm.csproj:14,27–28` |
| `Forma.Language.forma_pipe.gbnf` | `Sculta.Language.sculta_pipe.gbnf` | `Forma.Language.csproj:19`, `SpecCatalog.cs:92–93` |
| `Version=0.4.5` | `Version=0.4.7` | `Directory.Build.props`, all version constants |

## 2. Namespaces

All 49 `Forma.*` namespaces map 1:1 to `Sculta.*`, including sub-namespaces:
`Sculta.Primitives.{Math,Units,Materials,Topology,Selectors,Diagnostics,Serialization}`,
`Sculta.Kernel.{Boolean,Curves,Deform,Invariants,Operations,Policies,Primitives,Remesh,Rendering,Selectors,Spatial,Uv}` (and their `.Internal` children),
`Sculta.IO.{Exporters,Importers,Internal}`,
`Sculta.Application.{Observations,Policies,Sessions,State}`,
`Sculta.Language.{Pipe,Compact}`, `Sculta.Cli`, `Sculta.Mcp`, `Sculta.Server`,
`Sculta.Wasm`, `Sculta.Addons.Print.{Cli,Dfm,Export,Geometry,Loading,Mcp,Orient,Profiles,Rendering,Units}`,
`Sculta.Benchmarks`, and all `Sculta.*.Tests`.

**Update together:** `Sculta.Architecture.Tests` hard-coded namespace whitelist
(lines 154–190 of the old firewall test; 37 kernel types) and
`docs/ARCHITECTURE.md` §2 (lines 50–93, 173–198).

## 3. CLI surface

| Forma | Sculta | Notes |
| --- | --- | --- |
| `forma eval\|lint\|render\|draw\|spec\|version` | `sculta eval\|lint\|render\|draw\|inspect\|spec\|version` | `inspect` is **[NEW]** |
| `forma 0.4.5 — …` help/version | `sculta 0.4.7 — …` | `HelpText.cs:5–43`, `CliArgumentParser` strings |
| `forma --help`, `forma spec`, `forma version`, `forma render`, `forma draw` in errors | `sculta …` | all usage strings |
| `forma-mcp --log/--help`, `ServerName="forma-mcp"` | `sculta-mcp …`, `ServerName="sculta-mcp"` | `McpCliOptions.cs:12–29,81` |
| `forma-print check\|orient\|export\|profiles\|--mcp` | `sculta-print …` | `PrintCliRunner.cs:35,389–397` |
| MCP `serverInfo.name`: `forma-mcp`, `forma-print` | `sculta-mcp`, `sculta-print` | print/core MCP schemas |
| `docs` subcommand hint | `spec` hint | upstream rejects `docs` explicitly |

New flags that are **[E] not rename**: `--profile`, `--contact-tolerance`,
`--report-disjoint`, `--pivot`, `--smooth`, `--camera`, multi-path `--out`,
`--`, per-subcommand help, `inspect --yup/--no-yup`.

## 4. Language, grammar, script files

| Forma | Sculta |
| --- | --- |
| `Forma-Pipe`, `Forma-DSL` | `Sculta-Pipe`, `Sculta-DSL` |
| aliases `forma-pipe`, `forma-dsl` | `sculta-pipe`, `sculta-dsl` (upstream also `a`/`default`, `dsl`/`b`) |
| `grammar/forma_pipe.gbnf` | `grammar/sculta_pipe.gbnf` |
| header "Constrained-Decoding Grammar for Forma-Pipe" | "…for Sculta-Pipe" + evaluator-checks note |
| `.forma` script extension | `.sculta` |
| `stdin.forma`, `inline.forma`, test fixtures | `stdin.sculta`, `inline.sculta`, `*.sculta` |

**Do not blindly rename inside GBNF body** — 0.4.7 also adds `//`, `%`,
`comp-targets`, and six pipe operators; take the new file from the Rust ref.

## 5. Environment variables / HTTP headers / codes

| Forma | Sculta | Location |
| --- | --- | --- |
| `FORMA_BIND`, `FORMA_WORKERS` | `SCULTA_BIND`, `SCULTA_WORKERS` | `ServerOptions.cs:26,31`, Dockerfile |
| `FORMA_MCP_LOG` | `SCULTA_MCP_LOG` | `McpCliOptions.cs:24,34` |
| `FORMA_BIN` | `SCULTA_BIN` | sandbox helper |
| `FORMA_FUZZ_CHAINS/FIRST/TIMEOUT` | `SCULTA_FUZZ_CHAINS/FIRST/TIMEOUT` | fuzz tests, README |
| `X-Forma-Exec-Ms`, `X-Forma-Watertight`, `X-Forma-NonManifold`, `X-Forma-Verts`, `X-Forma-Faces` | `X-Sculta-*` | `FormaServerApp.cs:609–616`, server tests |
| `FORMA_BOOLEAN_APPROXIMATE` | `SCULTA_BOOLEAN_APPROXIMATE` | lint DTOs, observations |
| — | `SCULTA_MCP_ROOT` **[NEW]** | shared roots policy |

## 6. Embedded brand strings (binary wire contracts)

These change exported bytes; exporter **and** importer readers must move together,
and all golden binary artifacts must be regenerated.

| Location | Forma | Sculta |
| --- | --- | --- |
| `GlbExporter.cs:605` | `forma-io 0.4.5` | `sculta-io 0.4.7` |
| `GlbExporter.cs:607`, `GlbImporter.cs:92,154` | `asset.extras.forma_yup` | `asset.extras.sculta_yup` |
| `GlbExporter` [NEW] | — | `asset.extras.sculta_decals`, `asset.extras.boolean_approximate` |
| `StlExporter.cs:46` | `forma-io 0.4.5 binary STL` | `sculta-io 0.4.7 binary STL` |
| `StepExporter.cs:21,61,164` | `FILE_DESCRIPTION(('Forma faceted B-Rep')…)`, `FILE_NAME('forma.step',…('forma'),…,'forma-io 0.4.5','forma','')`, `PRODUCT('forma_model'…)`, `FACETED_BREP_SHAPE_REPRESENTATION('forma_model'…)`, `# Exported by forma-io 0.4.5` | `sculta` equivalents; **note** the representation also changes to analytic B-Rep (doc 05, WP-07) |
| default part names | `forma_solid`, `forma_part` | `sculta_solid`, `sculta_part` |
| `FormaServerApp.cs:424` | `FORMA MODEL` export title | `SCULTA MODEL` |
| `LocalBlenderBridge.cs:42` | temp prefix `forma_blend_bridge_…` | `sculta_blend_bridge_…` |
| `SvgBlueprintDrafter.cs:184`, `ModelingScene.cs:654` | SVG titles `forma_part`/`forma_scene` | `sculta_part`/`sculta_scene` |
| `PrintExporter.cs:451` | `Forma {MaterialType} ({Name})` in 3MF | `Sculta {MaterialType} ({Name})` |
| test temp dirs | `forma_cli_test_`, `forma_mcp_test_`, `forma_print_mcp_`, `forma_sandbox_root` | `sculta_*` |

## 7. WASM / npm / docs

| Forma | Sculta |
| --- | --- |
| `wwwroot/forma-wasm.mjs`, `forma-wasm.d.ts` | `wwwroot/sculta-wasm.mjs`, `sculta-wasm.d.ts` (plus `index`/`edge`/`workerd` entry splits **[E]**) |
| C-ABI `forma_*` symbols | `sculta_*` symbols |
| npm `forma-3d` / bin `forma`, `forma-3d-mcp` | npm `sculta-3d` / bin `sculta`, `sculta-3d` alias, `sculta-mcp` |
| `wasm/forma.wasm` | `wasm/sculta.wasm` |
| `sandbox/forma.py` | `sandbox/sculta.py` |
| asset `05_forma_plaque.*` | `05_sculta_plaque.*` |
| `docs/explanation/why-forma.md` | `why-sculta.md` |
| `contribute/forma-print.md`, `forma-ue.md` | `sculta-print.md`, `sculta-ue.md` |
| README/blog/ADR text references `../forma-0.4.5`, `crates/forma-*` | `../sculta-0.4.7`, `crates/sculta-*` |

## 8. Compatibility policy

**Recommended: hard rename, no shims.** Rationale: upstream left zero `forma`
identifiers; keeping aliases would break exact CLI/error/GBNF parity and add
public surface against the budget. Consequences to document in `README.md`:

- `.forma` scripts must be renamed to `.sculta` (content unchanged except for
  renamed dialect aliases if used explicitly).
- `--dialect forma-pipe`/`forma-dsl` are not accepted; use the documented
  `pipe`/`compact` or `sculta-*` aliases.
- Consumers of exported GLB/STEP/STL must regenerate goldens; there is no
  backward reader for `forma_yup`.
- Namespace consumers recompile against `Sculta.*`.

If the owner prefers a transition release, the only acceptable shims are
**hidden internal** alias recognition in `Dialect.parse_name` (not new public
types) and a single `README` migration note. Record the choice in ADR-027.
