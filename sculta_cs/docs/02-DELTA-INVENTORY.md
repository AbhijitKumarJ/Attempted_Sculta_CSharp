# 02 — Delta inventory: forma 0.4.5 → sculta 0.4.7

Derived by file-level comparison of `../forma-0.4.5` (commit `f2fee8b`) and
`../sculta-0.4.7` (commit `a41e688`). No `0.4.6` tree or changelog exists; all
changes are direct `0.4.5 → 0.4.7`. **Legend:** [R] rename, [E] extend, [N] new,
[V] verify-only (C# source likely already at parity).

---

## 1. Project identity, files and build configuration

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 1.1 | Version 0.4.5 → 0.4.7 everywhere | `Cargo.toml`, `package.json`, all docs | [R] `Directory.Build.props` `Version`, `HelpText`, `McpCliOptions`, `ServerOptions`, `PrintCliRunner`, `PrintMcpToolSchema`, exporter generator strings, docs | P0 |
| 1.2 | Project renamed forma → sculta | workspace members `crates/forma-*` → `crates/sculta-*` | [R] all 49 `Forma.*` namespaces, 10 assembly names, 4 binaries, solution file — see `04-RENAME-MAPPING.md` | P0 |
| 1.3 | New 8th crate `sculta-cad` (opt-in, v0.1.0) | `Cargo.toml` members; `crates/sculta-cad/` | [N] new `Sculta.Cad` project (Layer 5 opt-in), excluded from core references | P3 |
| 1.4 | `rust-version = 1.82`, `[workspace.lints]` clippy block, `clippy.toml` | `Cargo.toml`, `clippy.toml` | [V] C# equivalent is `Directory.Build.props` analyzers + `.editorconfig`; add allocation/safety-equivalent analyzers where available | P2 |
| 1.5 | New release profiles (`release` thin LTO, `wasm-release` panic=abort, `static-release`) | `Cargo.toml` | [V] confirm AOT publish props / trimming settings in renamed `.csproj` files | P2 |
| 1.6 | npm package `forma-3d` → `sculta-3d`, binaries `sculta`/`sculta-3d`/`sculta-mcp`, exports `./sculta.wasm` | `package.json` | [R] WASM bridge filenames, `.d.ts`, `WasmMainJSPath`, npm identity docs | P2 |
| 1.7 | New `package-lock.json`, `@anomaly/tear` devDependency, `test:tear` (`--runs 100`) | `package.json`, `tear.pins.json` | [V]/[N] port the *expectations* into C# golden tests; do not introduce npm tooling into the C# solution | P2 |
| 1.8 | New SHA-256-verified installers + release workflow | `scripts/install.sh`, `install.ps1`, `.github/workflows/release-macos-windows.yml` | [N] C# distribution: AOT publish + checksum manifests (or document parity gap); any `.github/` content is optional non-executing reference only — no CI is created or relied upon | P3 |
| 1.9 | Grammar file rename `forma_pipe.gbnf` → `sculta_pipe.gbnf` | `grammar/` | [R] file, embedded logical name, `SpecCatalog`, docs | P0 |
| 1.10 | Fixtures `tests/e2e/fixtures/*.forma` → `*.sculta` (22 files) | `tests/e2e/fixtures/` | [R] all test scripts and temp files `.forma` → `.sculta` | P0 |

## 2. Global naming / wire contracts

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 2.1 | `FORMA_BIN` → `SCULTA_BIN` | `docs/reference/cli.md` env table | [R] sandbox helper + docs | P0 |
| 2.2 | `FORMA_BIND`/`FORMA_WORKERS` → `SCULTA_BIND`/`SCULTA_WORKERS` | `Dockerfile`, `sculta-server` | [R] `ServerOptions`, Dockerfile | P0 |
| 2.3 | `FORMA_MCP_LOG` → `SCULTA_MCP_LOG`; add `SCULTA_MCP_ROOT` | `sculta-mcp`, `fs_roots.rs` | [R]+[N] `McpCliOptions`; implement root sandbox (2.4) | P0/P2 |
| 2.4 | `FORMA_BOOLEAN_APPROXIMATE` → `SCULTA_BOOLEAN_APPROXIMATE` | `boolean.rs` `BOOLEAN_APPROXIMATE_CODE` | [R]+[E] lint DTOs, `Observation`, CLI/MCP/HTTP reporting | P1 |
| 2.5 | `X-Forma-*` → `X-Sculta-*` telemetry headers | `sculta-server` | [R] `FormaServerApp` + server tests | P0 |
| 2.6 | GLB/STL/STEP generator strings and extras `forma_yup` → sculta equivalents | `export.rs`, `export_opts.rs` | [R]+[V] exporter + importer reader must change together; update golden GLBs | P1 |
| 2.7 | Dialect aliases `forma-pipe`/`forma-dsl` → `sculta-pipe`/`sculta-dsl`; C-ABI `forma_*` → `sculta_*` | `sculta-lang`, `sculta-wasm` | [R] `Dialect.cs`, WASM exports/bridge | P0 |
| 2.8 | Asset/demo brand names `05_forma_plaque` → `05_sculta_plaque`, `why-forma.md` → `why-sculta.md`, `contribute/forma-*.md` → `sculta-*.md` | assets/docs/contribute | [R] docs and asset references | P1 |

## 3. Core kernel (`sculta-core` ↔ `Forma.Kernel` / `Forma.Primitives` / `Forma.Application`)

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 3.1 | **Localized CSG** `LocalPatch` (SAT window, frozen seam, one-ring retry, bit-identical kept vertices) | `boolean.rs`, `docs/explanation/architecture.md` §"Localized booleans" | [N] `Sculta.Kernel.Boolean.LocalizedBooleanPatcher`; keep whole-mesh path as fallback | P1 |
| 3.2 | **Exact split step** `split_tri_arrangement` + private `cdt.rs` with constrained Delaunay, lexicographic crossing points, graded long-edge splitting, plane-splitter fallback | `boolean.rs`, `cdt.rs` | [N] `Sculta.Kernel.Boolean.ExactTriangleSplitter` + `ConstrainedDelaunay` | P1 |
| 3.3 | **Compact rebuilt faces** via Delaunay edge flips (positions unchanged) | `docs/explanation/architecture.md` | [N] `PlanarRegionCompactor` | P2 |
| 3.4 | **Certificates**: incremental self-intersection (`certify_from_operand`) + manifold certificate, geometry-fingerprint keyed, invalidation on change | `boolean.rs`, `mesh.rs` `geometry_fingerprint`, `self_intersection_certified`, `manifold_certified` | [N] `MeshCertificate` on `PolyMesh`; `MeshInvariantsVerifier` skips certified passes | P1 |
| 3.5 | **Boolean nudge policy v2**: `ToolNudge`, `ToolNudgeKind`, `with_tool_nudge_report`, `accept_boolean_nudges`, `require_unperturbed_session`, strict exit 3 / HTTP 422 | `boolean.rs`, `scene.rs`, `sculta-server` | [E] policy + `Observation.boolean_approximate` + exit/HTTP mapping; C# already has perturbation retry but not the report/rollback policy | P1 |
| 3.6 | **Feature extraction** `MeshFeatures`, `PlanarRegion`, `CylindricalFeature`, `WallThicknessReport`, `features(part)` query, cached lazily | `features.rs`, `scene.rs::features` | [N] `Sculta.Kernel.Spatial`/`Features` + `CachedPart` integration; exposed via `inspect` | P2 |
| 3.7 | **Analytic surfaces** `AnalyticSurface`/`SurfaceRef` (Plane/Cylinder/Cone/Sphere/Torus), signed distance, normals, projection, transforms | `analytic.rs` | [N] `Sculta.Primitives.Analytic` domain type; tag faces on primitives/booleans | P2 |
| 3.8 | New geometry types: `Texture`, `Tag`, `Pivot`, `TangentMode` (Mikk/Radial), `DecalAnchor`, `MeshRenderMeta` | `mesh.rs` | [N] primitives + per-part render metadata | P2 |
| 3.9 | Mesh helpers: `compute_corner_normals[_flat]`, `triangulate_face_corners`, `assign_material_selector`, `infer_radial_axis` | `mesh.rs` | [E] `Forma.Kernel.Rendering` equivalents | P2 |
| 3.10 | `icosphere(r, subdiv=1)` (MAX_ICOSPHERE_SUBDIV=5, 20·4^n faces) | `primitives.rs`, `scene.rs::add_icosphere` | [N] primitive + validator | P2 |
| 3.11 | New/changed primitive parameters: `sphere segs/rings`, `torus segs/rings`, `revolve segs` 3–128 (warning on open profile), `pipe segs`, thread ring rules (8/pitch, max 2048), `loft segs 8..128`, `loft exact` | `primitives.rs`, `docs/reference/language-and-formats.md` | [E] primitive builders + ArgBinder validation | P2 |
| 3.12 | `tangents`, `vcolor`/`bake_color`, `decal_anchor`/`anchor`, `pivot(...)` mesh ops | `scene.rs`, `mesh.rs` | [N] kernel operations + language binding | P2 |
| 3.13 | `fs_roots` shared sandbox: `ROOT_ENV`, `canonical_path`, `normalize_lexically`, `parse_roots_from`, `parse_mcp_root_args`, `check_inside_roots` | `fs_roots.rs` | [N] `Sculta.Application.Policies.FsRootsPolicy` shared by MCP/print/CAD | P2 |
| 3.14 | Scene: `set_unit`, group pivots, frames (`load_scene(frames=true)`), placed nodes, consumed-helper tracking, `with_transaction`, checkpoint helpers, certificates per part | `scene.rs` | [E] `ModelingScene` + `SceneSnapshot` + `SceneInstance` | P2 |
| 3.15 | BVH4 and private SIMD module for localized query acceleration | `bvh4.rs`, `simd.rs` | [V]/[E] C# `TriangleBvh` parity check; add BVH4 only if benchmarks require | P3 |
| 3.16 | `LintProfile` general/mechanical/print; `LintOptions::for_profile`; 13 documented lint codes | `invariants.rs`, `docs/reference/cli.md` | [E] `CraftsmanshipLinter` profiles + code strings | P1 |
| 3.17 | New core tests: boolean nudge, CSG localized, features, icosphere, GLB dropped features, vertex colors, step analytic, lint codes doc, OBJ comments, STL facets, near contact, decimate intersections | `sculta-core/tests/` (16 files) | [N] port assertions into `Sculta.Kernel.Tests` | P1–P2 |

## 4. Language + grammar (`sculta-lang` ↔ `Forma.Language`)

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 4.1 | Grammar `//` floor division and `%` floored remainder; precedence like `*`/`/` | `grammar/sculta_pipe.gbnf`, `docs/reference/language-and-formats.md` | [E] lexer/parser/GBNF + spec text | P1 |
| 4.2 | Comprehensions over **arbitrary expressions** and **tuple targets** `(x,z)`; 1/2/3-arg `range` | `grammar/sculta_pipe.gbnf` `comp-targets` | [E] `PipeParser`/`PipeEvaluator` | P1 |
| 4.3 | Expression maths: `floor`/`ceil`/`round`, `min`/`max`, `clamp`, string `+`, `len`, `sum`, `pow`, stateless `rand(i, seed=0)` (SplitMix64) | `SPEC_PIPE`, `docs/reference/language-and-formats.md` | [E] new AST/eval nodes; deterministic across native/WASM | P1 |
| 4.4 | `#` comments (own line/trailing, quoted `#` kept), no `/* */`; trailing grammar comment | `lang`, GBNF | [E] lexer + GBNF | P1 |
| 4.5 | `LangError::InvariantViolation{context,part,reason}` typed errors; typed eval variants with unit; BOM stripping; `op_usage_hint` | `sculta-lang/src/lib.rs` | [E] exception/DTO model, error scent | P2 |
| 4.6 | New ops in SPEC/spec topics: `features`, `load_scene(frames=)`, `load_solid`, `tangents`, `vcolor`, `decal_anchor`, `pivot`, `normals` topic alias | `sculta-lang/src/lib.rs`, `docs/reference/language-and-formats.md` | [E] `SpecCatalog`, topic specs, GBNF, evaluator | P2 |
| 4.7 | New private modules `bare_expr.rs`, `pipe_expr.rs` (bare axis/mesh expressions) | `sculta-lang/src/` | [E] parser refactor if needed for behavior | P2 |
| 4.8 | New lang tests: expression maths, GBNF grammar, group pivot, icosphere, evaluate history, bare expr, point tuple, tool nudge warning, etc. (21 files) | `sculta-lang/tests/` | [N] port into `Sculta.Language.Tests` | P1–P2 |

## 5. CLI (`sculta-cli` ↔ `Forma.Cli`)

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 5.1 | New `inspect <file.glb|obj|stl>` subcommand (`--unit`, `--json`, `--yup/--no-yup`): invariants + CAD facts | `sculta-cli/src/main.rs`, `render/...` | [N] `CliCommand.Inspect` + `Sculta.Kernel.Features` | P2 |
| 5.2 | `lint --profile general|mechanical|print` (implies `--critique`) | `sculta-cli/src/main.rs` | [E] `CliArgumentParser`, linter profiles | P1 |
| 5.3 | `--contact-tolerance LEN`, `--report-disjoint`, `--raw-box` semantics, 13 lint codes | `sculta-cli`, `docs/reference/cli.md` | [E] spatial service + lint DTO + CLI | P1 |
| 5.4 | `--pivot origin|center|base`, `--smooth DEG` (default 35) as eval defaults | `sculta-cli`, `export_opts.rs` | [E] export settings + scene defaults | P2 |
| 5.5 | `render --camera FILE` explicit camera frame (`eye`, `target`, `up`, `width`, `height`, `ortho_height` XOR `fov_y_degrees`, 1–2048 px) | `sculta-cli/src/camera.rs`, `render/camera.rs` | [N] `Sculta.Kernel.Rendering.CameraFrame` + JSON context | P2 |
| 5.6 | `--` end-of-options; per-subcommand help (`sculta help <cmd>`); comma-separated multi-output `--out`; broken-pipe handling; `docs` hint | `sculta-cli/src/main.rs`, `bin/sculta.mjs` | [E] `CliArgumentParser`/`HelpText` | P2 |
| 5.7 | Strict boolean approximation → exit 3, writes no output; warning text with model-unit movement | `docs/reference/cli.md`, `boolean.rs` | [E] `CliExitCode`, `CliApplication` | P1 |
| 5.8 | CLI tests: boolean approximate, export flags, inspect (GLB parts/units/wt reason), overlap hint, subcommand help | `sculta-cli/tests/` (7 files) | [N] port into `Sculta.Cli.Tests` | P1–P2 |

## 6. MCP (`sculta-mcp` ↔ `Forma.Mcp`)

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 6.1 | 4 tools preserved: `eval`, `inspect`, `tx`, `export`; schema now ~1,000 `o200k` tokens (was 900/800) | `sculta-mcp`, `AGENTS.md` | [V]/[E] re-baseline C# schema gate; keep tool count at 4 | P1 |
| 6.2 | `eval` gains `part` arg and `view` enum; fused `out[]` already present; auto-lint on eval; delta-first observation with `sync:` staleness | `sculta-mcp`, `SKILL.md` | [V]/[E] C# already has fused out + sync; add `part`/`view`, auto-lint | P1 |
| 6.3 | `inspect` gains `part` (CAD facts via `features`), `lint: true` (contact graph), `topic: "normals"` | `sculta-mcp`, `docs/reference/apis.md` | [E] dispatcher + spec catalog | P2 |
| 6.4 | `--root DIR` (repeatable) / `SCULTA_MCP_ROOT=DIR[:DIR]` sandboxing for MCP, print-MCP and CAD-MCP; symlink/.. resolution, refuse whole request; invalid root → exit 2 | `fs_roots.rs`, `sculta-mcp/tests/root_args.rs` | [N] shared `FsRootsPolicy` + option parsing in all three servers | P2 |
| 6.5 | Relative paths resolve from launch folder if inside a root else from first root; directories auto-created | `docs/reference/apis.md`, `sculta-mcp` | [E] path dispatcher | P2 |
| 6.6 | PNGs inline with real dimensions (`png_dimensions`); batched `paths[]`; multi-part/consumed-helper notes | `sculta-mcp` | [E] result formatting | P2 |
| 6.7 | `--log` JSONL journal renamed env `SCULTA_MCP_LOG` | `sculta-mcp` | [R] `McpCliOptions` | P0 |
| 6.8 | Strict argument validation helpers `opt_arg`, `opt_bool`, `opt_str`, `export_options` | `sculta-mcp` | [V] C# dispatcher has strict parsing; verify parity | P2 |

## 7. HTTP server (`sculta-server` ↔ `Forma.Server`)

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 7.1 | `/v1/eval` JSON gains `boolean_approximate` field | `sculta-server/src/main.rs` | [E] `ServerContracts` + JSON context | P1 |
| 7.2 | Binary formats return **HTTP 422** for perturbed booleans even in permissive mode; JSON returns warning | `sculta-server`, test `issue_490_http_reports_perturbed_boolean` | [E] `FormaServerApp` failure mapping | P1 |
| 7.3 | GLB unit conversion for requested `unit`; scale epsilon 1e-6 → 1e-9; `100 Continue` handling | `sculta-server` | [E] unit boundary + request pipeline | P2 |
| 7.4 | Hardened limits unchanged (16 MiB, 1,024 statements, no fs import, bounded queue, 15 s) | `docs/explanation/architecture.md` | [V] C# already matches | P0 |

## 8. WASM / npm (`sculta-wasm` ↔ `Forma.Wasm`)

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 8.1 | New C-ABI `sculta_boolean_nudge_policy_version() -> u32 { 2 }` | `sculta-wasm/src/lib.rs` | [N] new `[JSExport]`/C-ABI export | P2 |
| 8.2 | New `sculta_session_insert_asset`, `sculta_session_eval_with_unit`; all C-ABI fns `unsafe extern "C"` with SAFETY docs | `sculta-wasm/src/lib.rs` | [E] WASM session runtime exports | P2 |
| 8.3 | Three conditional npm entries (`lib/index.mjs`, `lib/edge.mjs`, `lib/workerd.mjs`) with trap recovery | `lib/`, `docs/how-to/embed-wasm-js.md` | [N] `wwwroot/sculta-*.mjs` bridge split + `.d.ts` | P2 |
| 8.4 | SIMD128 build flags (`+simd128`, `wasm-opt --enable-simd`) | `package.json` | [V] C# browser-wasm parity check | P3 |
| 8.5 | Transparent RGBA PNG + `labels:false` preview options; `exportViewPngBytes` | `docs/how-to/transparent-glb-materials.md`, `SKILL.md` | [E] renderer options + WASM export | P2 |

## 9. Formats / IO (`sculta-core` export/import ↔ `Forma.IO`)

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 9.1 | **STEP export: faceted → analytic B-Rep AP214** with exact LINE/CIRCLE/ELLIPSE/B_SPLINE_CURVE edges and planar-facet fallback | `step_brep.rs`, `export.rs`, `analytic.rs` | [N] `Sculta.IO.Exporters.AnalyticStepExporter`; keep faceted exporter as fallback | P2 |
| 9.2 | STEP **import is opt-in only** (`sculta-cad`), not core | `crates/sculta-cad/src/step_import.rs` | [N] place STEP importer in `Sculta.Cad`, not core | P3 |
| 9.3 | GLB textures/images/samplers passthrough (baseColor/emissive, `KHR_texture_transform`) | `export.rs`, `import.rs`, `docs/reference/language-and-formats.md` | [N] `GlbTextures`, `Texture` type, importer support | P2 |
| 9.4 | GLB `TANGENT` via MikkTSpace-style or radial mode; `COLOR_0` vertex colors; pivot/smoothing settings; decal provenance in extras; `boolean_approximate` extra | `export_opts.rs`, `mesh.rs` | [N]/[E] export settings object + exporters | P2 |
| 9.5 | GLB import: `read_glb_parts`, `load_scene(frames=true)`, `load_solid`, discarded-map warnings, weld quantization from AABB for µm | `import.rs` | [E] `GlbImporter` + scene frames | P2 |
| 9.6 | OBJ import: `\` continuations, inline `#` comments, exact bit-pattern welding instead of 1e5 grid snap | `import.rs` | [E] `ObjImporter` | P2 |
| 9.7 | STL import: exact 84+50·n binary validation (32-bit overflow fix), robust ASCII parser, deferred welding | `import.rs` | [E] `StlImporter` | P2 |
| 9.8 | Transparent preview PNG + labels option; `render --camera` | `render.rs`, `render/camera.rs` | [E] `SoftwareRenderer` + `Sculta.IO` PNG path | P2 |
| 9.9 | Import safety budgets unchanged (32 MiB, 200k faces, 4096 instances, 16384 nodes) | `docs/reference/language-and-formats.md` | [V] C# `ImportLimits` already matches | P0 |

## 10. Print addon (`sculta-print` ↔ `Forma.Addons.Print`)

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 10.1 | Tier 1 scope unchanged (18 profiles, 9 materials, 6 inserts, 9 DFM checks, heatmaps, auto-orientation, 3MF/STEP) | `ROADMAP.md`, `crates/sculta-print` | [V] C# Phase 6C already at parity | P0 |
| 10.2 | `LoadedGeometry.mesh_unit: Option<Unit>`; `export_format_output_unit(ext)` (glb/gltf→m, others→mm); rewritten unit flow | `sculta-print/src/{units,export_3mf,dfm,bvh,mcp}.rs` | [E] `PrintUnitBridge`, `PrintExporter` unit semantics | P2 |
| 10.3 | New `check`/`orient` flags `--detail summary|compact|full`, `--include-faces`; `JsonDetail`; generic JSON reports | `sculta-print/src/{lib,cmd}.rs` | [E] `DfmAuditor` reporting + CLI | P2 |
| 10.4 | New `CompactDfmReport`, `SummaryDfmReport` public types | `sculta-print/src/lib.rs` | [E] DTOs | P2 |
| 10.5 | `--mcp [--root DIR]` sandboxing; `output_unit` in JSON payloads | `sculta-print/src/mcp.rs` | [E] print MCP + FsRootsPolicy | P2 |

## 11. NEW: `sculta-cad` addon (no C# equivalent)

| # | Module | Rust reference | C# target | Pri |
| --- | --- | --- | --- | --- |
| 11.1 | `step_import`: ISO 10303-21 AP203/214/242 parser/inspector/importer, analytic surfaces + assembly trees + COLOUR_RGB | `crates/sculta-cad/src/step_import.rs` | `Sculta.Cad.StepImport` + `AnalyticStepImporter` | P3 |
| 11.2 | `nurbs`: Cox-de Boor A2.3 basis/partials, Coons + clamped-uniform constructors, quad/tri tessellation | `nurbs.rs` | `Sculta.Cad.Nurbs` | P3 |
| 11.3 | `cnc_dfm`: 6 checks × machines (3axis/5axis/lathe) × materials (alu6061/steel304/brass360/delrin) | `cnc_dfm.rs` | `Sculta.Cad.CncDfm` | P3 |
| 11.4 | `fits`: ISO 286-1/2 IT5..IT11, 1..500 mm; metric fasteners M2..M12 | `fits.rs` | `Sculta.Cad.Fits` | P3 |
| 11.5 | `params`: extract slider schema from `# [min..max, step=s] unit: Label` comments, bounded override eval, variant drift | `params.rs` | `Sculta.Cad.Params` (depends on `Sculta.Language`) | P3 |
| 11.6 | `spatial`: point probing of analytic surfaces, named anchors (`on_surface`/`drifted`/`detached`) | `spatial.rs` | `Sculta.Cad.SpatialProbe` | P3 |
| 11.7 | CLI `inspect-step`, `import-step`, `cnc-check`, `fit`, `hardware`, `params`, `probe` | `sculta-cad/src/main.rs` | `Sculta.Cad` exe `sculta-cad` | P3 |
| 11.8 | MCP 6 tools `cad_inspect_step`, `cad_import_step`, `cad_cnc_check`, `cad_iso_fit`, `cad_params`, `cad_probe`, with `--root` | `sculta-cad/src/mcp.rs` | `Sculta.Cad` opt-in MCP server | P3 |
| 11.9 | Loaders for `.sculta/.step/.stp/.glb/.obj/.stl`, inline scripts, root-bound variants | `sculta-cad/src/lib.rs` | `CadInputLoader` | P3 |
| 11.10 | Tests: `cad_pipeline.rs`, 2 `.tear.ts` files | `sculta-cad/tests/` | `Sculta.Cad.Tests` | P3 |

## 12. Tests, benchmarks and distribution artifacts

| # | Delta | Rust reference | C# disposition | Pri |
| --- | --- | --- | --- | --- |
| 12.1 | New `bench/csg_bench.py`, `csg_parity.py`, `csg_fuzz.py`, `csg/` corpora | `bench/` | [N] C# CSG parity + fuzz runner in `Sculta.Benchmarks` | P1 |
| 12.2 | `stress_matrix_100.py` 100-scene native/WASM/trimesh matrix | `bench/stress_matrix_100.py` | [N] C# 100-scene parity corpus (golden GLBs) | P2 |
| 12.3 | ~85 new `.tear.ts` behavior tests + `tests/native/` 9 files | `tests/` | [N] translate the *assertions* into xUnit golden tests; no JS tooling in C# | P2 |
| 12.4 | New Rust integration tests: 16 core + 21 lang + 7 cli + 1 mcp + CAD | `*/tests/` | [N] port cases into matching C# test projects | P1–P3 |
| 12.5 | 22 fixture scripts renamed `.forma` → `.sculta` | `tests/e2e/fixtures/` | [R] rename + verify | P0 |
| 12.6 | New docs: `agent-setup.md`, `transparent-glb-materials.md`, 2 examples dirs | `docs/`, `examples/` | [N] C# `SKILL.md`/`llms.txt`/`AGENTS.md` + examples | P3 |
| 12.7 | README benchmark tables updated (100-scene matrix, fused MCP turns, localized CSG 1.58×) | `README.md` | [V] document C# equivalents only where measured; never copy unverified numbers | P3 |

---

## Priority meaning

- **P0** — rename/baseline; must land together or builds/tests break.
- **P1** — behavior-critical kernel/language/MCP deltas; gate further work.
- **P2** — feature parity work packages.
- **P3** — opt-in addon, distribution and documentation.

The C# work-package ordering in `05-FEATURE-INCORPORATION-PLAN.md` follows
these priorities, with the caveat that P3 CAD work is sequenced **last** to
protect core isolation.
