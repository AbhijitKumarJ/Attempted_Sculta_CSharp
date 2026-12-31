# 03 — Target architecture: `Sculta.Net`

## 1. Design thesis

**Keep the architecture; change the name; extend along existing seams.** The
`forma_cs` solution already solves the hard organizational problems: strict
acyclic layers, immutable geometry, O(1) copy-on-write transactions, AOT-safe
JSON, and mechanical firewall enforcement. Every target feature maps onto an
existing seam or onto one new, isolated opt-in assembly.

The upstream target is an **8-crate** workspace (the architecture doc still
says "six"; `Cargo.toml` is authoritative): four `default-members`
(`sculta-core`, `sculta-lang`, `sculta-cli`, `sculta-mcp`) and four opt-in
(`sculta-server`, `sculta-wasm`, `sculta-print`, `sculta-cad`). The C# solution
mirrors this with core projects plus opt-in Layer 5 projects excluded from all
core references.

## 2. Solution layout

```text
Sculta.slnx                       (rename of Forma.slnx)
Directory.Build.props             Version 0.4.7, net10.0, LangVersion 14
Directory.Build.targets           test-only analyzer relaxations
Directory.Packages.props          BenchmarkDotNet 0.14.0, xunit.v3 4.0.3 — no new packages
global.json                       SDK 10.0.115, MTP test runner
.editorconfig / .gitignore
Dockerfile                        sculta-server + sculta, SCULTA_BIND
.github/                          OPTIONAL future reference only — no active
                                  workflows, never run or used as a verification gate
AGENTS.md · README.md · SKILL.md · llms.txt
Ideation/                         carried forward, renamed briefs + delta briefs
grammar/sculta_pipe.gbnf          embedded in Sculta.Language
src/
  Sculta.Primitives/              Layer 1 — BCL only
  Sculta.Kernel/                  Layer 2A — geometry kernel
  Sculta.IO/                      Layer 2B — boundary codecs
  Sculta.Application/             Layer 3 — transactional orchestration
  Sculta.Language/                Layer 4 — Sculta-Pipe / Sculta-DSL / GBNF / specs
  Sculta.Cli/                     Layer 5 — `sculta` (AOT)
  Sculta.Mcp/                     Layer 5 — `sculta-mcp` (AOT)
  Sculta.Server/                  Layer 5 — `sculta-server` (Web SDK, AOT)
  Sculta.Wasm/                    Layer 5 opt-in — `sculta-wasm` / npm sculta-3d
  Sculta.Addons.Print/            Layer 5 opt-in — `sculta-print`
  Sculta.Cad/                     [NEW] Layer 5 opt-in — `sculta-cad`
tests/
  Sculta.Architecture.Tests       (firewalls, public-surface whitelist)
  Sculta.Primitives.Tests
  Sculta.Kernel.Tests
  Sculta.IO.Tests
  Sculta.Application.Tests
  Sculta.Language.Tests
  Sculta.Cli.Tests
  Sculta.Mcp.Tests
  Sculta.Server.Tests
  Sculta.Wasm.Tests
  Sculta.Fuzz.Tests
  Sculta.Addons.Print.Tests
  Sculta.Cad.Tests                [NEW]
  Sculta.Parity.Tests             [NEW] golden corpus / optional Rust differential
benchmarks/
  Sculta.Benchmarks               (parity runner, 50 ms gate, CSG + 100-scene suites)
```

Total: **26 projects** — 11 src projects (9 core + 2 opt-in addons), 14 test
projects (12 renamed + `Sculta.Cad.Tests` + `Sculta.Parity.Tests`), 1 benchmark.
M0 itself only renames the existing 23 projects; the 3 new projects land with
their work packages.

## 3. Layered dependency graph

```text
                 Layer 5 — opt-in / delivery (no core project may reference these)
   Sculta.Cli · Sculta.Mcp · Sculta.Server · Sculta.Wasm
   Sculta.Addons.Print · Sculta.Cad
                    │  (only Primitives, Application, Language; addons + Kernel/IO)
                    ▼
                 Layer 4 — Sculta.Language
   Dialect · DialectParser · SpecCatalog · ScriptEvaluator
   Pipe: lexer/parser/AST/evaluator/ArgBinder (internal) · Compact evaluator
                    │
                    ▼
                 Layer 3 — Sculta.Application
   ModelingScene · SceneTransaction/Snapshot · CachedPart · SceneInstance
   ExecutionPolicy · FsRootsPolicy [NEW] · BooleanApproximationPolicy [NEW]
   Observation/Formatter · ApplicationJsonContext · KernelServices
              │                          │
              ▼                          ▼
      Layer 2A — Sculta.Kernel     Layer 2B — Sculta.IO
   Primitives · Selectors          Exporters: GLB · Analytic STEP [NEW] · 3MF · STL · OBJ
   Boolean + LocalizedPatch [NEW] Importers: GLB · OBJ · STL · CAD STEP [in addon]
   ExactTriangleSplitter [NEW]    MeshExporter · Blender bridge · PNG/SVG
   Certificates [NEW] · Features [NEW]
   Ops · Curves · Deform · Remesh · Uv · Policies · Rendering(+Camera [NEW])
              └──────────────┬───────────────┘
                             ▼
              Layer 1 — Sculta.Primitives (BCL only)
   Vec3 · Aabb · LengthUnit · ColorSpaces · MaterialDescriptor · PolyMesh
   Face/Uvs · EdgeKey · selectors · MeshInvariants/Lint/Spatial DTOs
   AnalyticSurface/SurfaceRef [NEW] · Texture · Tag · Pivot · TangentMode
   DecalAnchor [NEW] · MeshCertificate [NEW] · PrimitivesJsonContext
```

### 3.1 Firewall rules (extend the existing table)

| Project | May reference | Must never reference |
| --- | --- | --- |
| `Sculta.Primitives` | BCL only | any other `Sculta.*` assembly |
| `Sculta.Kernel` | Primitives | IO, Application, Language, delivery, addons |
| `Sculta.IO` | Primitives, Kernel | Application, Language, delivery, addons |
| `Sculta.Application` | Primitives, Kernel, IO | Language, delivery, addons |
| `Sculta.Language` | Primitives, Kernel, IO, Application | delivery, addons |
| `Sculta.Cli` / `Sculta.Mcp` / `Sculta.Server` / `Sculta.Wasm` | Primitives, Application, Language | Kernel, IO, each other, addons |
| `Sculta.Addons.Print` | Primitives, Kernel, IO, Application, Language | other delivery surfaces, `Sculta.Cad` |
| `Sculta.Cad` [NEW] | Primitives, Kernel, IO, Application, Language | other delivery surfaces, `Sculta.Addons.Print`; **no core project may reference it** |

`Sculta.Architecture.Tests` must assert all rows, keep the ~37-type public
kernel whitelist (renamed, plus newly justified public types), ban
`Dictionary<,>` in public DTOs, and add an explicit assertion that the four
default core projects and the WASM project have **zero** references to
`Sculta.Cad` / `Sculta.Addons.Print`.

## 4. Namespace and facade map

| Namespace | Public facade(s) | New/changed in 0.4.7 |
| --- | --- | --- |
| `Sculta.Primitives.Math` | `Vec3`, `Aabb`, `Axis`, `Transform3D` | — |
| `Sculta.Primitives.Units` | `LengthUnit` | aliases incl. `um`, `ft` (verify parity) |
| `Sculta.Primitives.Materials` | `ColorSpaces`, `MaterialDescriptor` | alpha/transmission/ior/emissive fields |
| `Sculta.Primitives.Analytic` [NEW] | `AnalyticSurface`, `SurfaceRef`, `MeshCertificate`, `Texture`, `Tag`, `Pivot`, `TangentMode`, `DecalAnchor` | from Rust `analytic.rs`, `mesh.rs` |
| `Sculta.Primitives.Topology` | `PolyMesh`, `PolyMeshBuilder`, `Face`, `EdgeKey`, `UvCoord` | fingerprint + certificates + per-corner colors/UVs |
| `Sculta.Primitives.Selectors` / `.Diagnostics` | closed selector hierarchies, `MeshInvariants`, `LintModels`, `SpatialReports` | profile + new lint codes |
| `Sculta.Kernel.Primitives` | `IPrimitiveFactory`, `PrimitiveFactory` | `icosphere`, `sheet`, seg/ring params |
| `Sculta.Kernel.Boolean` | `IBooleanEngine`, `CsgBooleanEngine` | `LocalizedBooleanPatcher`, `ExactTriangleSplitter`, `ConstrainedDelaunay`, `PlanarRegionCompactor` (internal) |
| `Sculta.Kernel.Invariants` | `IInvariantVerifier`, `ICraftsmanshipLinter` | certificate fast path, profiles |
| `Sculta.Kernel.Features` [NEW] | `IMeshFeatureExtractor`, `MeshFeatureExtractor` | planes/bores/bosses/symmetry/wall thickness |
| `Sculta.Kernel.Spatial` | `ISpatialQueryService` | contact tolerance, disjoint reporting |
| `Sculta.Kernel.Operations` | `IMeshOperationService` | `tangents`, `vcolor`, `pivot`, group/inst helpers |
| `Sculta.Kernel.Curves` / `.Deform` / `.Remesh` / `.Uv` | existing facades | `loft exact`, `load_solid` support |
| `Sculta.Kernel.Rendering` | `ISoftwareRenderer`, `SoftwareRenderer`, `RenderView` | `CameraFrame`, transparent PNG + labels |
| `Sculta.IO.Exporters` | `GlbExporter`, `AnalyticStepExporter` [NEW], `ThreeMfExporter`, `StlExporter`, `ObjExporter`, `MeshExporter` | textures, `COLOR_0`, `TANGENT`, extras, pivots |
| `Sculta.IO.Importers` | `GlbImporter`, `ObjImporter`, `StlImporter`, `MeshImporter` | frames, part splitting, exact welding, budgets |
| `Sculta.Application.*` | `ModelingScene`, `SceneSnapshot`, `ExecutionPolicy`, `FsRootsPolicy` [NEW], `Observation` | unit in snapshots, group pivots, `sync:`, boolean flag |
| `Sculta.Language` / `.Pipe` / `.Compact` | `Dialect`, `DialectParser`, `SpecCatalog`, `ScriptEvaluator` | GBNF 0.4.7, maths, topics, typed errors |
| `Sculta.Cli` / `.Mcp` / `.Server` / `.Wasm` | `CliExitCode`, `WasmSessionRuntime` | new flags/tools/exports |
| `Sculta.Addons.Print` | `PrintProfiles`, `DfmAuditor`, `PrintExporter`, `PrintCliRunner`, `PrintMcpServer` | detail levels, units, roots |
| `Sculta.Cad` [NEW] | `CadInputLoader`, `StepImporter`, `NurbsSurface`, `CncAuditor`, `IsoFitCalculator`, `ParamSchemaExtractor`, `SurfaceProbe` | all of `sculta-cad` |

Algorithm workers stay `internal` / `file`-scoped, exactly as today: BVH nodes,
triangle predicates, CDT scratch, certificate caches, STEP entity tables, DFM
catalogs, ZIP writer, PNG chunk writer.

## 5. Data flow (unchanged shape, extended gates)

```text
Sculta-Pipe / Sculta-DSL text
   → DialectParser (GBNF-aligned lexer/parser, Sculta.Language)
   → ModelingScene.BeginTransaction(): O(1) snapshot (Arc-like immutable refs + unit)
   → ScriptEvaluator: pipe/compact evaluator, primitives + ops + queries
       ├─ Boolean: LocalizedPatch → exact CDT split → compact faces → fallback whole-mesh
       ├─ Features: lazy cached extraction for inspect()/facts()
       └─ Tagged faces: AnalyticSurface + semantic tags carried through ops
   → MeshInvariantsVerifier (certificate fast path when valid)
   → BooleanApproximationPolicy: strict reject + auto-rollback (exit 3 / HTTP 422)
   → Commit: Observation (delta-first, sync: staleness) or rollback
   → Export boundary (unit-aware):
       GLB (Y-up, metres, PBR textures, COLOR_0/TANGENT, decals, boolean flag)
       Analytic B-Rep STEP (conics + B-splines, planar fallback), 3MF, STL, OBJ
       PNG (quad/7 views, camera frames, transparent RGBA), SVG blueprint, .blend
   → Delivery surfaces: CLI / MCP / HTTP / WASM / print / CAD — same core result
```

## 6. Cross-cutting mechanisms

### 6.1 Boolean approximation policy [NEW]

One policy object in `Sculta.Application` owns `SCULTA_BOOLEAN_APPROXIMATE`:
kernel reports `ToolNudge`; scene marks session as perturbed and refuses strict
commits; CLI maps to exit 3; HTTP maps binary formats to 422 and JSON to a
warning field; GLB exporter writes `asset.extras.boolean_approximate`; MCP/WASM
propagate the flag in `Observation`. This mirrors Rust's nudge-policy v2
(`sculta_boolean_nudge_policy_version() -> 2`).

### 6.2 Filesystem roots [NEW]

`Sculta.Application.Policies.FsRootsPolicy` is the single implementation of
`--root` / `SCULTA_MCP_ROOT`, with lexical normalisation + symlink resolution +
`..` collapse, applied uniformly by `Sculta.Mcp`, `Sculta.Addons.Print` and
`Sculta.Cad`. Invalid/blank roots are a usage error (exit 2). No filesystem
access outside roots may occur before a request is rejected as a whole.

### 6.3 Units and analytic boundaries

Core remains unitless `double` in a right-handed Z-up frame; unit lives in
`SceneSnapshot`. `.3mf`/`.step` declare it; GLB scales to metres and converts
to Y-up; STL/OBJ emit raw coordinates. `AnalyticSurface` is tagged on faces at
primitive/boolean creation and preserved by transforms, so the analytic STEP
exporter and the CAD probe can read exact geometry without re-fitting.

### 6.4 Opt-in isolation

`Sculta.Cad` and `Sculta.Addons.Print` are Layer 5 consumers. Their projects
are excluded from core project references and from default AOT publish. No
core public type may mention their types. MCP token budgets and native binary
size are measured with addons excluded.

### 6.5 Determinism & AOT

Keep all current rules: invariant culture, ordered collections only, no
`object.GetHashCode()` ordering, no reflection, source-generated JSON contexts
(`PrimitivesJsonContext`, `ApplicationJsonContext`, `CliJsonContext`,
`ServerJsonContext`, `WasmJsonContext`, new `CadJsonContext`). `CameraFrame`
parsing uses `Utf8JsonReader`, not reflection.

## 7. Intentional divergences to document

- .NET browser-WASM cannot match the ~0.8 MB zero-import Rust WASM module;
  treat `Sculta.Wasm` as an opt-in managed surface and record the difference in
  ADRs rather than claiming byte-size parity.
- No LSP, no notebook execution API, no `sculta-ue`/`sculta-retopo` (roadmap
  only upstream), no general source pretty-printer — all out of scope.
- MCP token counts in upstream docs conflict (721–1,000); publish the measured
  C# value and use a ≤1,000 gate with <800 as stretch goal (see doc 08).
