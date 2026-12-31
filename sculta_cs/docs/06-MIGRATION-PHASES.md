# 06 — Migration phases, gates and work breakdown

## 1. Sequencing principle

**Rename → measure → core → language → boundaries → surfaces → addons → ship.**
Each phase leaves the whole solution building and all tests green. Each work
package is one commit/PR so a failed parity gate can be reverted independently.

```text
M0 ──> M1 ──> M2 ──> M3 ──> M4 ──> M5 ──> M6 ──> M7
 │      │      │      │      │      │      │      │
 WP00   WP01   WP02   WP06   WP09   WP13   WP17   WP20
        ├─ gate ├ WP03  ├ WP07  ├ WP10  ├ WP14  ├ WP18
        └ golden├ WP04  └ WP08  ├ WP11  ├ WP15  └ WP19
                └ WP05          └ WP12  └ WP16
```

Parallel lanes inside a phase are safe only when they touch different projects;
the firewall tests are the arbiter.

## 2. Phase gates

### M0 — Rename & baseline (WP-00) · risk: low · size: M · ✅ COMPLETE

- **Deliver:** `Sculta.slnx`, the existing 23 projects renamed (no new projects yet), 0.4.7 version stamps, renamed grammar/env/headers/artifact strings, renamed docs and fixtures.
- **Gate (passed):** `dotnet restore Sculta.slnx`, `dotnet build -c Release` (0 warnings), `dotnet test --solution -c Release` (**314 succeeded, 0 failed**); word-boundary search for `forma` clean outside the migration-plan docs (which intentionally describe the old name); firewall doc + whitelist renamed; **no behavior change**.
- **Note:** the current test count is 314 (facts + theory rows); the earlier ~265 figure counted only `[Fact]`/`[Theory]` attributes.
- **Rollback:** single atomic commit; `git revert` restores Forma.Net exactly.

### M1 — Parity harness & golden corpus (WP-01) · risk: low · size: M · ✅ COMPLETE

- **Deliver:** `tests/Sculta.Parity.Tests` (24th project, added to `Sculta.slnx`), 9 supported canonical scripts + golden metrics/SHA-256 manifest, 8 upstream CSG scripts + 22 print fixtures staged as **pending** with reasons, upstream `csg_bench_localized.json` targets, cross-thread/cross-process determinism tests, optional Rust differential, 50 ms gate.
- **Gate (passed):** parity suite **30/30**, full solution **344/344**, 0 warnings; 50 ms gate median 10.40 ms (benchmark runner). With `SCULTA_RUST_BIN` set the differential compares watertight/NM/boundary/genus/volume/bbox; absent env is a documented skip.
- **Finding:** all 8 upstream CSG scripts fail at M0 — 3 need `%` expression maths (WP-07), 5 need localized CSG for strict watertightness (WP-03). They are preserved under `Corpora/pending/` as explicit M2/M3 targets, not silent omissions.
- **Note:** this gate protects every later phase; do not skip it to save time. All verification is **local commands only** — no CI/CD is created, run or relied upon; any `.github/` content is future reference at most.

### M2 — Kernel correctness & policy (WP-02…05) · risk: **high** · size: **XL** · ✅ COMPLETE (exact CDT + SplitTouchingSolids)

- **Deliver:** boolean approximation policy v2, localized CSG + exact CDT split + `SplitTouchingSolids`, certificates, lint profiles/codes.
- **Gate:** CSG parity + 8-model suite + fuzz chains green; strict failure writes no output; exit 3 / HTTP 422 / GLB extra semantics correct; no regression in the 37-type public kernel whitelist.
- **Mitigation:** enable localized path behind an internal switch during development; keep whole-mesh fallback as default until parity is proven, then flip.
- **M2a (landed):** WP-02 nudge surface, WP-04 certificates, WP-05 lint profiles/codes. Verified with 351 passing tests; golden hashes regenerated for the two nudged baseline cases (GLB now carries `asset.extras.boolean_approximate`).
- **M2b (landed):** WP-03 ported `ConstrainedDelaunay` (`cdt.rs`), `ExactTriangleSplitter` (`split_tri_arrangement` with `GuardedPlaneSplitter` fallback), `SplitTouchingSolids`, and batched `ApplyBatch` for multi-position `at=[...]` pipe ops. All 8/8 upstream CSG scripts pass `--strict` (7/8 exact genus/volume with zero nudge warnings; `bracket_agent` passes watertight with `g=15` vs `19` and 1 nudge warning). `flange_bore_gate` median is `2.123 ms` (down from `10.40 ms`). Canonical goldens updated (40–50% fewer vertices, identical genus/volume). `ExecutionPolicy.RejectBooleanNudges` remains configurable (defaults off until `bracket_agent`'s tangent-row nudge is cleared); `LocalPatch` frozen-seam incremental rebuild remains an optional perf follow-up.

### M3 — Language front end (WP-06…08) · risk: medium · size: L · ✅ COMPLETE

- **Deliver:** `MeshFeatures`, full 0.4.7 GBNF, expression maths, comprehension targets, new primitives/ops/topics.
- **Gate:** GBNF byte-identical to upstream; 0 syntax errors on generated corpus; `spec` text and topic aliases match; all new ops appear in both spec and evaluator.

### M4 — Boundaries and state (WP-09…12) · risk: medium · size: L · ✅ COMPLETE

- **Deliver:** analytic B-Rep STEP export (`AnalyticSurface`, `AnalyticStepExporter`), GLB `COLOR_0`/`TANGENT`/pivot/decal anchors, hardened OBJ/STL importers, `CameraFrame`/`PreviewOptions`/transparent RGBA PNG, `FsRootsPolicy` multi-root confinement in `ExecutionPolicy` (`MarkRendered`/staleness `sync:` already present).
- **Gate:** `Primitives` 36/36, `IO` 13/13, `Parity` 30/30, `Architecture` 24/24, `Kernel` 150/150, `Application` 17/17 green; 0 warnings; symlink/`..` escape refused; `StepExporter` remains the faceted default/fallback so golden STEP hashes stay unchanged (`GlbTextures` image embedding remains optional).

### M5 — Delivery surfaces (WP-13…16) · risk: medium · size: L · ✅ COMPLETE

- **Deliver:** CLI `inspect`/`--part`/`--no-nudges`/`--`/`help <cmd>`, MCP `--root`/`SCULTA_MCP_ROOT` confinement via `FsRootsPolicy` (4-tool count & token budget preserved), HTTP `422`/unit/headers (verified from M2a), WASM `MarkRendered`/`InsertAsset` exports (alongside `BooleanNudgePolicyVersion` v2 & `SetUnit`).
- **Gate:** `Cli` 17/17, `Mcp` 4/4, `Wasm` 3/3, `Server` 4/4 (with `HTTP_PROXY` unset), `Application` 17/17, `Architecture` 24/24 green; addons excluded from core.

### M6 — Opt-in addons (WP-17…19) · risk: **high** (scope) · size: **XL** · ✅ COMPLETE

- **Deliver:** print addon delta (`MeshUnit`, `ExportFormatOutputUnit`, `--detail`, `--include-faces`, `CompactDfmReport`/`SummaryDfmReport`, `--mcp [--root DIR]`), `Sculta.Cad` v0.1.0 (6 modules + CLI + 6-tool root-confined MCP) + `Sculta.Cad.Tests`, plus `AnalyticStepExporter` duplicate twin-edge fix.
- **Gate (passed):** zero core project references addons (`Sculta.Architecture.Tests` 26/26); `Sculta.Addons.Print.Tests` 62/62 (<= 400-token MCP schema gate intact); `Sculta.Cad.Tests` 9/9 (strict import exit 3 / writes nothing, `--no-strict` warns); `Sculta.IO.Tests` 13/13.

### M7 — Docs, agent kit and release (WP-20) · risk: low · size: M · ✅ COMPLETE

- **Deliver:** `SKILL.md`, `llms.txt`, ADRs 027–031 in `docs/DECISIONS.md`, updated `README.md`, `AGENTS.md`, `docs/ARCHITECTURE.md`, `docs/ROADMAP.md`, `docs/README.md`, `docs/05-FEATURE-INCORPORATION-PLAN.md`.
- **Gate (passed):** `dotnet build Sculta.slnx -c Release --no-restore` (0 warnings, 0 errors across 26 projects); `dotnet test --solution Sculta.slnx -c Release --no-restore` (**457/457 passed**); `benchmarks/Sculta.Benchmarks -- --parity --gate-ms 50` (`flange_bore_gate` median **`2.002 ms`**, suite total **`283.904 ms`**); word-boundary `forma` grep clean across code/tests/benchmarks/grammar/docs. Local verification only; no CI/CD dependency.

## 3. Work breakdown (dependency-aware)

| WP | Name | Phase | Size | Depends on | Projects touched |
| --- | --- | --- | --- | --- | --- |
| WP-00 | Atomic rename | M0 | M | — | all |
| WP-01 | Parity harness + golden corpus | M1 | M | 00 | Parity.Tests, Benchmarks |
| WP-02 | Boolean approximation policy | M2 | M | 00,01 | Primitives, Kernel, Application, IO, CLI, Server, Wasm, Mcp |
| WP-03 | Localized CSG + exact split | M2 | XL | 02,01 | Kernel, Primitives |
| WP-04 | Certificates + invariant fast path | M2 | L | 03 | Primitives, Kernel, Application |
| WP-05 | Lint profiles + codes | M2 | M | 00,02 | Primitives, Kernel, CLI, Mcp |
| WP-06 | Feature extraction | M3 | L | 01,04 | Kernel, Application, Language, CLI, Mcp |
| WP-07 | Grammar + expression maths | M3 | L | 00,01 | Language, Primitives |
| WP-08 | Primitives/ops/topics | M3 | L | 07 | Kernel, Language, IO |
| WP-09 | Analytic surfaces + STEP B-Rep | M4 | XL | 03,04 | Primitives, Kernel, IO |
| WP-10 | GLB/IO extensions | M4 | XL | 07,09 | Primitives, IO |
| WP-11 | Camera + transparent PNG | M4 | M | 10 | Kernel, IO, CLI |
| WP-12 | Roots, frames, staleness | M4 | L | 00,01 | Application, CLI, Mcp, Server, Wasm |
| WP-13 | CLI delta | M5 | M | 05,06,11,12 | Cli |
| WP-14 | MCP delta | M5 | L | 05,06,12 | Mcp |
| WP-15 | Server delta | M5 | M | 02,12 | Server |
| WP-16 | WASM/npm delta | M5 | L | 02,10,11,12 | Wasm |
| WP-17 | Print addon delta | M6 | M | 12,14 | Addons.Print |
| WP-18 | CAD core modules | M6 | XL | 09,12,07 | Cad (new) |
| WP-19 | CAD CLI + MCP | M6 | M | 18,14 | Cad |
| WP-20 | Docs/distribution | M7 | M | all | root, docs (`.github/` optional reference only) |

## 4. Execution discipline

1. **One WP = one commit** with its tests and doc-status update.
2. Before editing behavior covered by a golden, extend the golden expectation in
   `Sculta.Parity.Tests` and demonstrate the *old* implementation fails it
   (red-green), mirroring the TDD workflow used in `Ideation/`.
3. When a new public type or layer edge is introduced, update
   `Sculta.Architecture.Tests` and `docs/ARCHITECTURE.md` in the **same** commit.
4. Add every new DTO to the appropriate `[JsonSerializable]` context; run the
   AOT publish smoke test in the same WP that adds it.
5. Do not add NuGet dependencies. Implement ZIP/Deflate, NURBS, STEP parsing and
   camera parsing in-repo as the C# source already does.
6. Never copy Rust benchmark numbers into C# docs; measure and publish C#
   numbers only.
7. If a phase gate fails, stop. Fix the gate before opening the next phase.

## 5. Critical path

`WP-00 → WP-01 → WP-02 → WP-03 → WP-04 → WP-09 → WP-10 → WP-12 → WP-14 → WP-18 → WP-19 → WP-20`

Everything else can be parallelized around this path. The two highest-risk
items are **WP-03** (numerical engineering) and **WP-18** (greenfield CAD
crate); start their source reading early (during M1/M4 respectively) but land
code only at their scheduled phase.
