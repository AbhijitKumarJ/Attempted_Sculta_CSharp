# 01 — Source analysis

## 1. Analysis method

- The three trees are separate **single-commit git snapshots** (`forma-0.4.5`:
  `f2fee8b`, `sculta-0.4.7`: `a41e688`, `forma_cs`: `64fbaac`). There is no
  shared history, so deltas are computed by **file-level comparison** (`diff
  -rq`, `find`, targeted `diff -u`) plus documentation analysis.
- The sibling reference trees live under this repository's parent directory
  (`..`); `../forma-0.4.5`, `../forma_cs`, `../sculta-0.4.7` and `.` are used
  interchangeably below.
- Source of truth for *behavior*: the Rust `sculta-0.4.7` tree. Source of truth
  for *existing C# structure and conventions*: the `forma_cs` tree and its
  `AGENTS.md` / `docs/` / `Ideation/` documents.

## 2. `forma-0.4.5` (old Rust upstream)

Workspace `Cargo.toml` v0.4.5, 7 crates:
`forma-core`, `forma-lang`, `forma-cli`, `forma-mcp`, `forma-server`,
`forma-wasm`, `forma-print`. `default-members` = core, lang, cli, mcp.
Single grammar file `grammar/forma_pipe.gbnf` (2,208 bytes).
This is the behavioral reference the C# port was built against (ADR-009).

## 3. `forma_cs` (migration source — C# port)

### 3.1 Build governance

| File | State |
| --- | --- |
| `global.json` | SDK **10.0.115**, `rollForward: latestFeature`, `allowPrerelease: false`; test runner = Microsoft.Testing.Platform |
| `Directory.Build.props` | `net10.0`, `LangVersion 14`, `Nullable enable`, **`ImplicitUsings disable`**, `TreatWarningsAsErrors`, `AnalysisLevel latest-recommended`, `Deterministic`, AOT/trim analyzers, `IsTrimmable`; `Version 0.4.5`; `Product/Authors Forma.Net`; GPL-3.0-or-later |
| `Directory.Build.targets` | Test-only relaxations (no pack/AOT analyzers; `NoWarn CA1707;CA1819;IL2026;IL2070;IL2075`) |
| `Directory.Packages.props` | Central management, only **BenchmarkDotNet 0.14.0** and **xunit.v3 4.0.3** — no other NuGet dependency |
| `Forma.slnx` | 23 projects in folders `/1. Core`, `/4. Tests`, `/5. Benchmarks`, `/6. Addons`; no `.sln` |
| `.editorconfig` | file-scoped namespaces, explicit usings, 4-space C# / 2-space XML, LF |
| `.github/` | **absent** — no CI workflows |
| `Dockerfile` | Alpine SDK build → `publish Forma.Server` + `Forma.Cli` (`linux-musl-x64`) → chiseled runtime; `ENV FORMA_BIND=0.0.0.0:8080` |

### 3.2 Projects and layers (strictly acyclic, downward edges only)

```text
Layer 5  Forma.Cli · Forma.Mcp · Forma.Server · Forma.Wasm · Forma.Addons.Print
                              │
Layer 4  Forma.Language (Pipe · Compact · GBNF · topic specs)
                              │
Layer 3  Forma.Application (ModelingScene · CoW · policy · observations)
                    │                       │
Layer 2A Forma.Kernel          Layer 2B Forma.IO
         (CSG · ops · curves · (GLB · STEP · 3MF · STL · OBJ · importers)
          deform · UV · remesh ·
          invariants · rendering)
                    └───────────┬───────────┘
Layer 1  Forma.Primitives (Vec3 · Aabb · LengthUnit · PolyMesh · selectors · DTOs)
```

| Project | Output / binary | References | Role |
| --- | --- | --- | --- |
| `Forma.Primitives` | library | **BCL only** | `Vec3`, `Aabb`, `Axis`, `Transform3D`, `LengthUnit`, `ColorSpaces`, `MaterialDescriptor`, immutable `PolyMesh`/`PolyMeshBuilder`, `Face` w/ per-corner `Uvs`, `EdgeKey`, `LineageId`, selectors, `MeshInvariants`/lint/spatial DTOs, `PrimitivesJsonContext` |
| `Forma.Kernel` | library | Primitives | Facades: `IPrimitiveFactory`, `ISelectorResolver`, `IInvariantVerifier`/`CraftsmanshipLinter`, `ISpatialQueryService`, `IBooleanEngine`/`CsgBooleanEngine`, `IMeshOperationService`, `ICurveService`, `IMeshDeformationService`, `IRemeshService`, `IUvAndDecimationService`, policies, `ISoftwareRenderer`. Workers internal. |
| `Forma.IO` | library | Primitives, Kernel | `GlbExporter`, `StepExporter`, `ThreeMfExporter`, `StlExporter`, `ObjExporter`, `MeshExporter`, `IBlenderBridge`/`LocalBlenderBridge`, `GlbImporter`, `ObjImporter`, `StlImporter`, `MeshImporter`, import guards, deterministic ZIP writer |
| `Forma.Application` | library | Primitives, Kernel, IO | `KernelServices`, `ModelingScene`, `SceneSnapshot`, `SceneTransaction`, `SceneInstance`, `CachedPart`, `SceneSyncStatus`, `ExecutionPolicy`, `Observation`/`ObservationFormatter`, `ApplicationJsonContext` |
| `Forma.Language` | library | Primitives, Kernel, IO, Application | Public: `Dialect`, `DialectParser`, `SpecCatalog`, `ScriptEvaluator`. Internal: `PipeLexer`/`PipeParser`/`PipeAst`/`PipeEvaluator`/`PipeValue`/`ArgBinder`, `CompactEvaluator`. Embeds `grammar/forma_pipe.gbnf` as logical name `Forma.Language.forma_pipe.gbnf`. |
| `Forma.Cli` | Exe **`forma`** | Primitives, Application, Language | `eval`, `lint`, `render`, `draw`, `spec`, `version`; exit codes 0/1/2/3; NativeAOT, size-optimized |
| `Forma.Mcp` | Exe **`forma-mcp`** | Primitives, Application, Language | stdio JSON-RPC 2.0; exactly 4 tools `eval`, `inspect`, `tx`, `export`; fused `out[]`, batched `paths[]`, journal `--log`; AOT |
| `Forma.Server` | Web Exe **`forma-server`** | Primitives, Application, Language | Minimal APIs `/health`, `/spec`, `/v1/eval`, `/v1/process`; `BoundedWorkScheduler`, 16 MiB cap, 64-header/16 KiB caps, 15 s timeouts, 503 backpressure, five `X-Forma-*` headers |
| `Forma.Wasm` | library (opt-in) | Primitives, Application, Language | `FormaEnableWasm=true` → `net10.0-browser`, `FORMA_BROWSER_WASM`, 15 `[JSExport]` methods, `wwwroot/forma-wasm.mjs` + `.d.ts`, trap-recovery ESM wrapper |
| `Forma.Addons.Print` | Exe **`forma-print`** | Primitives, Kernel, IO, Application, Language | 18 printer profiles, 9 materials, 6 heat-set inserts, 9 DFM checks, 4-view heatmaps, auto-orientation, Deflate AMS/MMU 3MF + mm STEP, CLI `check/orient/export/profiles/--mcp`, 4 print MCP tools |

Benchmarks: `benchmarks/Forma.Benchmarks` (BenchmarkDotNet, parity runner, 50 ms
gate, stateful session suite).

### 3.3 Tests

12 xUnit v3 projects (all `OutputType=Exe`, Microsoft.Testing.Platform),
~265 `[Fact]`/`[Theory]` attributes + 47 data rows:

| Project | Coverage |
| --- | --- |
| `Forma.Architecture.Tests` | 24 firewall tests; hard-coded 37-type public kernel whitelist; bans delivery→kernel/IO edges; bans `Dictionary<,>` in public DTOs |
| `Forma.Primitives.Tests` | 33 value/unit/winding/JSON contract tests |
| `Forma.Kernel.Tests` | ~113 geometric tests (primitives, selectors, invariants, spatial, lint, booleans, ops, curves, deform, remesh, UV, policies, rendering, determinism) |
| `Forma.IO.Tests` | 7 export/import round-trips and import guards |
| `Forma.Application.Tests` | 9 CoW/ACID/policy/observation tests |
| `Forma.Language.Tests` | 34 both-dialect, GBNF/spec, error-scent, strict-gate tests |
| `Forma.Cli.Tests` | 16 exit-code/filesystem/scene/critique tests |
| `Forma.Mcp.Tests` | 2 nine-request workflow tests (JSON-RPC errors, journal, staleness) |
| `Forma.Server.Tests` | 4 endpoint/header/413/422/503/base64 tests |
| `Forma.Wasm.Tests` | 3 session/sandbox/export/JS-hygiene tests |
| `Forma.Fuzz.Tests` | 15 fuzz/soundness/cross-thread determinism/50 ms gate tests |
| `Forma.Addons.Print.Tests` | 48 catalog/loader/DFM/orientation/heatmap/3MF/STEP/CLI/MCP/token-gate tests |

No product-code `TODO`/`NotImplementedException` stubs; the few
`NotSupportedException`s are legitimate closed-set dispatch fallbacks.

### 3.4 Documentation

`README.md` (status table all ✅), `docs/ARCHITECTURE.md` (271 lines, 7
sections), `docs/ROADMAP.md` (288 lines, all phases ticked), `docs/DECISIONS.md`
(26 ADRs), `docs/USER-MANUAL.md` (850 lines), `docs/blog/` (3 posts),
`docs/assets/` (7 images), `Ideation/1.md`–`25.md` (porting briefs).

### 3.5 AGENTS.md hard rules (adopt verbatim, renamed)

1. No new `Sculta.*` dependency edges without updating firewall tests + architecture doc.
2. `Sculta.Primitives` stays BCL-only.
3. Immutable boundary: no public mutators on `PolyMesh`; use `PolyMeshBuilder.Build()`.
4. Determinism: no unordered hash iteration; invariant culture; no `object.GetHashCode()` ordering.
5. AOT: no reflection/dynamic code; register new JSON types in a `JsonSerializerContext`.
6. Public surface is a budget; workers stay internal.
7. Explicit usings (`ImplicitUsings` disabled).
8. Warnings are errors; justify any suppression in the project file.

Phase workflow: read brief → add files + matching tests → extend architecture
tests for new boundaries → build + test → update ROADMAP and README status.

## 4. `sculta-0.4.7` (target Rust upstream)

### 4.1 Workspace

`Cargo.toml` v0.4.7, edition 2021, rust-version 1.82, GPL-3.0-or-later.
Eight crates; `default-members` = `sculta-core`, `sculta-lang`, `sculta-cli`,
`sculta-mcp`. Opt-in: `sculta-server`, `sculta-wasm`, `sculta-print`,
**`sculta-cad`**. Profiles: `release` (opt 3, thin LTO), `wasm-release`
(opt z, full LTO, panic abort), `static-release` (full LTO, stripped).
Workspace clippy lints add safety/allocation discipline rules.
Grammar: `grammar/sculta_pipe.gbnf` (2,444 bytes).

### 4.2 Architecture (from `docs/explanation/architecture.md`)

- **Core default-members**: `sculta-core` (f64 `PolyMesh`, selectors,
  BVH-localized CSG, modifiers, scene transactions, invariants, pure-Rust PNG
  rasterizer and SVG drafter, units, exporters/importers); `sculta-lang`
  (Sculta-Pipe, Sculta-DSL, embedded GBNF, core/topic specs); `sculta-cli`
  (`sculta` binary); `sculta-mcp` (stdio server, 4 tools).
- **Opt-in surfaces**: `sculta-wasm` (three npm entry points: `lib/index.mjs`
  Node/Bun/Deno, `lib/edge.mjs` Edge/browser, `lib/workerd.mjs` Cloudflare),
  `sculta-server` (hardened HTTP/1.1, 16 MiB, 1,024 statements, no FS import,
  bounded queue, 15 s timeouts).
- Transactional lifecycle: parse → O(1) `Arc` CoW snapshot → polyhedral ops →
  `MeshInvariants` gate → commit with delta-first observation or auto-rollback.
- New kernel engineering: `LocalPatch` localized booleans, exact
  `split_tri_arrangement`/CDT split, Delaunay edge flips for compact rebuilt
  faces, incremental self-intersection and manifold certificates, no
  per-statement mesh copies.
- MCP progressive disclosure: 4-tool catalog, topic specs fetched on demand,
  explicit checkpoints/rollback/undo/reset.

### 4.3 Feature surface (from README / SKILL / docs/reference)

- **Language**: `Sculta-Pipe` expression pipelines with macros, comprehensions,
  expression maths (`//`, `%`, `floor`, `ceil`, `round`, `min`, `max`, `clamp`,
  string `+`, `len`, `sum`, `pow`, stateless `rand`), kwargs and `at=[...]`;
  `Sculta-DSL` compact statements. Primitives include `icosphere`, `extrude2d`,
  `gear`, `loft`, `thread`, `sweep`, `text3d`, `tube`, `arc_tube`, `revolve`.
- **Selectors/queries**: semantic edge/face selectors, `clearance(a,b)`,
  `section(part,z)`, `features(part)`, `lint`/`--critique`, contact graph,
  Euler genus, deterministic craftsmanship lint.
- **Rendering/IO**: 4-view + 7 single-view software PNG, dimensioned SVG
  blueprint; import GLB/OBJ/STL; export GLB/STEP AP214/3MF/STL/OBJ/SVG/PNG and
  `.blend` via Blender bridge; units `um/mm/cm/m/in/ft` declared in-script or
  via CLI and carried in `.3mf`/`.step` (GLB scaled to metres).
- **CLI**: `eval`, `lint`, `render`, `draw`, `inspect`, `spec`, `mcp`,
  `version`, `help`; flags `--dialect`, `--unit`, `--strict/--no-strict`,
  `--critique`, `--json`, `--pivot`, `--smooth`, `--scene`, `--out`, `--render`,
  `--view`, `--size`, `--draw`, `--camera`, `--profile`, `--report-disjoint`,
  `--raw-box`, `--contact-tolerance`; exit codes 0/1/2/3;
  `SCULTA_BOOLEAN_APPROXIMATE` strict warning.
- **MCP**: 4 tools `eval` (fused `out[]`), `inspect` (`part`/`lint`/`topic`),
  `tx` (checkpoint/rollback/undo/reset), `export` (`paths[]`, `scene`, `view`);
  `sync:` staleness, delta-first observations, `--log` JSONL journal; opt-in
  `--root DIR` / `SCULTA_MCP_ROOT` sandboxing across all servers.
- **Print addon**: `sculta-print` (Tier 1) — 18 profiles, 9 materials,
  6 inserts, 9 DFM checks, heatmaps, auto-orientation, 3MF/STEP, `--mcp`.
- **CAD addon [NEW]**: `sculta-cad` — `step_import`, `nurbs`, `cnc_dfm`,
  `fits`, `params`, `spatial`; CLI `inspect-step`, `import-step`, `cnc-check`,
  `fit`, `hardware`, `params`, `probe`; MCP tools `cad_inspect_step`,
  `cad_import_step`, `cad_cnc_check`, `cad_iso_fit`, `cad_params`, `cad_probe`.
- **Distribution**: npm `sculta-3d` WASM package; native musl/macOS/Windows
  installers with SHA-256 verification; `sculta-server` scratch Docker image;
  sandbox kit `sculta.py` with `SCULTA_BIN`.

### 4.4 Notable naming changes beyond the project name

`FORMA_BOOLEAN_APPROXIMATE` → `SCULTA_BOOLEAN_APPROXIMATE`; `FORMA_BIN` →
`SCULTA_BIN`; `X-Forma-*` → `X-Sculta-*`; `forma_yup` extra → sculta equivalent;
script extension `.forma` → `.sculta`; dialect aliases `forma-pipe`/`forma-dsl`
→ `sculta-pipe`/`sculta-dsl`; GBNF file `forma_pipe.gbnf` → `sculta_pipe.gbnf`.

## 5. Gap summary

| Area | C# source | Target | Disposition |
| --- | --- | --- | --- |
| Kernel primitives/selectors/invariants/spatial/ops/curves/deform/remesh/UV/render | complete | same + localized CSG/certificates | **[RENAME] + [EXTEND]** |
| CSG | whole-mesh BVH boolean | localized patch, exact CDT split, certificates | **[EXTEND]** high effort |
| Language | both dialects, GBNF, topics | extra maths, comprehensions, ops, topics | **[EXTEND]** |
| IO | 5 exporters, 3 importers | extended materials/UV/color/frames/camera | **[EXTEND]** |
| Application | CoW scene, policy, observations | `sync:` staleness, roots, anchors | **[RENAME] + [EXTEND]** |
| CLI/MCP/Server/Wasm | complete | new flags, root sandbox, npm entry points | **[RENAME] + [EXTEND]** |
| Print addon | complete at Phase 6C | Tier 1 scope | **[RENAME] + VERIFY** |
| CAD addon | absent | 6 modules + CLI + MCP | **[NEW]** |
| LSP | absent | absent | Out of scope |
