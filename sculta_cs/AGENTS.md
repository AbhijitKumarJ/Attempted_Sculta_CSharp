# Agent guide

## What this repository is

A phased C# 14 / .NET 10 port of the Rust `sculta-0.6.0` modeling kernel (MIT license). The
specification lives in `Ideation/`; the upstream behavioral reference is
`../sculta-0.6.0` (earlier baseline `../sculta-0.4.7`). Read `docs/ARCHITECTURE.md` before changing layer boundaries,
and `docs/ROADMAP.md` for the current phase.

**Migration status:** **Sculta 0.6.0 upgrade (Phases 1–7) is complete** (30 projects, **514/514** tests
passing, 0 warnings, `flange_bore_gate` median **`1.980 ms`**, 8-model suite **`255.058 ms`**):
- **Phase 1 (`fcc53a4`):** Version `0.6.0`, `MIT` license, `Pt2`, `PlanarTriangleJoin`, `Vec3.ScaledNormal`, `FastHash`, `BinaryCodecs`, `WindingPlanner`, `EdgeFanSplitter`, `QuadRingCutter`, `BoxGridBuilder`, `SoftInfluence`.
- **Phase 2 (`954f5b3`):** 2D sketches (`Sketch2D`), SDF smooth booleans (`SdfSmoothBoolean`), 6-stage mesh repair (`MeshRepairService`), shear deform, kinematic sweeps (`ComputeSwingClearance`/`ComputeSlideClearance`/`IsAssemblyConnected`).
- **Phase 3 (`c0c5990`):** `Sculta-Pipe 0.6.0` GBNF, comparisons/logical/ternary/`assert`/nested comprehensions, 2D sketch pipe ops, `smooth_add`/`scut`/`sintersect`, `repair()`, `deform("shear")`, spatial/kinematic contracts, new `SpecCatalog` topics (`patterns`, `stdlib`, `limits`).
- **Phase 4 (`8aba259`):** Pure-C# universal 20-format converter (`UniversalConverter`, PLY, OFF, USDA/USDZ, WRL, DAE, AMF, X3D, 3MF importer, glTF JSON, VOX, DXF/SVG 2D extrusion, PNG/SVG/STEP), `RenderMode` (`Shaded`/`Section`/`Wire`/`Scale`).
- **Phase 5 (`94b72bc`):** `SceneConverter` Application facade, CLI `convert`/`ledger`/`doctor`/`--mode`, MCP `prompts/*`/`resources/*`/`inline`/`mode`, WASM `LintWithProfile`/`ExportPartMode`/`ExportSceneMode`, `LintProfile.Visual`.
- **Phase 6 (`4fbe943`):** `Sculta.Addons.Print` `FitCalibration` & `MetrologyGate`; `Sculta.Cad` `AssemblyJoints`, `Workplanes`, `SketchConstraintSolver`, `TrimmedSolid`.
- **Phase 7:** New opt-in NativeAOT addons `Sculta.Sheet` (`sculta-sheet` v0.6.0, DIN 6935 bend math & R12 DXF unfold) and `Sculta.Fem` (`sculta-fem` v0.6.0, H8 voxel linear-elastic static FEM with Jacobi-PCG), bidirectional firewall tests, docs & final 30-project verification.
Native C11 `fastlibjpeg` was intentionally skipped to keep 100% pure managed PNG across NativeAOT and `browser-wasm`.

## Commands

```bash
dotnet restore Sculta.slnx
dotnet build Sculta.slnx -c Release
dotnet test --solution Sculta.slnx -c Release
dotnet test --project tests/Sculta.Primitives.Tests/Sculta.Primitives.Tests.csproj -c Release --filter-method "*EdgeKey*"
```

xUnit v3 runs on Microsoft.Testing.Platform (configured in `global.json`), so
`dotnet test` uses `--solution` / `--project` rather than positional paths.

Always run the full build and test suite before declaring a phase complete.

## Hard rules

1. **No new `Sculta.*` dependency edges.** Update the architecture tests and
   `docs/ARCHITECTURE.md` if a real edge changes.
2. **`Sculta.Primitives` stays dependency-free** (BCL only, no packages).
3. **Immutable boundary.** Do not add public mutators to `PolyMesh`. Go through
   `PolyMeshBuilder`, and freeze with `Build()`.
4. **Determinism.** Never iterate an unordered hash collection in geometry,
   export, or observation code. Use invariant culture for every number parse or
   format. Do not use `object.GetHashCode()` as an ordering key.
5. **AOT.** No reflection or dynamic code. Register every new JSON type in the
   appropriate `JsonSerializerContext`.
6. **Public surface is a budget.** New public types need a reason; algorithm
   workers stay `internal`.
7. **Explicit usings.** `ImplicitUsings` is disabled; add usings explicitly.
8. **Warnings are errors.** Fix warnings rather than suppressing them, unless
   the suppression is documented in the project file.

## Phase workflow

1. Read the phase brief in `Ideation/`.
2. Add files under the owning project; add tests in the matching test project.
3. Extend `Sculta.Architecture.Tests` when a new layer or namespace boundary is
   introduced.
4. Run `dotnet build` and `dotnet test`.
5. Update `docs/ROADMAP.md` checkboxes and `README.md` status.

## Current implementation notes

- Phase 1 is complete: primitives, JSON context, contract tests, firewall tests.
- Phase 2A is complete: `Sculta.Kernel` primitive builders, deterministic
  half-edge adjacency, and `SelectorResolver`, with `Sculta.Kernel.Tests`.
- Phase 2B is complete: `MeshInvariantsVerifier` (bit-packed half-edge audit,
  path-halving DSU, CSR pinch detection), `SpatialQueryService` (BVH clearance,
  `section_z`, four-state contact graph), and `CraftsmanshipLinter`.
- Phase 2C is complete: the BVH-localized `CsgBooleanEngine` with unit-cube
  normalization, guarded plane splitting, coplanar-aware winding
  classification, deterministic repair, link-condition simplification,
  perturbation retry, and chunked `ApplyBatch`. `KernelSolidTests` covers the
  coplanar union volume and the canonical five-hole flange
  (`genus == 5`, section loops `6`).
- Phase 3A is complete: mechanical generators (pipe, thread, involute gear,
  tube/arc tube, text3d), `MeshOperationService` facades for extrude, inset,
  hole-preserving vertical/rim bevel, Catmull-Clark, shell, solidify, mirror,
  patterns, align, and place-on, plus `OperationsAndMechanicalTests`.
- Phase 3B-1 is complete: `CurveService` (Bézier, clamped NURBS, hole-bridged
  extrude, tapered/twisted sweep), `MeshDeformationService` (bend, twist,
  taper, curve warp, lattice FFD), and `RemeshService` (Surface Nets voxel
  remesh, direct plane bisect), plus `CurvesDeformRemeshTests`.
- Phase 3B-2 is complete: `UvCoord` and per-corner `Face.Uvs` in primitives,
  `LscmUvUnwrapper` (dihedral charting, CSR Jacobi-PCG LSCM, rotating-calipers
  alignment, concave/strip bisection, MaxRects packing), `QemDecimator`
  (Garland-Heckbert quadrics, link condition, tetrahedron guard), and the
  static `int4` `ScenePackPolicy`, `UvPolicy`, `UvStrategyBandit`, and
  `UvSplitPreRanker` tables, plus `UvDecimationAndPolicyTests`.
- Phase 3C is complete: `SoftwareRenderer` (thread-local studio rasterizer,
  8-neighbour SSAO-lite silhouettes, PBR display shading, seven view presets),
  the deterministic Sub-filtered RGB24 `PngEncoder`, and
  `SvgBlueprintDrafter` (1200x900 third-angle views, shaded isometric panel,
  unit-aware dimensions, ISO title block), plus `RenderingTests` and the
  Phase 3 encapsulation firewall. Phase 3 is complete.
- Phase 4 is complete. 4A adds `Sculta.IO` exporters (GLB with unit scaling,
  linear PBR and scene instancing; faceted STEP; deterministic 3MF; STL; OBJ)
  plus `MeshExporter` and the optional Blender bridge. 4B adds GLB/OBJ/STL
  importers with 32 MiB / 200k-face guards, scale-adaptive welding, winding
  repair, per-corner UVs, and `Sculta.IO.Tests`. 4C adds `Sculta.Application`
  (`ModelingScene`, ACID `SceneTransaction`, O(1) CoW `SceneSnapshot`,
  `CachedPart`, `ExecutionPolicy`, revision staleness, delta-first
  `ObservationFormatter`, AOT `ApplicationJsonContext`, and `KernelServices`),
  plus `Sculta.Application.Tests` and Layer 2B/3 firewall assertions.
- Phase 5A is complete: `Sculta.Language` embeds `grammar/sculta_pipe.gbnf`,
  serves core and topic specs through `SpecCatalog`, and exposes only
  `Dialect`, `DialectParser`, `SpecCatalog`, and `ScriptEvaluator`. The
  transactional facade delegates to the internal Sculta-Pipe lexer/AST/
  recursive-descent parser/`PipeEvaluator` (kwargs via `ArgBinder`, macros,
  comprehensions, persistent scalars, `_` locals, groups/instances, error
  scent) and the positional `CompactEvaluator` (batched `@` booleans, modifiers,
  units, checkpoints/rollback/undo). `KernelServices` now bundles
  `Operations`, `Curves`, `Deform`, `Remesh`, and `Uv`.
  `Sculta.Language.Tests` covers both dialects, spec/GBNF parity, and wrapped
  sheets; Layer 4 firewall assertions live in `Sculta.Architecture.Tests`.
- Phase 5B/5C is complete: `Sculta.Cli` provides `eval`/`lint`/`render`/`draw`/
  `spec`/`version` with strict exit codes `0`–`3`, AOT source-generated JSON,
  multi-part `--scene` export/render/draw, `--critique` lint output, and
  filesystem import guards. `Sculta.Mcp` provides a newline-delimited stdio
  JSON-RPC 2.0 server with exactly four tools (`eval`, `inspect`, `tx`,
  `export`), a lazily cached <800-token schema, fused `eval(out[...])`,
  batched `export(paths[...])`, inline base64 PNG blocks, and a non-fatal
  JSONL journal. Both reference only Primitives, Application, and Language;
  `ModelingScene` has an explicit `ExecutionPolicy?` constructor overload so
  optional constructor metadata does not leak Kernel/IO references into the
  surface assemblies. The linter's assembly codes were aligned to the Rust
  reference (`PART_INTERSECTION`, `GRAZING_GAP`).
- Phase 5D is complete: `Sculta.Server` provides an ASP.NET Core 10 NativeAOT
  minimal API (`/health`, `/spec`, `/v1/eval`, `/v1/process`) with a 16 MiB
  body cap, `AllowFsImport = false`, `MaxStatements = 1024`, `workers * 8`
  bounded admission with `503` backpressure, `X-Sculta-*` telemetry headers,
  and a multi-stage chiseled `Dockerfile`. `Sculta.Wasm` is an opt-in
  `net10.0-browser` `[JSExport]` runtime (normal builds stay `net10.0`) with a
  sorted sandboxed session registry, zero-reflection `WasmJsonContext`,
  `tx("reset")` restoring `AllowFsImport = false`, and a pure
  Web-standard `wwwroot/sculta-wasm.mjs` bridge with trap-recovery cache
  eviction plus TypeScript declarations. Both assemblies reference only
  Primitives, Application, and Language; `ModelingScene.ExportSceneBytes` has
  a one-argument overload so `GlbSceneOptions` no longer leaks `Sculta.IO` into
  surface assemblies.
- Phase 6A is complete: `tests/Sculta.Fuzz.Tests` provides a bit-exact
  `XorShift64Star` stream, a 10,000+ op curved-tool invariant fuzzer with
  honest denominators, 500 strict transactional rollbacks, 300 seeded
  extreme-argument soak chains, six-hazard soundness coverage, gear and
  parser fuzz, cross-thread byte-identical GLB/PNG exports, and a Release
  `< 50 ms` eval+verify+GLB gate. `benchmarks/Sculta.Benchmarks` provides
  BenchmarkDotNet kernel/session suites, an exact `perf_bench.rs` median-timer
  mirror (`--parity --gate-ms 50`), the stateful 10-part assembly runner
  (`--session`), strict invariant/volume checks, and GLB nondeterminism
  detection. The gate case is the canonical single-bore flange; the full
  five-hole flange belongs to the reported suite score.
- Phase 6A also hardened two hot paths found by the soak: `EdgeKeyComparer`
  replaces the default `ulong` XOR hash for packed edge keys (SplitMix64,
  deterministic bucket placement, equality unchanged), and
  `TopologicalRepairPipeline` uses a 64-slab X index for boundary T-junction
  candidates. `ModelingScene.TryGetPartInvariants` surfaces cached invariants.
- Phase 6B is complete: `Sculta.Addons.Print` provides the opt-in print addon
  core. `PrintCatalog` carries 18 printers (14 FDM, 3 MSLA, 1 SLS), 9 materials,
  and 6 M2–M5 heat-set inserts. `PrintUnitBridge` resolves auto/explicit
  meter-to-millimeter scaling with NaN/overflow guards; `PrintInputLoader`
  evaluates `.sculta` scripts through `ScriptEvaluator` and imports GLB/STL/OBJ
  through `MeshImporter`, producing sorted millimeter parts and a merged mesh
  with deduplicated material slots. The internal `TriBvh` supplies
  Möller–Trumbore raycasts and Ericson closest-point queries. `DfmAuditor`
  implements the nine checks (watertight, build volume/exclusions, wall
  thickness, overhangs, bridges/ceilings, floating islands, bed adhesion and
  tipping, assembly clearance, cavities/AMS), and `AutoOrientationSolver` ranks
  canonical, planar-cluster, and convex-hull directions, then applies the
  winning rigid transform (shared z0 drop for assemblies). The addon also
  carries the Phase 6C CLI/MCP delivery, heatmap, 3MF, and STEP surfaces.
  `Sculta.Addons.Print.Tests` covers catalogs, units, loader, `TriBvh`, all
  checks, and orientation determinism; architecture tests assert the addon
  only references core layers and no core assembly references it.
- Phase 6C is complete: the addon is now the `sculta-print` NativeAOT
  executable. `HeatmapRenderer` builds the 5-slot palette on a rebuilt
  `PolyMeshBuilder` mesh and renders a deterministic 2x2 diagnostic PNG;
  `DeflateZipWriter` writes RFC-1951 Deflate (fixed Huffman, stored-block
  fallback, CRC-32) ZIPs; and `PrintExporter` emits the eight-entry multi-color
  `.3mf` (`basematerials`, `m:colorgroup`, Bambu/Orca/Prusa metadata,
  thumbnail), millimeter AP214 `.step`, plus `.stl`/`.obj`/unit-aware `.glb`
  by extension. `PrintCliRunner` serves `check`/`orient`/`export`/`profiles`
  with exit codes `0`/`2`/`1`, and `PrintMcpServer` exposes exactly four tools
  (`print_check`, `print_prep`, `print_export`, `print_profiles`) over stdio
  JSON-RPC 2.0 with inline base64 heatmap PNG blocks and a ~360-token compact
  schema. `PrintPipelineTests` and `PrintCliAndMcpTests` cover the delivery
  surfaces and the 400-token gate. The canonical bracket test also drove two
  6B measurement fixes: wall-thickness hits must oppose the source normal, and
  floating-island local minima require a strictly higher neighbour.
- Rust reference paths of interest:
  - `crates/sculta-core/src/mesh.rs` — mesh/material semantics
  - `crates/sculta-core/src/primitives.rs` — primitive generators
  - `crates/sculta-core/src/selector.rs` — semantic face/edge selectors
  - `crates/sculta-core/src/boolean.rs` — CSG semantics
  - `crates/sculta-core/src/ops.rs` — modifiers (extrude, bevel, shell, solidify)
  - `crates/sculta-core/src/instancing.rs` — mirror, arrays, placement
  - `crates/sculta-core/src/curves.rs` — Bézier, NURBS, sweep
  - `crates/sculta-core/src/deform.rs` — bend, twist, taper, curve, lattice
  - `crates/sculta-core/src/remesh.rs` — Surface Nets and plane bisect
  - `crates/sculta-core/src/uv.rs` — LSCM unwrap, atlas packing, QEM decimation
  - `crates/sculta-core/src/uv_policy.rs` — int4 UV and scene packing policies
  - `crates/sculta-core/src/render.rs` — software rasterizer and SVG blueprint
  - `crates/sculta-core/src/spatial.rs` — BVH, clearance, section queries
  - `crates/sculta-core/src/invariants.rs` — mesh verification
  - `crates/sculta-cli/` — CLI behavior and exit codes
  - `crates/sculta-server/` — HTTP routes, backpressure, telemetry headers
  - `crates/sculta-wasm/` — browser session API and JS bridge
  - `grammar/` — Sculta-Pipe grammar
