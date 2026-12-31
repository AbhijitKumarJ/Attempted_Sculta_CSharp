# Architecture

## 1. Layering

The solution mirrors Sculta's Rust crate firewalls with `.csproj` references and
automated tests. Edges point downward only.

```text
Layer 5  Delivery surfaces & opt-in addons
         Sculta.Cli · Sculta.Mcp · Sculta.Server · Sculta.Wasm
         Sculta.Addons.Print · Sculta.Cad · Sculta.Sheet · Sculta.Fem
                                   │
Layer 4  Language front end
         Sculta.Language (Sculta-Pipe · Sculta-DSL · GBNF · topic specs)
                                   │
Layer 3  Application & transactional state
         Sculta.Application (ModelingScene · CoW snapshots · policy · observations)
                             │                    │
Layer 2A Geometry kernel     │      Layer 2B Boundary codecs
         Sculta.Kernel        │      Sculta.IO
         (CSG · ops · curves ·│       (GLB · STEP · 3MF · STL · OBJ)
          deform · UV · remesh│
          rendering)          │
                             ▼                    ▼
Layer 1  Domain primitives & contracts
         Sculta.Primitives (Vec3 · Aabb · LengthUnit · PolyMesh · selectors)
```

| Project | May reference | Must never reference |
| --- | --- | --- |
| `Sculta.Primitives` | BCL only | any other `Sculta.*` assembly |
| `Sculta.Kernel` | `Sculta.Primitives` | `Sculta.IO`, `Sculta.Application`, delivery surfaces |
| `Sculta.IO` | `Sculta.Primitives`, `Sculta.Kernel` | `Sculta.Application`, delivery surfaces |
| `Sculta.Application` | `Sculta.Primitives`, `Sculta.Kernel`, `Sculta.IO` | `Sculta.Language`, delivery surfaces |
| `Sculta.Language` | `Sculta.Primitives`, `Sculta.Kernel`, `Sculta.IO`, `Sculta.Application` | delivery surfaces |
| `Sculta.Cli` | `Sculta.Primitives`, `Sculta.Application`, `Sculta.Language` | `Sculta.Kernel`, `Sculta.IO`, `Sculta.Server`, `Sculta.Wasm`, addons |
| `Sculta.Mcp` | `Sculta.Primitives`, `Sculta.Application`, `Sculta.Language` | `Sculta.Kernel`, `Sculta.IO`, `Sculta.Server`, `Sculta.Wasm`, addons |
| `Sculta.Server` | `Sculta.Primitives`, `Sculta.Application`, `Sculta.Language` | `Sculta.Kernel`, `Sculta.IO`, `Sculta.Cli`, `Sculta.Mcp`, `Sculta.Wasm`, addons |
| `Sculta.Wasm` | `Sculta.Primitives`, `Sculta.Application`, `Sculta.Language` | `Sculta.Kernel`, `Sculta.IO`, `Sculta.Cli`, `Sculta.Mcp`, `Sculta.Server`, addons |
| Delivery surfaces | Primitives, Application, Language (+ addon deps) | each other, except shared contracts |
| `Sculta.Addons.Print` | Primitives, Kernel, IO, Application, Language | may never be referenced by a core project |
| `Sculta.Cad` | Primitives, Kernel, IO, Application, Language | may never be referenced by a core project |
| `Sculta.Sheet` | Primitives, Kernel, IO, Application, Language | may never be referenced by a core project |
| `Sculta.Fem` | Primitives, Kernel, IO, Application, Language | may never be referenced by a core project |

`Sculta.Architecture.Tests` fails the build if an edge violates this table.

## 2. Encapsulation

Each kernel subsystem lives in its own namespace behind a narrow, interface-backed
facade. Workers, BVH nodes, scratch buffers, and inference tables are `internal`
or `file`-scoped. Tests receive `InternalsVisibleTo` only for white-box checks.

```text
Sculta.Kernel.Primitives  → PrimitiveFactory (incl. CreateIcosphere)
Sculta.Kernel.Sketch      → Sketch2D (2D profiles, boolean/offset/fillet/chamfer, extrude)
Sculta.Kernel.Repair      → MeshRepairService (6-stage topology repair)
Sculta.Kernel.Selectors   → SelectorResolver (incl. Seam, Between)
Sculta.Kernel.Invariants  → MeshInvariantsVerifier, CraftsmanshipLinter
Sculta.Kernel.Features   → IMeshFeatureExtractor, MeshFeatureExtractor (CAD facts)
Sculta.Kernel.Operations → MeshOperationService; render-metadata ops: Tangents, VColor, AddDecalAnchor, SetPivot
Sculta.Kernel.Spatial     → SpatialQueryService (incl. swing/slide sweeps, connectivity)
Sculta.Kernel.Boolean     → CsgBooleanEngine, SdfSmoothBoolean
Sculta.Kernel.Curves      → CurveService
Sculta.Kernel.Deform      → MeshDeformationService (incl. Shear)
Sculta.Kernel.Remesh      → RemeshService
Sculta.Kernel.Uv          → UvAndDecimationService
Sculta.Kernel.Policies    → ScenePackPolicy, UvPolicy, ScenePackStrategy, ClusterPackFeatures
Sculta.Kernel.Rendering   → SoftwareRenderer (incl. RenderMode)
Sculta.IO.Convert         → UniversalConverter (20-format pure-C# converter incl. VOX/PLY/OFF/USD/DAE/AMF/X3D/WRL/DXF/SVG/glTF)
Sculta.IO.Exporters       → GlbExporter, StepExporter, ThreeMfExporter, StlExporter,
                           ObjExporter, MeshExporter, IBlenderBridge
Sculta.IO.Importers       → GlbImporter, ObjImporter, StlImporter, MeshImporter,
                           MeshImportOptions, ImportLimits
Sculta.Application.Policies → ExecutionPolicy
Sculta.Application.State  → CachedPart, SceneInstance, SceneSnapshot,
                           SceneTransaction, SceneSyncStatus
Sculta.Application.Observations → Observation, ObservationFormatter,
                           ApplicationJsonContext
Sculta.Application.Sessions → ModelingScene, SceneConverter, SceneException
Sculta.Language           → Dialect, DialectParser, SpecCatalog, ScriptEvaluator
Sculta.Language.Pipe      → PipeLexer, PipeParser, PipeAst, PipeValue, ArgBinder,
                           PipeEvaluator (internal)
Sculta.Language.Compact   → CompactEvaluator (internal)
Sculta.Cli                → CliExitCode (public); CliCommand, CliArgumentParser,
                           CliApplication, CliJsonContext, HelpText (internal)
Sculta.Mcp                → McpCliOptions, McpToolSchema, McpProtocolWriter,
                           McpSessionJournal, McpToolDispatcher, McpServerLoop
                           (all internal)
Sculta.Server             → ServerOptions, BoundedWorkScheduler, ServerContracts,
                           ServerJsonContext, ScultaServerApp (all internal)
Sculta.Wasm               → WasmSessionRuntime (public); WasmJsonContext,
                           WasmLintResponse (internal); ScultaWasmExports is
                           compiled only for browser-wasm
Sculta.Addons.Print       → PrintCatalog, PrintUnitBridge, PrintInputLoader,
                           DfmAuditor, AutoOrientationSolver, HeatmapRenderer,
                           HeatmapPalette, Export3mfOptions, PrintExporter,
                           PrintCliRunner, PrintMcpToolSchema, PrintMcpServer,
                           FitCalibrationService, MetrologyGateService
                           (public); TriBvh, DeflateZipWriter, and descriptor
                           tables stay internal
Sculta.Cad                → CadException, CadInputLoader, StepImporter,
                           NurbsSurface, CncDfmAuditor, IsoFits,
                           ParamSchemaService, SpatialProbeService,
                           AssemblyJointService, WorkplaneService,
                           SketchConstraintSolver, TrimmedSolidService,
                           CadCliRunner, CadMcpServer (public); CadJsonContext
                           and parsing/welding helpers stay internal
Sculta.Sheet              → SheetMetalService, SheetPart, FlatPattern, BendCalc
                           (opt-in sculta-sheet v0.6.0 NativeAOT executable)
Sculta.Fem                → StaticFemSolver, FemOptions, FemReport, FemMaterial
                           (opt-in sculta-fem v0.6.0 NativeAOT executable)
```

`Sculta.IO` is the Layer 2B boundary: it may reference `Sculta.Primitives` and
`Sculta.Kernel`, but never `Sculta.Application`. Exporters never mutate their
input meshes; importers rebuild through `PolyMeshBuilder` and attach per-corner
UVs through the optional `uvs` argument on `AddFace`. Color-space conversion,
deterministic ZIP writing, and shared mesh queries stay `internal` under
`Sculta.IO.Internal`.

`Sculta.Application` is Layer 3 and owns the only mutable session facade.
`ModelingScene` holds a `SceneSnapshot` root plus checkpoint and undo maps;
every mutation replaces the root. `ExecutionPolicy` is the sole gate for
filesystem imports, and the observation formatter is a pure function over a
snapshot. `KernelServices` is the application-level composition root for the
stateless kernel facades.

`Sculta.Language` is Layer 4. `ScriptEvaluator` is the only public evaluation
entry point: it snapshots invariants, applies an optional strict-mode
override, wraps the whole script in one `SceneTransaction`, delegates to the
internal `PipeEvaluator` or `CompactEvaluator`, and emits a delta-first
`Observation`. The GBNF grammar is embedded at build time and served by
`SpecCatalog`, so constrained-decoding clients and the recursive-descent
parser stay in lock-step. `Sculta.Language` may reference the core layers it
evaluates (Primitives, Kernel, IO, Application) but never a delivery surface.

`Sculta.Cli` and `Sculta.Mcp` are Layer 5 surfaces. They reference only
Primitives, Application, and Language; kernel and IO types stay behind the
application facade. `CliApplication` owns exit-code mapping and artifact
orchestration, while `McpServerLoop` owns stdio JSON-RPC framing and delegates
tool calls to the stateless `McpToolDispatcher`. MCP notifications are silent,
journal failures are non-fatal, and the four-tool schema is built with
`Utf8JsonWriter` so no reflection is required under NativeAOT.

`Sculta.Server` is a Layer 5 surface built with `WebApplication.CreateSlimBuilder`.
Every request runs through `BoundedWorkScheduler` admission control before the
CPU-bound kernel work starts, and every evaluation constructs
`ExecutionPolicy.CreateSandboxedServer()` (`AllowFsImport = false`,
`MaxStatements = 1_024`). Kestrel enforces the 16 MiB body cap, request-header
caps, and 15-second timeouts; `ScultaServerApp` maps failures to structured
`413`/`422`/`500` JSON and emits the `X-Sculta-*` telemetry headers on binary
responses. `Sculta.Server` uses only Primitives, Application, and Language.

`Sculta.Wasm` is a Layer 5 surface that compiles as an ordinary `net10.0`
library during normal builds and switches to `net10.0-browser` only when
`ScultaEnableWasm=true` is supplied. `WasmSessionRuntime` owns a sorted session
registry and enforces `ExecutionPolicy.CreateWasmDefault()` plus
`AllowFsImport = false` on creation and after `tx("reset")`. All JSON crosses
the boundary through `WasmJsonContext`; the `[JSExport]` facade is compiled
only under `SCULTA_BROWSER_WASM`, and `wwwroot/sculta-wasm.mjs` is a pure
Web-standard ESM wrapper that evicts trapped engine instances from the cache.

`Sculta.Addons.Print` is an opt-in Layer 5 addon that is deliberately excluded
from every core project reference. It loads Sculta scripts and external
GLB/STL/OBJ meshes through `PrintInputLoader`, normalizes every part to
millimeters in sorted-name order, and audits the result with a nine-check DFM
pipeline: watertight gate, build volume and printer exclusion zones, wall
thickness via inward cone raycasts, overhangs, bridge/ceiling clustering,
floating islands, divergence-theorem center of mass against the bed-contact
convex hull, pairwise assembly clearance, and material/AMS compatibility.
`AutoOrientationSolver` ranks canonical, planar-cluster, and convex-hull
resting directions against the fast audit and applies the winning rigid
transform (with a shared z0 bed drop for assemblies). Phase 6C turns the addon
into the `sculta-print` executable without changing its layer boundary. Its
`check`, `orient`, `export`, and `profiles` commands share one runner with the
opt-in four-tool stdio MCP server (`print_check`, `print_prep`, `print_export`,
`print_profiles`); DFM failures return exit code `2`, while input, usage, and
I/O failures return `1`.

Delivery surfaces stay dependency-free. `HeatmapRenderer` maps the five
`FaceSeverity` slots 1:1 onto a rebuilt material table and renders a 2x2
diagnostic sheet through the existing software rasterizer. `DeflateZipWriter`
implements a deterministic RFC-1951 fixed-Huffman encoder with stored-block
fallback, and `PrintExporter` assembles the eight-entry multi-color `.3mf`
archive (`basematerials`, `m:colorgroup`, Bambu/Orca/Prusa metadata, and an
embedded thumbnail) plus millimeter `.step`, `.stl`, `.obj`, and unit-aware
`.glb` output by extension. The MCP schema is generated as compact JSON and
stays under the conservative 400-token gate; heatmap PNGs are attached inline
as base64 content blocks. No compression, archive, or print-profile package is
referenced.

Phases 2A–3C enforce this budget mechanically: `Sculta.Architecture.Tests`
asserts that `Sculta.Kernel` references only `Sculta.Primitives` plus BCL
assemblies, and that its exported surface is limited to the primitive,
selector, invariant, spatial, boolean, operations, curve, deform, remesh, UV,
policy, and rendering facades (`IPrimitiveFactory`, `PrimitiveFactory`,
`ISelectorResolver`, `SelectorResolver`, `ResolvedEdge`, `IInvariantVerifier`,
`MeshInvariantsVerifier`, `ICraftsmanshipLinter`, `CraftsmanshipLinter`,
`ISpatialQueryService`, `SpatialQueryService`, `BoolOp`, `IBooleanEngine`,
`CsgBooleanEngine`, `IMeshOperationService`, `MeshOperationService`,
`AlignMode`, `BevelResult`, `ICurveService`, `CurveService`,
`IMeshDeformationService`, `MeshDeformationService`, `SimpleDeformMode`,
`IRemeshService`, `RemeshService`, `IUvAndDecimationService`,
`UvAndDecimationService`, `UvStats`, `UvUnwrapResult`, `UvPolicy`,
`ScenePackPolicy`, `ScenePackStrategy`, `ClusterPackFeatures`,
`ISoftwareRenderer`, `SoftwareRenderer`, `RenderView`, `RenderViewExtensions`).
Builders, adjacency, BVH nodes, triangle predicates, DSU buffers,
pinch-vertex CSR scratch, CSG triangle wrappers, plane splitters, winding
classifiers, repair passes, the link-condition simplifier, Z-prism footprint
extraction, 2D hole bridging, extrude/inset/bevel workers, Catmull-Clark,
shell/solidify, pattern workers, spline evaluation, midpoint refinement
caches, scanline parity grids, CSR smoothing graphs, direct plane clippers,
CSR LSCM matrices, MaxRects free-rectangle lists, quadric heaps, the
`UvStrategyBandit`, the `UvSplitPreRanker`, packed `int4` weight tables,
camera math, framebuffers, SSAO kernels, and PNG chunk writers remain
internal. `UvCoord` lives in `Sculta.Primitives.Topology` and is carried
per face corner by `Face.Uvs`.

## 3. Immutability and copy-on-write

- `Vec3`, `Aabb`, `Transform3D`, `LineageId`, `EdgeKey` are value types.
- `PolyMesh` is immutable after construction. It exposes `ImmutableArray<Vec3>`,
  `ImmutableArray<Face>`, and `ImmutableArray<MaterialDescriptor>`.
- Mutation goes through `PolyMeshBuilder`; `Build()` freezes the arrays.
- `SceneSnapshot` (Phase 4) is an immutable record holding an
  `ImmutableSortedDictionary<string, CachedPart>`. A transaction copies one root
  reference; snapshots and undo history share every untouched part in O(1).

## 4. Determinism rules

These are review-blocking rules, not preferences:

1. Never iterate `Dictionary<TKey,TValue>` or `HashSet<T>` in a path that emits
   geometry, diagnostics, or files. Use sorted collections or arrays.
2. Pass `CultureInfo.InvariantCulture` to every numeric parse/format in codecs,
   the language front end, observations, SVG, and STEP.
3. Hash-order-sensitive algorithms use packed integer keys (`EdgeKey`), a
   deterministic SplitMix64 equality comparer for hash buckets, and explicit
   sorting, never object hash codes. The comparer changes bucket placement
   only; iterating a hash set remains forbidden.
4. Parallel work must be reduced in a fixed order and produce byte-identical
   output regardless of thread count. Fuzz tests replay the same scene on
   multiple threads.
5. Float tolerance constants live in one place per subsystem and are part of
   the behavioral contract.

## 5. AOT and serialization

- Libraries target `net10.0`, enable `IsAotCompatible`, and treat AOT/trim
  analyzer warnings as errors.
- Every JSON boundary uses source-generated `JsonSerializerContext` types.
- No runtime reflection, `Activator`, dynamic assembly loading, or
  `System.Text.Json` reflection-based serialization in product code.
- `Sculta.Cli`, `Sculta.Mcp`, and `Sculta.Server` are designed for `PublishAot`.

## 6. Testing strategy

| Suite | Purpose |
| --- | --- |
| `Sculta.Primitives.Tests` | Value semantics, exact unit conversions, winding flips, JSON schema |
| `Sculta.Architecture.Tests` | Layer firewalls, no leaked internals, no `Dictionary` in public DTOs |
| `Sculta.Kernel.Tests` | Watertightness, Euler/genus, selector semantics, invariant reports, clearance, sections, lint, boolean soundness, adversarial cases |
| `Sculta.IO.Tests` | GLB/STEP/3MF/STL/OBJ round-trips, units, PBR, determinism, import guards |
| `Sculta.Application.Tests` | CoW pointer sharing, ACID transactions, strict gate, staleness, sandbox, observations |
| `Sculta.Language.Tests` | Sculta-Pipe/Sculta-DSL evaluation, spec/GBNF parity, error scent, strict-gate output |
| `Sculta.Cli.Tests` | Exit codes 0–3, filesystem guards, scene export/material output, lint/critique formatting |
| `Sculta.Mcp.Tests` | Nine-request workflow, JSON-RPC error codes, fused/batched exports, journal staleness |
| `Sculta.Server.Tests` | Endpoint payloads, telemetry headers, base64 assets, `413`/`422`/`503`, queue saturation |
| `Sculta.Wasm.Tests` | Session isolation, transactions, sync staleness, every export, filesystem sandbox, JS hygiene |
| `Sculta.Addons.Print.Tests` | Printer/material/insert catalogs, unit inference, loader paths, `TriBvh` raycast/closest point, all nine DFM checks, deterministic auto-orientation and assembly clearance, 5-slot heatmap PNGs, Deflate multi-color 3MF/STEP/STL/OBJ/GLB exports, CLI exit codes, and the four-tool MCP protocol/schema budget |
| `Sculta.Fuzz.Tests` | Deterministic XorShift64Star fuzzing (10k curved-tool ops, 500 strict transactions, 300 extreme chains), six-hazard soundness, gear/parser fuzz, cross-thread byte identity, 50 ms latency gate |
| `Sculta.Parity.Tests` | Embedded golden invariant/volume/bbox tuples and SHA-256 export hashes, cross-thread and cross-process byte identity, optional Rust differential (`SCULTA_RUST_BIN`), 50 ms gate, pending upstream corpora for M2/M3 |
| `Sculta.Benchmarks` | BenchmarkDotNet kernel/session latency and allocation suites, median-microsecond `perf_bench` parity, canonical gate case |

`Sculta.Benchmarks` lives outside `tests/` because it is an executable benchmark
harness rather than a test project. Its `--parity` mode reuses the same
deterministic median timer as the Rust `perf_bench` example, checks strict
invariants and per-case volumes, verifies GLB byte identity, and applies the
`< 50 ms` budget to the canonical single-bore flange case.

The rule for every phase: new subsystem, new tests, architecture tests still
green.

## 7. Coordinate and unit conventions

- Right-handed, Z-up world space.
- `double` for all geometric state; `float` only for color and GPU-facing data.
- Scene length unit is explicit (`m`, `cm`, `mm`, `um`, `in`, `ft`); exporters
  convert to their format's canonical unit using `LengthUnit.MetersPerUnit`.
- Faces are counter-clockwise when viewed from outside; negative-determinant
  transforms reverse winding.
