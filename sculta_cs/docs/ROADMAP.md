# Roadmap

The original 0.4.5-level port follows the six-phase plan in `Ideation/1.md` and
the implementation briefs in `Ideation/2.md`–`10.md`. Rebasing onto Sculta 0.4.7
is governed by the migration phases in [`README.md`](README.md) (plan index) and
[`06-MIGRATION-PHASES.md`](06-MIGRATION-PHASES.md). Each phase must leave the full
solution building and all tests green.

## Upgrade to Sculta 0.6.0 (MIT)

| Phase | Scope | Status |
| --- | --- | --- |
| 1 | Version `0.6.0`, `MIT` license, `Pt2`, `PlanarTriangleJoin`, `FastHash`, `BinaryCodecs`, `WindingPlanner`, `EdgeFanSplitter`, `QuadRingCutter`, `BoxGridBuilder`, `SoftInfluence` | ✅ Complete (`fcc53a4`) |
| 2 | `Sketch2D`, `SdfSmoothBoolean`, 6-stage `MeshRepairService`, `Shear` deform, kinematic sweeps | ✅ Complete (`954f5b3`) |
| 3 | `Sculta-Pipe 0.6.0` GBNF, comparisons/logical/ternary/`assert`/nested comprehensions, 2D sketch pipe ops, `smooth_add`/`scut`/`sintersect`, `repair()`, `patterns`/`stdlib`/`limits` topics | ✅ Complete (`c0c5990`) |
| 4 | Pure-C# universal 20-format converter (`UniversalConverter`, VOX, PLY, OFF, USDA/USDZ, WRL, DAE, AMF, X3D, 3MF importer, glTF JSON, DXF/SVG 2D extrusion, PNG/SVG/STEP), `RenderMode` | ✅ Complete (`8aba259`) |
| 5 | `SceneConverter` facade, `LintProfile.Visual`, CLI `convert`/`ledger`/`doctor`/`--mode`, MCP `prompts/*`/`resources/*`/`inline`/`mode`, WASM `LintWithProfile`/`ExportPartMode`/`ExportSceneMode` | ✅ Complete (`94b72bc`) |
| 6 | `Sculta.Addons.Print` `FitCalibration` & `MetrologyGate`; `Sculta.Cad` `AssemblyJoints`, `Workplanes`, `SketchConstraintSolver`, `TrimmedSolid` | ✅ Complete (`4fbe943`) |
| 7 | Opt-in NativeAOT `Sculta.Sheet` & `Sculta.Fem`, bidirectional firewalls, docs, 30 projects / 514/514 tests, `flange_bore_gate` `1.980 ms` | ✅ Complete (`0324654`) |

Native C11 `fastlibjpeg` was intentionally skipped to keep pure managed PNG across NativeAOT and `browser-wasm`.

## Earlier Migration to Sculta 0.4.7

| Phase | Scope | Status |
| --- | --- | --- |
| M0 | Atomic rename: solution, projects, namespaces, binaries, version, grammar, env vars, headers, artifact strings, docs, fixtures | ✅ Complete (314 tests green, 0 warnings) |
| M1 | Parity harness, golden corpus, 50 ms gate, optional Rust differential | ✅ Complete (30 parity tests; 344 total) |
| M2 | Boolean approximation policy, exact CDT split, `SplitTouchingSolids`, certificates, lint profiles | ✅ Complete (8/8 upstream CSG scripts pass `--strict`; 7/8 zero nudges; `LocalPatch` perf opt optional) |
| M3 | Feature extraction, 0.4.7 grammar/expression maths, new primitives/ops | ✅ Complete (WP-06/07/08 landed) |
| M4 | Analytic B-Rep STEP, GLB extensions, importer hardening, camera, roots | ✅ Complete (WP-09/10/11/12 landed; `GlbTextures` & `StepExporter` default switch optional) |
| M5 | CLI, MCP, HTTP and WASM delivery deltas | ✅ Complete (WP-13/14/15/16 landed) |
| M6 | Print addon delta and opt-in `Sculta.Cad` | ✅ Complete (WP-17/18/19 landed; `AnalyticStepExporter` twin-edge fix) |
| M7 | Docs, agent kit, distribution, local verification commands | ✅ Complete (WP-20 landed; 457/457 tests, 0 warnings, gate `2.002 ms`) |

## Phase 1 — Foundation and guardrails ✅

Deliverables:

- [x] `Sculta.slnx`, `global.json`, `Directory.Build.props`,
      `Directory.Packages.props`, `.editorconfig`, `.gitignore`
- [x] `Sculta.Primitives` with zero internal/third-party dependencies
  - [x] `Axis`, `Vec3`, `Aabb`, `Transform3D`
  - [x] `LengthUnit` conversions and parsing
  - [x] `ColorRgb`, `ColorRgba`, IEC 61966-2-1 sRGB/linear conversion
  - [x] `MaterialDescriptor` invariants
  - [x] `LineageId`, `EdgeKey`, `InlineBuffer8<T>`, `Face`
  - [x] Immutable `PolyMesh` + controlled `PolyMeshBuilder`
  - [x] `FaceSelector` / `EdgeSelector` closed hierarchies
  - [x] `MeshInvariants`, lint and spatial report DTOs
  - [x] Source-generated `PrimitivesJsonContext`
- [x] `Sculta.Primitives.Tests` contract suite
- [x] `Sculta.Architecture.Tests` layer firewalls

Exit criteria: `dotnet test --solution Sculta.slnx -c Release` is green and
`Sculta.Primitives` references no `Sculta.*` assembly.

## Phase 2A — Kernel primitives and selectors ✅

- [x] `Sculta.Kernel` project and firewall tests
- [x] Watertight `box`, `cylinder`, `cone`, `sphere`, `torus`
- [x] `revolve`, `loft` builders
- [x] Internal deterministic half-edge adjacency
- [x] `SelectorResolver` with semantic face/edge selectors
- [x] Primitive/selector test coverage

Exit criteria: every generated solid passes the strict invariant gate and
selector results are stable across runs.

## Phase 2B — Verification and spatial engine ✅

- [x] Single-pass `MeshInvariantsVerifier`
      (divergence volume, bit-packed half-edge sort, path-halving DSU,
      CSR pinch-vertex detection)
- [x] `CraftsmanshipLinter` Layer A checks
- [x] `TriangleBvh`, triangle predicates, clearance, `section_z`
- [x] Assembly contact graph (intersecting / flush / near-gap / disjoint)
- [x] Adversarial soundness tests (pinched vertices, open/non-manifold meshes,
      containment, tangential contact, annulus cross-sections)

Exit criteria: `MeshInvariants` matches exact cuboid/torus values, every closed
primitive passes the strict gate, pinch vertices fail watertightness, clearance
is exact for disjoint/tangent/nested solids, and horizontal sections report
deterministic loop counts with net hole area.

## Phase 2C — CSG boolean engine ✅

- [x] Unit-cube normalization and prepared operands
- [x] `A_hit` / `A_far` BVH-localized triangle partitioning
- [x] Guarded plane splitting with `InlineBuffer8<Vec3>`
- [x] Generalized winding classification and coplanar tie-breaking
- [x] Deterministic repair pipeline (weld, cancel, T-junction, cap, materials,
      freeze; ordered collections only)
- [x] Link-condition collapse and perturbation retry
- [x] Union / intersection / difference test matrix

Exit criteria: coplanar cube union is watertight with exact volume 12; the
canonical five-hole flange passes the strict gate with `genus == 5`, section
`loops == 6`, and the brief's volume/area bands; primitives, selector guards,
clearance, and lint assembly cases stay green.

## Phase 3A — Mechanical primitives and modifiers ✅

- [x] Pipe, thread, involute gear, tube, arc tube, text3d
- [x] Extrude, inset, Z-rim-preserving bevel
- [x] Catmull-Clark subdivision, shell, solidify
- [x] Mirror, linear/radial pattern, align, place-on
- [x] Operation regression suite

Exit criteria: every mechanical primitive passes the strict gate (pipes and
bored gears report `genus == 1`); meshing spur gears keep positive clearance at
the canonical center distance; chained `top_rim` + `bottom_rim` bevels match
`outer_rim` to six decimals; vertical bevel after a hole cut matches
bevel-then-cut (volume delta `< 1e-3`, section `loops == 2`); extrude, inset,
Catmull-Clark, shell, solidify, mirror, patterns, align, and place-on stay
watertight and deterministic across repeated runs.

## Phase 3 — Advanced geometry and rendering ✅

Part 3B-1 complete:

- [x] Bézier/NURBS curves, hole-bridged extrude, parallel-transport sweep
- [x] Bend, twist, taper, curve warp, lattice FFD
- [x] Surface-nets remesh and direct plane bisector

Part 3B-2 complete:

- [x] LSCM UV unwrap and QEM decimation
- [x] Integer-only `int4` policy tables

Part 3C complete:

- [x] Software rasterizer, studio shading, SSAO-lite silhouettes
- [x] Deterministic RGB24 PNG encoder
- [x] 1200x900 SVG blueprint drafter with dimensions and title block

Exit criteria for 3B-1: Bézier and clamped rational NURBS endpoints are exact;
two-hole extrusion reports `genus == 2`, volume `10.8`, and three section
loops; plain and tapered/twisted sweeps stay watertight; bend, twist, taper,
curve warp, and lattice FFD preserve strict-gate watertightness; voxel remesh
stays closed and keeps the AABB center across scales and translations; axis,
oblique, and hollow-pipe bisects are watertight with shared cap vertices.

Exit criteria for 3B-2: box, sphere, and five-hole flange unwraps report at
least one chart, zero inverted triangles, utilization in `[0.05, 1]`, and
every corner UV inside `[0, 1]²`; a 70-box pattern produces at least 420
charts and a NaN margin terminates with a finite atlas; sphere QEM decimation
passes the strict gate at under 60% of the original triangle count while a
four-triangle tetrahedron component survives with its topology intact; the
static `int4` policies select the exact `Standalone`, `DataInstance`,
`GpuInstance`, and `GpuInstanceSpatialCells` regimes under their guards, and
the split pre-ranker scores a high-gain narrow-neck cut above a negative-gain
cut.

Exit criteria for 3C: all seven render views emit valid RGB24 PNGs with the
exact requested dimensions and byte-identical output across concurrent threads;
the SVG blueprint parses as strict XML at 1200x900, honors millimeter and meter
unit labels, escapes titles, and reports combined scene bounds, volume,
topology, and watertightness.

## Phase 4 — I/O and transactional application layer ✅

Part 4A complete:

- [x] Binary glTF 2.0 `.glb` with unit scaling, sRGB↔linear PBR, and
      `EXT_mesh_gpu_instancing`
- [x] Faceted AP214 `.step`, deterministic `.3mf`, `.stl`, `.obj`
- [x] `SceneExportNode` / `GlbSceneOptions` and optional `IBlenderBridge`
- [x] Deduplicated prototype clustering routed through `ScenePackPolicy`

Part 4B complete:

- [x] GLB, OBJ, and STL importers with 32 MiB / 200,000-face guards
- [x] Scale-adaptive vertex welding, degenerate filtering, outward winding repair
- [x] Per-corner UV import and GLB node/instancing expansion
- [x] `MeshImporter` format dispatch and `MeshImportOptions`

Part 4C complete:

- [x] `ModelingScene`, `SceneSnapshot`, `SceneTransaction`, `CachedPart`
- [x] ACID savepoints, checkpoints, undo stack, and monotonic revisions
- [x] Revision staleness tracking and ~100-token observations
- [x] `ExecutionPolicy` sandbox, path confinement, face caps
- [x] Layer 2B / Layer 3 dependency-firewall assertions

Exit criteria: GLB round-trips geometry, units, and PBR materials
byte-identically; deduplicated GPU-instanced scenes expand to 16 watertight
solids; STEP is unit-aware and 3MF is deterministic; importers reject
oversized/cyclic/malformed inputs; CoW snapshots share `CachedPart`
references; aborted transactions rewind revision, checkpoints, undo, and
notes; committed rollbacks advance revision and mark prior renders stale; and
multi-part observations compress unchanged healthy parts.

## Phase 5 — Language and delivery surfaces ✅

Part 5A complete:

- [x] Embedded `sculta_pipe.gbnf` and core/topic spec catalogs
- [x] Sculta-Pipe lexer/AST/parser and `PipeEvaluator` (pipes, kwargs, `def`,
      comprehensions, persistent scalars, `_` locals, `group`/`inst`,
      error-scent diagnostics)
- [x] Sculta-DSL positional parser/evaluator
- [x] `Sculta.Language.Tests` and Layer 4 dependency firewall

Delivery surfaces:

- [x] `Sculta.Cli`: eval, lint, render, draw, spec, version; exit codes 0–3,
      AOT source-generated JSON, multi-part `--scene` notice, strict exit-code
      mapping, and filesystem import guards
- [x] `Sculta.Mcp`: four tools (`eval`, `inspect`, `tx`, `export`), <800-token
      schema, fused `out[]`/batched `paths[]` export, inline base64 PNG blocks,
      JSON-RPC 2.0 framing, JSONL journaling, and layered error scent
- [x] `Sculta.Server`: ASP.NET Core 10 NativeAOT minimal API (`/health`, `/spec`,
      `/v1/eval`, `/v1/process`), 16 MiB body cap, 64-header / 16 KiB header
      caps, 15-second timeouts, `X-Sculta-*` telemetry headers, inline base64
      assets, filesystem imports disabled, bounded worker concurrency with
      `503` backpressure, and a multi-stage chiseled `Dockerfile`
- [x] Opt-in `Sculta.Wasm`: standard `net10.0` library by default and
      `net10.0-browser` when published with `-p:ScultaEnableWasm=true`;
      sandboxed session registry (`AllowFsImport = false`, restored after
      `tx("reset")`), full sculta-3d API parity (`eval`, `inspect`, `inspectPart`,
      `syncStatus`, `lint`, `invariants`, `tx`, `export*`, `spec`, `specTopic`),
      zero-reflection `WasmJsonContext`, `[JSExport]` bridge, pure
      Web-standard `sculta-wasm.mjs` with `WebAssembly.RuntimeError` trap
      eviction, and TypeScript declarations

Exit criteria for 5B/5C: `sculta` and `sculta-mcp` build NativeAOT-ready with
source-generated serialization only; CLI exit codes are 0 (success), 1
(script/I/O), 2 (usage), and 3 (strict invariant violation); MCP notifications
produce no response, protocol errors use `-32700`/`-32600`/`-32601`/`-32602`,
and all four tools return structured text plus inline PNG blocks; both
delivery assemblies reference only `Sculta.Primitives`, `Sculta.Application`,
`Sculta.Language`, and the BCL; and the full build/test suite remains green.

Exit criteria for 5D/5E: `/health`, `/spec`, `/v1/eval`, and `/v1/process`
answer with source-generated JSON or binary payloads and the five telemetry
headers; oversized bodies return `413`, host filesystem loads return `422`,
saturated workers return `503` with `Retry-After`; WASM sessions are isolated,
export every format, report staleness across rollback, and reject host
filesystem imports before and after reset; both layer firewalls prove
`Sculta.Server`/`Sculta.Wasm` never reference Kernel, IO, CLI, or MCP; and the
full build/test suite remains green.

Exit criteria for 5A: both dialects parse and evaluate against
`ModelingScene` transactionally; every supported primitive and modifier
produces strict-gate watertight geometry; invalid names, kwargs, and arity
fail with deterministic one-line errors; the GBNF embedded resource mirrors
the evaluator operation set; `Sculta.Language` exposes only `Dialect`,
`DialectParser`, `SpecCatalog`, and `ScriptEvaluator` while internal parsers
and evaluators stay hidden; full build/test remains green.

## Phase 6 — Hardening and addons

### 6A — Fuzzing and performance verification ✅

- [x] Deterministic 10,000+ op curved-tool fuzzer with honest denominators,
      strict transactional rollback, and seeded extreme-argument soak chains
- [x] Six-hazard adversarial soundness suite (remesh, plane bisect, simple
      deform, lattice FFD, NURBS evaluation, advanced sweep)
- [x] Involute-gear meshing/clearance fuzz, Sculta-Pipe and Sculta-DSL parser
      fuzz, and cross-thread byte-identical GLB/PNG determinism
- [x] `Sculta.Benchmarks`: BenchmarkDotNet kernel/session allocation suites,
      median-microsecond `perf_bench` parity runner, and stateful 10-part
      industrial assembly benchmark
- [x] `< 50 ms` Release latency gate on the canonical single-bore flange

Exit criteria: the 10,000-op fuzz episode completes with zero crashes and zero
non-finite vertices; every mutating op that survives strict mode leaves
watertight, manifold, positive-volume geometry; parser fuzz produces only
clean structured errors; all cross-thread exports are byte-identical; and the
canonical gate case evaluates, verifies strictly, and exports GLB under 50 ms
in Release. The eight-model parity suite (including the full five-hole flange)
reports its total score separately, and a debug build uses the documented
250 ms multiplier.

### 6B — Print addon core ✅

- [x] Opt-in `Sculta.Addons.Print` project with 18 printers, 9 materials, and
      6 M2–M5 heat-set insert profiles
- [x] `PrintUnitBridge` auto/explicit meter-to-millimeter scaling with
      NaN/overflow guards
- [x] Unified `.sculta` / `.glb` / `.stl` / `.obj` input loader with sorted,
      deduplicated millimeter parts
- [x] Deterministic triangle AABB `TriBvh` (Möller–Trumbore raycast and
      Ericson closest-point queries)
- [x] Nine-check `DfmAuditor` (watertight gate, build volume/exclusions, wall
      thickness, overhangs, bridges/ceilings, floating islands, bed adhesion
      and tipping stability, assembly clearance, cavities/AMS compatibility)
- [x] `AutoOrientationSolver` with canonical, planar-cluster, and convex-hull
      resting directions plus rigid assembly-wide transforms
- [x] `Sculta.Addons.Print.Tests` and opt-in dependency-firewall assertions

Exit criteria: a mechanical part loads, audits, orients, and re-audits with
deterministic results; the addon references only Primitives, Kernel, IO,
Application, and Language; and no core assembly references the addon.

### 6C — Print addon delivery ✅

- [x] 5-slot 4-view DFM heatmap PNG renderer
- [x] Multi-color `.3mf` writer with Bambu/Orca/Prusa metadata and thumbnail
- [x] Millimeter AP214 `.step` output
- [x] `sculta-print` CLI and opt-in four-tool `--mcp` server
- [x] Deterministic pure-C# RFC-1951 Deflate ZIP writer with no external
      compression dependency
- [x] `.stl`, `.obj`, and unit-aware `.glb` export through `Sculta.IO`
- [x] Inline base64 heatmap PNG blocks and strict JSON-RPC 2.0 error handling
- [x] `Sculta.Addons.Print.Tests` delivery suite and final zero-bloat firewall
      assertions

Exit criteria: the canonical bracket passes all nine DFM checks, renders a
byte-identical 4-view heatmap, and exports deterministic multi-color `.3mf`
plus millimeter `.step` (with `.stl`/`.obj`/`.glb` available by extension);
the standalone `sculta-print` CLI returns `0` for success, `2` for DFM failure,
and `1` for input/usage errors; the opt-in four-tool stdio MCP server passes a
conservative `<= 400`-token schema gate, returns inline base64 PNG blocks, and
reports protocol/tool errors without throwing; and the addon still introduces
zero third-party package or project-reference edges into the core.
