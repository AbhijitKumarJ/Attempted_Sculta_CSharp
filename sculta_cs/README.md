# Sculta.Net

A C# 14 / .NET 10 port of **Sculta 0.6.0** (`MIT` license) — a deterministic, double-precision,
B-Rep-style solid modeling kernel with a compact language front end and
AI-agent delivery surfaces (CLI, MCP, HTTP, WASM) plus opt-in `sculta-print`,
`sculta-cad`, `sculta-sheet`, and `sculta-fem` addons.

This repository is a ground-up managed-code port, not an interop wrapper. The
Rust workspace in `../sculta-0.6.0` is the behavioral reference; the `Ideation/`
folder contains the phased porting specification.

## Status

| Phase | Scope | Status |
| --- | --- | --- |
| 1 | Solution governance, `Sculta.Primitives`, architecture firewalls | ✅ Complete |
| 2A | `Sculta.Kernel` primitives, `SelectorResolver` | ✅ Complete |
| 2B | Invariants verifier, spatial engine, craftsmanship linter | ✅ Complete |
| 2C | `CsgBooleanEngine`, kernel verification suite | ✅ Complete |
| 3A | Mechanical primitives and mesh operations | ✅ Complete |
| 3B | Curves, deformers, remesh, UV, int4 policies | ✅ Complete |
| 3C | Software PNG rendering and SVG blueprints | ✅ Complete |
| 4 | `Sculta.IO` codecs and transactional `Sculta.Application` | ✅ Complete |
| 5A | `Sculta.Language` front end and Layer 4 firewall | ✅ Complete |
| 5B | `Sculta.Cli` and Layer 5 CLI firewall | ✅ Complete |
| 5C | `Sculta.Mcp` and Layer 5 MCP firewall | ✅ Complete |
| 5D | `Sculta.Server` HTTP microservice and Layer 5 firewall | ✅ Complete |
| 5E | Opt-in `Sculta.Wasm` runtime and Layer 5 firewall | ✅ Complete |
| 6A | Deterministic fuzzing, adversarial soundness, benchmarks | ✅ Complete |
| 6B | `Sculta.Addons.Print` DFM core and auto-orientation | ✅ Complete |
| 6C | Print delivery: heatmap, 3MF/STEP, `sculta-print` CLI/MCP | ✅ Complete |

### Upgrade to Sculta 0.6.0

**All 7 phases of the Sculta 0.6.0 upgrade are complete** (30 projects, **514/514**
tests passing, 0 warnings, `flange_bore_gate` median **`1.980 ms`**, 8-model suite
total **`255.058 ms`**, `MIT` license):

- **Phase 1 (`fcc53a4`):** Version `0.6.0`, `MIT` license, `Pt2`, `PlanarTriangleJoin`, `Vec3.ScaledNormal`, `FastHash`, `BinaryCodecs`, `WindingPlanner`, `EdgeFanSplitter`, `QuadRingCutter`, `BoxGridBuilder`, `SoftInfluence`.
- **Phase 2 (`954f5b3`):** 2D sketches (`Sketch2D`), SDF smooth booleans (`SdfSmoothBoolean`), 6-stage `MeshRepairService`, shear deform, kinematic sweeps (`ComputeSwingClearance`, `ComputeSlideClearance`, `IsAssemblyConnected`).
- **Phase 3 (`c0c5990`):** `Sculta-Pipe 0.6.0` GBNF, comparisons/logical/ternary/`assert`/nested comprehensions, 2D sketch pipe ops, `smooth_add`/`scut`/`sintersect`, `repair()`, `deform("shear")`, spatial/kinematic contracts, new `SpecCatalog` topics (`patterns`, `stdlib`, `limits`).
- **Phase 4 (`8aba259`):** Pure-C# universal 20-format converter (`UniversalConverter`, PLY, OFF, USDA/USDZ, WRL, DAE, AMF, X3D, 3MF importer, glTF JSON, VOX, DXF/SVG 2D extrusion, PNG/SVG/STEP), `RenderMode` (`Shaded`/`Section`/`Wire`/`Scale`).
- **Phase 5 (`94b72bc`):** `SceneConverter` Application facade, `LintProfile.Visual`, CLI `convert`/`ledger`/`doctor`/`--mode`, MCP `prompts/*`/`resources/*`/`inline`/`mode`, WASM `LintWithProfile`/`ExportPartMode`/`ExportSceneMode`.
- **Phase 6 (`4fbe943`):** `Sculta.Addons.Print` `FitCalibration` & `MetrologyGate`; `Sculta.Cad` `AssemblyJoints`, `Workplanes`, `SketchConstraintSolver`, `TrimmedSolid`.
- **Phase 7 (`0324654`):** New opt-in NativeAOT addons `Sculta.Sheet` (`sculta-sheet` v0.6.0, DIN 6935 bend math & R12 DXF unfold) and `Sculta.Fem` (`sculta-fem` v0.6.0, H8 voxel linear-elastic static FEM with Jacobi-PCG), bidirectional firewall tests, and updated docs.

Native C11 `fastlibjpeg` was intentionally skipped to keep 100% pure managed PNG across NativeAOT and `browser-wasm`.

### Earlier Baseline: Migration to Sculta 0.4.7

The phases above describe the original 0.4.5-level port. Rebasing it onto
Sculta 0.4.7 is tracked as phases **M0–M7** in
[`docs/README.md`](docs/README.md) (26 projects, 462/462 tests passing,
`flange_bore_gate` median `2.081 ms`, 8-model suite total `252.595 ms`):

- **M0–M1:** `Sculta.slnx`, atomic rename, version 0.4.7, `tests/Sculta.Parity.Tests` golden metrics/hashes and determinism checks.
- **M2:** boolean-approximation policy, lint profiles, mesh certificates, exact CDT split (`ConstrainedDelaunay`, `ExactTriangleSplitter`), `SplitTouchingSolids`, batched `at=[...]` pipe ops (8/8 upstream CSG scripts pass `--strict --no-nudges` with zero nudge warnings).
- **M3:** `MeshFeatures`, 0.4.7 GBNF & expression maths, `icosphere`, `seam`/`between` selectors, render-metadata ops.
- **M4:** analytic B-Rep STEP (`AnalyticSurface`/`AnalyticStepExporter`, now the default in `StepExporter` with automatic faceted fallback), GLB `COLOR_0`/`TANGENT`/pivot/decal anchors + embedded PNG/JPEG `TextureDescriptor` & `KHR_texture_transform` + `ImportSceneParts` / `load_scene(frames=true)`, hardened OBJ/STL importers, `CameraFrame`/RGBA PNG rendering, `FsRootsPolicy` multi-root confinement.
- **M5:** CLI `inspect`/`--no-nudges`/`help <cmd>`, MCP `--root`/`SCULTA_MCP_ROOT` confinement, HTTP `422`/telemetry verification, WASM `MarkRendered`/`InsertAsset`.
- **M6:** `Sculta.Addons.Print` delta (`MeshUnit`, `ExportFormatOutputUnit`, `CompactDfmReport`/`SummaryDfmReport`, `--detail`, `--include-faces`, `--mcp [--root DIR]`) and opt-in `Sculta.Cad` v0.1.0 (STEP AP203/214/242 inspector & analytic importer, NURBS/Coons patches, 6-check CNC DFM, ISO 286-1/2 fits & M2..M12 hardware, parametric schemas, spatial probe & Named Spots, CLI + 6-tool root-confined MCP).
- **M7:** `SKILL.md`, `llms.txt`, ADR-027–031, updated architecture/roadmap docs, and full local verification (no CI/CD pipeline used).

`LocalPatch` frozen-seam incremental rebuild was prototyped and intentionally
removed after benchmarking showed it regressed `plate100_batch` (`23.2 s → 66.3 s`)
and `8-model suite` (`283 ms → 314 ms`) while churning golden face counts.

## Requirements

- [.NET SDK 10.0.115+](https://dotnet.microsoft.com/) (pinned by `global.json`)
- Linux, macOS, or Windows x64/ARM64

## Build and test

```bash
dotnet restore Sculta.slnx
dotnet build Sculta.slnx -c Release
dotnet test --solution Sculta.slnx -c Release
```

Benchmark and latency verification:

```bash
# perf_bench parity, strict invariants, GLB determinism, and the 50 ms gate
dotnet run -c Release --project benchmarks/Sculta.Benchmarks -- --parity --gate-ms 50

# Stateful 10-part industrial assembly session
dotnet run -c Release --project benchmarks/Sculta.Benchmarks -- --session

# Full BenchmarkDotNet latency and allocation report
dotnet run -c Release --project benchmarks/Sculta.Benchmarks -- --filter "*"
```

The parity runner prints the eight-model suite score and applies the
`< 50 ms` budget to the canonical single-bore `flange_bore_gate`; the full
five-hole flange remains part of the reported suite. `Sculta.Fuzz.Tests`
honours `SCULTA_FUZZ_CHAINS`, `SCULTA_FUZZ_FIRST`, and `SCULTA_FUZZ_TIMEOUT`
for soak-chain replay.

Optional AOT publish smoke tests for the delivery surfaces:

```bash
dotnet publish src/Sculta.Cli/Sculta.Cli.csproj -c Release -r linux-x64
dotnet publish src/Sculta.Mcp/Sculta.Mcp.csproj -c Release -r linux-x64
dotnet publish src/Sculta.Addons.Print/Sculta.Addons.Print.csproj -c Release -r linux-x64
dotnet publish src/Sculta.Cad/Sculta.Cad.csproj -c Release -r linux-x64
dotnet publish src/Sculta.Server/Sculta.Server.csproj -c Release -r linux-x64
```

Run the opt-in print addon:

```bash
# Nine-check DFM with a 5-slot heatmap
dotnet run --project src/Sculta.Addons.Print/Sculta.Addons.Print.csproj -c Release -- \
  check part.sculta --printer bambu_p1s --heatmap dfm.png

# Auto-orient and export a slicer-native multi-color 3MF
dotnet run --project src/Sculta.Addons.Print/Sculta.Addons.Print.csproj -c Release -- \
  export part.sculta --out part.3mf --orient

# Four-tool stdio MCP server
dotnet run --project src/Sculta.Addons.Print/Sculta.Addons.Print.csproj -c Release -- --mcp
```

Run the HTTP microservice:

```bash
dotnet run --project src/Sculta.Server/Sculta.Server.csproj -c Release -- --bind 127.0.0.1:8080 --workers 4
```

The opt-in browser-wasm build requires the `wasm-tools` workload:

```bash
dotnet publish src/Sculta.Wasm/Sculta.Wasm.csproj -c Release -p:ScultaEnableWasm=true
```

## Solution layout

```text
Sculta.slnx
Directory.Build.props          # compiler, AOT, determinism guardrails
Directory.Packages.props       # central package management
src/
  Sculta.Primitives/            # Layer 1 — domain primitives, zero dependencies
  Sculta.Kernel/                # Layer 2 — geometry kernel, verification, rendering
  Sculta.IO/                    # Layer 2B — boundary codecs
  Sculta.Application/           # Layer 3 — transactional scene orchestration
  Sculta.Language/              # Layer 4 — Sculta-Pipe / Sculta-DSL front end
  Sculta.Cli/                   # Layer 5 — native CLI
  Sculta.Mcp/                   # Layer 5 — stdio MCP server
  Sculta.Server/                # Layer 5 — HTTP microservice
  Sculta.Wasm/                  # Layer 5 — opt-in WASM module
  Sculta.Addons.Print/          # Layer 5 — opt-in 3D-print DFM/CLI/MCP addon
  Sculta.Cad/                   # Layer 5 — opt-in STEP/NURBS/CNC/ISO-286 CAD CLI/MCP addon
Dockerfile                     # multi-stage NativeAOT container image
tests/
  Sculta.Architecture.Tests/    # dependency-firewall enforcement
  Sculta.Addons.Print.Tests/    # print catalogs, units, loader, TriBvh, DFM, orientation, heatmap, 3MF/STEP, CLI/MCP
  Sculta.Cad.Tests/             # STEP roundtrip, strict exit 3, NURBS, CNC DFM, ISO 286, params, probe, 6-tool MCP
  Sculta.Application.Tests/     # CoW snapshots, transactions, policy, observations
  Sculta.Cli.Tests/             # CLI exit codes, filesystem guards, scene exports
  Sculta.Fuzz.Tests/            # deterministic fuzzing, soundness, 50 ms latency gate
  Sculta.IO.Tests/              # export/import round-trips and guard rails
  Sculta.Kernel.Tests/          # primitive, selector, invariant, spatial, and lint contracts
  Sculta.Language.Tests/        # Sculta-Pipe / Sculta-DSL end-to-end evaluation
  Sculta.Mcp.Tests/             # JSON-RPC framing, tools, journal, staleness
  Sculta.Primitives.Tests/      # contract tests
  Sculta.Server.Tests/          # HTTP endpoints, telemetry headers, 413/422/503
  Sculta.Wasm.Tests/            # session lifecycle, exports, sandbox, JS hygiene
benchmarks/
  Sculta.Benchmarks/            # BenchmarkDotNet suites and perf_bench parity runner
```

The dependency graph is strictly acyclic and bottom-up. Core layers never
reference a delivery surface or an opt-in addon.

## Non-negotiable invariants

1. **Double-precision geometry.** All spatial math uses `double`; vertices are
   immutable once a `PolyMesh` is frozen.
2. **Deterministic repeatability.** No randomized hash iteration in mesh or
   export paths; culture-invariant parsing/formatting everywhere.
3. **O(1) copy-on-write.** Scene snapshots share immutable meshes by reference.
4. **Strict layer isolation.** Enforced by `Sculta.Architecture.Tests`, not by
   convention.

## Documentation

New to Sculta? Start with the [user manual](docs/USER-MANUAL.md), then try the
[blog walkthroughs](docs/blog/README.md).

- [Documentation index](docs/INDEX.md)
- [Migration plan](docs/README.md)
- [User manual](docs/USER-MANUAL.md) — language, CLI, screenshots, print DFM,
  heatmaps, 3MF/STEP, MCP, and troubleshooting
- [Blog](docs/blog/README.md) — first bracket, print-readiness investigation,
  agent toolchain, and the Sculta 0.6.0 upgrade
- [Architecture](docs/ARCHITECTURE.md)
- [Roadmap](docs/ROADMAP.md)
- [Decision records](docs/DECISIONS.md)
- [Agent guide](AGENTS.md)

## License

MIT, matching upstream Sculta 0.6.0.
