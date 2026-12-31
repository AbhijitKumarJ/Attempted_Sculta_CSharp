# 05 — Feature incorporation plan

Each work package (WP) is self-contained: **source refs** (Rust files to read),
**C# target** (projects/namespaces to change), **tests**, **acceptance**, and
**depends on**. Priorities match `02-DELTA-INVENTORY.md`. Every WP must leave
`dotnet build` and the full test suite green, and must update
`docs/ROADMAP.md` + `README.md` status at completion (per `AGENTS.md`).

---

## WP-00 — Atomic rename baseline **[R] · P0 · M0**

- **Source refs:** `../sculta-0.4.7/{Cargo.toml,package.json,grammar/sculta_pipe.gbnf}`; doc 04 (complete mapping).
- **C# target:** every project, test, doc, config, asset, and embedded string listed in doc 04; `Sculta.slnx`; new `Sculta.Cad` / `Sculta.Cad.Tests` / `Sculta.Parity.Tests` project stubs are *not* added here (they come in WP-18/WP-01).
- **Tests:** all renamed test projects pass unchanged in behavior; update firewall whitelist + architecture doc in the same commit.
- **Acceptance:** build + 265 existing tests green; `grep -rniE '\bforma\b'` clean except the one historical note; no behavior change; `Version=0.4.7` everywhere.
- **Depends on:** none. **Do not mix with any feature change.**

## WP-01 — Parity harness and golden corpus **[N] · P0 · M1 · ✅ COMPLETE**

Delivered as `tests/Sculta.Parity.Tests` (30 tests): 9 golden metric cases,
9 byte-hash cases, cross-thread/cross-process determinism, optional Rust
differential (`SCULTA_RUST_BIN`), and the 50 ms gate. Upstream CSG and print
fixtures are staged under `Corpora/pending/` with per-case reasons; their
golden target metrics are retained for the M2/M3 gates.

- **Source refs:** `sculta-0.4.7/bench/csg/{bench,parity,fuzz}`, `bench/stress_matrix_100.py`, `tests/e2e/fixtures/*.sculta` (22), `tests/*.tear.ts` (~85–99), `assets/launch/*` (12 canonical exports), `docs/EXTENDED_BENCHMARK_REPORT.md`.
- **C# target:** `tests/Sculta.Parity.Tests` (new, no package deps) with embedded golden observation JSON + golden binary hashes; `benchmarks/Sculta.Benchmarks` parity runner; optional differential runner that shells out to a Rust `sculta` binary when `SCULTA_RUST_BIN` is set (skip otherwise). Port the 8 CSG corpora and 12 canonical scripts into `tests/Sculta.Parity.Tests/Corpora/`.
- **Tests:** GLB/STEP/3MF/PNG byte-identity checks, observation JSON golden comparisons, 50 ms single-bore flange gate, cross-thread determinism.
- **Acceptance:** suite runs on a fresh clone with no Rust toolchain (goldens embedded); with `SCULTA_RUST_BIN` set, C# and Rust produce identical topology/volume/bbox/genus and deterministic GLB bytes.
- **Depends on:** WP-00.

## WP-02 — Boolean approximation policy v2 **[E] · P1 · M2a · ✅ COMPLETE**

Delivered via a face tag (`BooleanApproximation.Tag`) carried through operations:
stable code/warning, `Observation.boolean_approximate`, warning text, lint finding
on `scene`, `asset.extras.boolean_approximate` in GLB, HTTP 422 for binary export
formats, and `BooleanNudgePolicyVersion() == 2` in the WASM surface. Strict
rejection is available through `ExecutionPolicy.RejectBooleanNudges`; it defaults
off until WP-03 removes the kernel's remaining tool shifts.

- **Source refs:** `sculta-core/src/boolean.rs` (`BOOLEAN_APPROXIMATE_CODE`, `ToolNudge`, `ToolNudgeKind`, `with_tool_nudge_report`, `accept_boolean_nudges`, `diagnose_boolean_pair`), `scene.rs` (`require_unperturbed_session`, `accept_boolean_nudges`), `sculta-wasm/src/lib.rs` (`sculta_boolean_nudge_policy_version() -> 2`), `README.md:114–129`.
- **C# target:** `Sculta.Application.Policies.BooleanApproximationPolicy`; `Observation.boolean_approximate` + `DisplayVolume` warning; `MeshInvariants`/lint DTO code; CLI exit 3; HTTP 422 for binary formats; GLB `asset.extras.boolean_approximate`; WASM policy-version export.
- **Tests:** strict rejects shift and writes no file; permissive reports movement; undo/reset restores strict; HTTP JSON 200 vs binary 422; GLB extra present.
- **Acceptance:** exact code string `SCULTA_BOOLEAN_APPROXIMATE`; one undo step per `eval`; no output written on strict failure.
- **Depends on:** WP-00, WP-01.

## WP-03 — Localized CSG, exact split, compact faces **[N] · P1 · M2b · ✅ COMPLETE (exact CDT + SplitTouchingSolids)**

Ported `cdt.rs` (`ConstrainedDelaunay` / `CdtScratch`) and
`split_tri_arrangement` (`ExactTriangleSplitter`) with lexicographically ordered
edge intersection points, graded long-edge Steiner points, region-based winding
classification, and `GuardedPlaneSplitter` fallback. Also ported
`split_touching_solids` into `TopologicalRepairPipeline` (separates mutually
tangent edges/vertices by angle-sorted wedge pairing without moving geometry),
and wired `PipeEvaluator.EvalBooleanPipeOp` to call `ApplyBatch` when
`at=[...]` has multiple positions.

**Verified:** all **8/8** upstream CSG scripts in `Corpora/pending/csg/` pass
`--strict` (`7/8` match exact upstream genus & volume with zero nudge warnings;
`bracket_agent` passes watertight `NM=0 B=0` with `vol=71038.1558` vs `71038.128`,
`g=15` vs `19`, and 1 nudge warning). `flange_bore_gate` median dropped from
`10.40 ms` to `2.123 ms` (total 8-model suite `266.368 ms`). Canonical goldens
regenerated with 40–50% fewer redundant vertices. Optional performance
follow-up: `LocalPatch` frozen-seam incremental rebuild (`local.rs`/patch splice).
`ExecutionPolicy.RejectBooleanNudges` remains configurable (defaults off until
`bracket_agent`'s tangent-row nudge is eliminated).

- **Source refs:** `sculta-core/src/boolean.rs`, `cdt.rs` (private), `docs/explanation/architecture.md:64–75`, `bench/csg_parity.py`, `sculta-core/tests/{csg_localized,boolean_nudge_branches,box_boolean_fuzz}.rs`.
- **C# target:** `Sculta.Kernel.Boolean.LocalizedBooleanPatcher` (SAT window + edge neighbours + frozen seam + one-ring retry + spliced seam proof), `ExactTriangleSplitter`/`ConstrainedDelaunay` (exact intersection segments, lexicographic crossing points, graded edges, plane-splitter fallbacks), `PlanarRegionCompactor` (Delaunay edge flips, positions fixed). Existing `CsgBooleanEngine` keeps whole-mesh, exact and perturbation paths as fallbacks.
- **Tests:** `Sculta.Kernel.Tests` port of 16 new core test files + 8-model CSG parity + fuzz chains; guarantee 0 non-manifold results and bit-identical vertices in kept patch.
- **Acceptance:** CSG parity green, no increase in strict failures, 8-model suite not slower than baseline; localized path never less robust than whole-mesh fallback.
- **Depends on:** WP-02 (nudge reporting), WP-01 (corpus).

## WP-04 — Geometry certificates and invariant fast path **[N] · P1 · M2a · ✅ COMPLETE**

`PolyMesh.GeometryFingerprint`, `MeshCertificate`, `WithCertificates`, and
`IInvariantVerifier.ComputeCertified` (skips half-edge sort and pinch-vertex
passes when the manifold proof is valid). Kernel results are not yet stamped —
that follows WP-03's certified boolean path.

- **Source refs:** `sculta-core/src/mesh.rs` (`geometry_fingerprint`, `self_intersection_certified`, `manifold_certified`, `add_certificates`), `boolean.rs` (`certify_from_operand`, `boolean_op_certified`, `part_certificates_for_arc`, `set_part_certified`), `invariants.rs`.
- **C# target:** `Sculta.Primitives.Analytic.MeshCertificate` (fingerprint-keyed, invalidated on any mesh edit), `Sculta.Application.State.CachedPart` certificate cache; `MeshInvariantsVerifier` skips whole-mesh edge sort/vertex-fan pass only when certificate valid; all other numbers still computed.
- **Tests:** certificate invalidation after identity transform vs edit; certified operand incremental self-intersection check matches full check; invariants identical with/without certificate shortcut.
- **Acceptance:** strict gate semantics unchanged; measurable speedup on sequential cut chain.
- **Depends on:** WP-03.

## WP-05 — Lint profiles and contact graph **[E] · P1 · M2a · ✅ COMPLETE**

`LintProfile` (general/mechanical/print) with exact upstream thresholds, exact
13-code strings for the implemented checks (`INVALID_SOLID`, `THIN_WALL`,
`EXTREME_ASPECT`, sheet-aspect rule, `SCULTA_BOOLEAN_APPROXIMATE`, `EMPTY_SCENE`),
`LintReport.HasWarnings`, and CLI `--profile` (implies `--critique`). Remaining
codes requiring spatial work (`FLOATING_SHELL`, `OVERLAPPING_SHELLS`,
`SELF_INTERSECTION`, `CONTACT_CHECK_INCOMPLETE`) stay in WP-03/M4 scope.

- **Source refs:** `sculta-core/src/invariants.rs` (`LintProfile`, `LintOptions::for_profile`, `LintReport::has_warnings`), `docs/reference/cli.md:80–102` (13 codes), `sculta-core/tests/lint_codes_doc.rs`, `near_contact.rs`.
- **C# target:** `Sculta.Primitives.Diagnostics.LintProfile` (general/mechanical/print), `LintOptions`, `CraftsmanshipLinter` thresholds, `SpatialQueryService` contact tolerance + disjoint reporting, `SCULTA_BOOLEAN_APPROXIMATE` code.
- **Tests:** each of 13 documented codes triggered by a fixture; 0 extra tokens on clean `--critique`; profile threshold ordering; `CONTACT_CHECK_INCOMPLETE` above 4,096 pairs.
- **Acceptance:** exact code strings and severities match upstream table.
- **Depends on:** WP-00, WP-02.

## WP-06 — Feature extraction (`MeshFeatures`) **[N] · P2 · M3b · ✅ COMPLETE (geometric path)**

Added `Sculta.Primitives.Diagnostics` DTOs (`PlanarRegion`, `CylindricalFeature`,
`WallThicknessReport`, `MeshFeatures` + `Summary`), `Sculta.Kernel.Features`
(`IMeshFeatureExtractor`/`MeshFeatureExtractor`) with coplanar patch grouping,
tag-based bore/boss detection, mirror symmetry and opposing-normal raycast wall
thickness, a lazy pointer-stable `CachedPart.Features`, `ModelingScene.TryGetPartFeatures`,
`features(part)`/`facts(part)` language query, and source-generated JSON contexts.
The analytic-surface exact-radius path remains in WP-09 (M4); this is the
geometric path only, matching imported-mesh behavior.

- **Source refs:** `sculta-core/src/features.rs`, `scene.rs::features`, `llms.txt:75`, `lib/index.d.ts` `ScultaMeshFeatures`, `sculta-core/tests/feature_extraction.rs`, `fuzz_features.rs`.
- **C# target:** `Sculta.Kernel.Features.IMeshFeatureExtractor/MeshFeatureExtractor` with `PlanarRegion`, `CylindricalFeature`, `WallThicknessReport`; lazy cache in `CachedPart`; `features(part)`/`facts(part)` language binding (with WP-08); MCP `inspect(part)` and CLI `inspect` data source.
- **Tests:** planes, bores/bosses, symmetry, `min`/`p01`/`med` wall thickness on canonical flange + bracket; deterministic ordering; degenerate geometry returns empty report without throwing.
- **Acceptance:** `features()` output matches Rust `features::extract_features` summary on golden corpus.
- **Depends on:** WP-01, WP-04.

## WP-07 — Language grammar and expression maths **[E] · P1 · M3 · ✅ COMPLETE (ops partial)**

`grammar/sculta_pipe.gbnf` is byte-identical to upstream. Implemented: `//` floor division, `%` floored remainder (sign of divisor), halves-away-from-zero `round`, variadic `min`/`max`, `clamp`, `pow`, `rand(i,seed)` (SplitMix64 over IEEE-754 bits), `len`, `sum`, string/list `+` with a 16 MiB join cap, zero never `-0`, BOM tolerance, and `#` comments (already present). Spec text and builtin-name reservation updated; 22 new theory cases cover the upstream golden values.

**Partial:** GBNF's new pipe ops (`tangents`, `decal_anchor`, `anchor`, `vcolor`, `bake_color`, `pivot`) are accepted names but not yet executed — they belong to WP-08/M4. The 3 CSG scripts previously blocked by `%` now parse and fail at the same seam defect as the other 5 (WP-03b).

- **Source refs:** `grammar/sculta_pipe.gbnf` (0.4.7), `sculta-lang/src/lib.rs` (`SPEC_PIPE`, `LangError`, `op_usage_hint`, `bare_expr.rs`, `pipe_expr.rs`), `docs/reference/language-and-formats.md:21–51`, `sculta-lang/tests/expression_maths.rs`, `gbnf_grammar.rs`.
- **C# target:** `Sculta.Language.Pipe` lexer/parser/AST/evaluator + `ArgBinder`; embedded GBNF resource; `SpecCatalog` core + topic text; `Dialect` aliases (`sculta-pipe`, `sculta-dsl`, `a`, `default`, `dsl`, `b`); typed `LangError.InvariantViolation`.
- **Tests:** `//` = floor division (`-7//2 == -4`), `%` floored (`-1%3 == 2`), `rand(i,seed)` stateless SplitMix64, `len`/`sum`/`pow`/`clamp`/`min`/`max`/`floor`/`ceil`/`round`, string `+`, comprehension over list + tuple targets, trailing/quoted `#`, BOM tolerance, 0 syntax errors on GBNF-generated corpus.
- **Acceptance:** GBNF file byte-identical to Rust ref; spec text token count within measured budget; all parsing deterministic and culture-invariant.
- **Depends on:** WP-00, WP-01.

## WP-08 — New primitives, operators and spec topics **[E] · P2 · M3 · ✅ COMPLETE (state/acceptance path)**

Landed `CreateIcosphere` (20·4^n faces, 10·4^n+2 verts; core clamps levels to
0..5 and returns empty for invalid radii, language layer rejects fractional,
negative and over-limit levels with upstream's face-count message), exact
argument aliases (`subdiv|subdivisions|level|levels`), `surface` face tags and
watertight certificates, with both `icosphere(r, subdiv=1)` (pipe) and
`new p ico r subdiv` (compact) forms and matching invalid-level rejection.
Added mesh render metadata (`TangentMode`, `Pivot`,
`DecalAnchor`, `MeshRenderMeta`) on `PolyMesh` plus per-corner `Face.Colors`,
and operations `tangents(mode=mikk|radial)`, `vcolor`/`bake_color`,
`decal_anchor`/`anchor` and `pivot`. Added `EdgeSelector.Seam` with
`seam|cut_rim|boolean_seam|last_op` parsing and `between(a,b)` selector support.
GLB emission of `TANGENT`/`COLOR_0`, node translations and decal extras is
deferred to WP-10; this milestone covers deterministic state and evaluator
acceptance only.

- **Source refs:** `sculta-core/src/primitives.rs` (`make_icosphere`, `MAX_ICOSPHERE_SUBDIV`, thread ring rules, `validate_torus_radii`), `scene.rs` (`add_icosphere`, `tangents`, `vcolor`, `pivot`, group/inst helpers), `docs/reference/language-and-formats.md:53–86,130–140`, `sculta-lang/tests/{icosphere,group_pivot,export_pivot_smooth,revolve_ring_profile,thread_resolution}.rs`.
- **C# target:** `Sculta.Kernel.Primitives` (`icosphere`, `sheet`, segs/rings validation), `Sculta.Kernel.Operations` (`tangents`, `vcolor`/`bake_color`, `decal_anchor`, `pivot`, `between(a,b)`/`seam` selectors), `Sculta.Language.SpecCatalog` topics incl. `normals` alias, `load_scene(frames=)`, `load_solid`.
- **Tests:** icosphere face counts 20·4ⁿ (n=0..5) + invalid levels rejected; `loft exact`; `sphere`/`torus`/`revolve`/`pipe` segment bounds; pivot/group frame golden exports.
- **Acceptance:** all new ops documented in `spec` output and accepted by the evaluator; no op accepted that the GBNF forbids.
- **Depends on:** WP-07.

## WP-09 — Analytic surfaces and analytic STEP B-Rep export **[N] · P2 · M4 · ✅ COMPLETE**

- **Source refs:** `sculta-core/src/{analytic.rs,step_brep.rs,export.rs}`, `docs/reference/language-and-formats.md:166–180`, `sculta-core/tests/step_analytic_brep.rs`, `bench/verify_occt_step.py`.
- **C# target:** `Sculta.Primitives.Analytic.AnalyticSurface/SurfaceRef` (signed distance, normals, projection, transforms), face tagging through primitives/booleans (WP-03), `Sculta.IO.Exporters.AnalyticStepExporter` with exact LINE/CIRCLE/ELLIPSE/C¹ B_SPLINE_CURVE edges, watertight planar-facet fallback (existing `StepExporter` retained for fallback and renamed brand strings).
- **Tests:** analytic vs OCCT-style golden STEP entity counts; round-trip volume/bbox; fallback on deformed/imported mesh; multi-solid `--scene`.
- **Acceptance:** STEP declares unit; no untagged mesh exported as analytic; exact curves for tagged cylinder/cone/sphere/torus faces.
- **Depends on:** WP-04, WP-03.

## WP-10 — GLB/IO extensions and importer hardening **[N/E] · P2 · M4 · ✅ COMPLETE (core path)**

- **Source refs:** `sculta-core/src/{export.rs,export_opts.rs,import.rs}`, `docs/reference/language-and-formats.md:182–204`, `docs/how-to/transparent-glb-materials.md`, `sculta-core/tests/{glb_dropped_features,vertex_colors,obj_comments,stl_facets}.rs`.
- **C# target:** `Sculta.IO.Exporters`: `GlbTextures` (images/samplers, raw bytes, `KHR_texture_transform`), `TANGENT` (Mikk/Radial), `COLOR_0`, pivot/smoothing `GlbOptions`, decal extras; `Sculta.IO.Importers`: `read_glb_parts`, `load_scene(frames=true)`, discarded-map warnings, weld quantization from AABB, OBJ `\` continuations + inline `#` + bit-pattern welding, STL exact 84+50n validation + robust ASCII + deferred welding; unchanged import budgets (32 MiB/200k faces/4096 instances/16384 nodes).
- **Tests:** format matrix round-trip for every GLB attribute listed upstream; stolen/dropped feature warnings; budget violations rejected.
- **Acceptance:** byte-identical golden GLBs; no reflection; no new NuGet package.
- **Depends on:** WP-07 (new ops), WP-09 (surfaces).

## WP-11 — Rendering: camera frames and transparent previews **[E] · P2 · M4 · ✅ COMPLETE**

- **Source refs:** `sculta-core/src/render/{camera.rs,blend.rs}`, `render.rs` (`render_camera_png_bytes`, `PreviewOptions`), `sculta-cli/src/camera.rs`, `docs/reference/cli.md:48–60`, `tests/native/{camera-frame,perspective-paint,clipped-paint}.tear.ts`.
- **C# target:** `Sculta.Kernel.Rendering.CameraFrame` (eye/target/up/width/height, exactly one of `ortho_height`/`fov_y_degrees`, 1–2048 px, near plane = 0.0001×distance), `SoftwareRenderer` options (transparent RGBA, `labels:false`, quad alternate ISO panels), CLI parser with `Utf8JsonReader`.
- **Tests:** camera golden PNGs, alpha channel correctness, dimension bounds, invalid frame rejected with exit 2.
- **Acceptance:** no reflection-based JSON; PNG encoder stays deterministic.
- **Depends on:** WP-10.

## WP-12 — Application: roots, scene frames, staleness **[N/E] · P2 · M4/M5 · ✅ COMPLETE**

- **Source refs:** `sculta-core/src/fs_roots.rs`, `scene.rs` (`set_fs_import_roots`, group pivots, `with_transaction`, checkpoint helpers, `markRendered`/staleness), `docs/reference/apis.md:14–17`.
- **C# target:** `Sculta.Application.Policies.FsRootsPolicy` (lexical normalise, symlink + `..` resolve, refuse whole request, invalid root exit 2), `ModelingScene` frame/pivot state in snapshots, `SceneSyncStatus.sync:` staleness, `ExecutionPolicy` integration for CLI/MCP/server/WASM.
- **Tests:** root escape via symlink/`..` refused before write; relative path anchored to launch folder/first root; reset/checkpoint restore unit + scalars + frames.
- **Acceptance:** one policy implementation used by all three MCP servers; no TOCTOU write outside roots.
- **Depends on:** WP-00, WP-01.

## WP-13 — CLI delta **[E] · P1/P2 · M5 · ✅ COMPLETE**

- **Source refs:** `sculta-cli/src/{main.rs,camera.rs}`, `bin/sculta.mjs`, `docs/reference/cli.md`, `sculta-cli/tests/` (7 files).
- **C# target:** `Sculta.Cli.{CliArgumentParser,HelpText,CliApplication,CliJsonContext}` — `inspect` subcommand, `--profile`, `--contact-tolerance`, `--report-disjoint`, `--pivot`, `--smooth`, `--camera`, `--` marker, per-subcommand help, comma/repeated `--out`, `SCULTA_BOOLEAN_APPROXIMATE` exit 3 mapping, no-output-on-failure, broken-pipe handling.
- **Tests:** port 7 Rust CLI test files + existing 16 C# CLI tests; exit codes 0/1/2/3; help text golden.
- **Acceptance:** `sculta help <cmd>` for all subcommands; unknown args exit 2.
- **Depends on:** WP-05, WP-06, WP-11, WP-12.

## WP-14 — MCP delta **[V/E] · P1/P2 · M5 · ✅ COMPLETE**

- **Source refs:** `sculta-mcp/src/main.rs` (2008 LOC), `docs/reference/apis.md:5–28`, `AGENTS.md:9,33`, `bin/sculta-mcp.mjs`, `sculta-mcp/tests/root_args.rs`.
- **C# target:** `Sculta.Mcp` — keep exactly 4 tools; add `eval.part`/`eval.view`, auto-lint, `inspect(part/lint/topic:"normals")`, inline PNGs with real dimensions, `paths[]` validation + directory creation, consumed-helper notes, `FsRootsPolicy` wiring, `SCULTA_MCP_LOG`. Re-measure and publish tool-schema tokens.
- **Tests:** port 9-request workflow + new root tests; 4-tool count assertion; token gate.
- **Acceptance:** native/WASM tool parity; ≤1,000 `o200k` tokens measured (stretch <800); no new tool added.
- **Depends on:** WP-05, WP-06, WP-12.

## WP-15 — HTTP server delta **[E] · P1 · M5 · ✅ COMPLETE**

- **Source refs:** `sculta-server/src/main.rs`, `docs/reference/apis.md:82–121`, test `issue_490_http_reports_perturbed_boolean`.
- **C# target:** `Sculta.Server` — `boolean_approximate` JSON field, 422 for binary formats on perturbed booleans, unit conversion for requested `unit`, scale epsilon 1e-9, `100 Continue` handling, `X-Sculta-*` headers, keep 16 MiB/1024-statement/no-fs/queue/15 s limits.
- **Tests:** port endpoint tests + new 422 case; header names; limits unchanged.
- **Acceptance:** no third-party package; AOT publish smoke test.
- **Depends on:** WP-02, WP-12.

## WP-16 — WASM/npm delta **[E/N] · P2 · M5 · ✅ COMPLETE**

- **Source refs:** `sculta-wasm/src/lib.rs`, `lib/{index.mjs,edge.mjs,workerd.mjs,index.d.ts}`, `package.json`, `docs/how-to/embed-wasm-js.md`, `tests/wasm_loader_retry.mjs`.
- **C# target:** `Sculta.Wasm` — rename bridge to `sculta-wasm.mjs/.d.ts`, add `sculta_boolean_nudge_policy_version`, `insert_asset`, `eval_with_unit`, `set_unit`, transparent/`labels` view export, `markRendered`; three conditional entry files if preserving npm parity; trap-recovery cache eviction; `SCULTA_ENABLE_WASM` opt-in.
- **Tests:** 15 JSExport surfaces + new exports, session sandbox, JS hygiene, vector hygiene.
- **Acceptance:** core projects never reference `Sculta.Wasm`; no top-level Node imports in ESM bridges; document managed-WASM size divergence.
- **Depends on:** WP-02, WP-10, WP-11, WP-12.

## WP-17 — Print addon delta **[V/E] · P2 · M6 · ✅ COMPLETE**

- **Source refs:** `sculta-print/src/{lib,main,units,export_3mf,dfm,bvh,mcp}.rs`, `ROADMAP.md:10`, `contribute/sculta-print.md`.
- **C# target:** `Sculta.Addons.Print` — `mesh_unit` on loaded geometry, `export_format_output_unit(ext)` (glb/gltf→m, others→mm), `--detail summary|compact|full`, `--include-faces`, generic JSON reports + `CompactDfmReport`/`SummaryDfmReport`, `output_unit` in JSON, `--mcp [--root DIR]`; verify 18/9/6/9 catalogs and 9 DFM checks unchanged.
- **Tests:** port unit/detail cases; 400-token MCP schema gate; existing 48 tests green.
- **Acceptance:** zero core bytes/tokens added; exit codes 0/2/1 preserved.
- **Depends on:** WP-12, WP-14.

## WP-18 — `Sculta.Cad` core modules **[N] · P3 · M6 · ✅ COMPLETE**

- **Source refs:** `sculta-cad/src/{lib,step_import,nurbs,cnc_dfm,fits,params,spatial}.rs`, `crates/sculta-cad/README.md`, `tests/cad_pipeline.rs`, 2 `.tear.ts` files.
- **C# target:** new `src/Sculta.Cad/` (Layer 5 opt-in, assembly/binary `sculta-cad`, version 0.1.0) with namespaces:
  - `Sculta.Cad.StepImport`: ISO 10303-21 AP203/214/242 parser, `StepColor`, `StepAssemblyNode`, `StepSolidSummary`, `StepDocumentSummary`, `inspect_step_bytes`, `import_step_bytes` preserving `AnalyticSurface` tags.
  - `Sculta.Cad.Nurbs`: Cox-de Boor A2.3 basis + partials, Coons/clamped-uniform constructors, quad/triangle tessellation.
  - `Sculta.Cad.CncDfm`: 6 checks × 3 machines × 4 materials.
  - `Sculta.Cad.Fits`: ISO 286-1/2 IT5..IT11, 1..500 mm, M2..M12 fasteners.
  - `Sculta.Cad.Params`: schema extraction from `# [min..max, step=s] unit: Label`, bounded override eval, drift diffs.
  - `Sculta.Cad.SpatialProbe`: point probing + named anchors (`on_surface`/`drifted`/`detached`).
  - `Sculta.Cad.CadInputLoader` with `.sculta/.step/.stp/.glb/.obj/.stl` + inline scripts + root-bound variants; `CadJsonContext`.
- **Tests:** `Sculta.Cad.Tests` port of `cad_pipeline.rs` + STEP golden files; firewall assertions that no core project references `Sculta.Cad`.
- **Acceptance:** strict import exits 3/writes nothing when tessellation fails or solid not watertight; `--no-strict` warns; no new NuGet packages.
- **Depends on:** WP-09 (analytic tags), WP-12 (roots), WP-07 (params eval).

## WP-19 — `Sculta.Cad` CLI + MCP **[N] · P3 · M6 · ✅ COMPLETE**

- **Source refs:** `sculta-cad/src/{main,mcp}.rs`, README CLI examples (§Build & Run).
- **C# target:** `sculta-cad` exe with `inspect-step`, `import-step`, `cnc-check`, `fit`, `hardware`, `params`, `probe`, `--mcp`; opt-in stdio MCP with 6 tools `cad_inspect_step`, `cad_import_step`, `cad_cnc_check`, `cad_iso_fit`, `cad_params`, `cad_probe`; `--root`/`SCULTA_MCP_ROOT` reuse; invalid root exit 2.
- **Tests:** CLI golden outputs, MCP JSON-RPC workflow, root escape rejection, 6-tool count.
- **Acceptance:** addon excluded from default core build/publish; no token cost to base MCP.
- **Depends on:** WP-18, WP-14.

## WP-20 — Docs, agent kit and distribution **[N] · P3 · M7 · ✅ COMPLETE**

- **Source refs:** `sculta-0.4.7/{README.md,SKILL.md,llms.txt,AGENTS.md,ROADMAP.md}`, `docs/{README,agent-setup,transparent-glb-materials,reference/*,tutorials/*}`, `examples/{goal-planner,rigid-stack}`, `scripts/install.sh`, `install.ps1`. Upstream `.github/workflows/` is read only as documentation of its release process — no workflow is copied into an active form.
- **C# target:** repository `README.md` (Sculta.Net 0.4.7), `AGENTS.md`, `SKILL.md`, `llms.txt` (C# surface only), `docs/` set (ARCHITECTURE, ROADMAP, DECISIONS + ADR-027…031, USER-MANUAL), migrated examples, Dockerfile (`sculta-server`/`sculta`, `SCULTA_BIND`), local verification script/commands (build + test + parity + AOT publish smoke) for all 5 executables, checksum manifest for published archives. Optional `.github/` content is **future reference only** (e.g. a `README.md` containing example YAML in a fenced block); no active workflow file is created, run or relied upon.
- **Tests:** docs examples compile/run against the C# CLI via local commands; clean-checkout local build/test/parity green.
- **Acceptance:** every claim in docs measured against C# implementation (never copy Rust benchmark numbers unverified); license GPL-3.0-or-later; **no CI/CD dependency**.
- **Depends on:** WP-00…WP-19.

---

## Cross-cutting rules for every WP

1. Update `Sculta.Architecture.Tests` **in the same commit** as any new public type or project reference.
2. Add golden expectations to `Sculta.Parity.Tests` before changing behavior where a golden exists.
3. No new NuGet package without an owner decision (doc 08) — implement helpers in-repo.
4. Keep generated JSON contexts in sync with every new DTO crossing CLI/MCP/HTTP/WASM boundaries.
5. Run `dotnet build Sculta.slnx -c Release`, `dotnet test --solution Sculta.slnx -c Release`, and the parity runner before marking a WP complete.
