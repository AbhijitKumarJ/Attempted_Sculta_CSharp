# Sculta.Net migration & reimplementation plan

This folder contains the **planning documents** for creating `Sculta.Net` — a C# 14
/ .NET 10 reimplementation of `sculta-0.4.7` in this repository — by migrating the
existing C# port of `forma-0.4.5` (`../forma_cs`) forward to the renamed and
evolved upstream project.

> **Status: M0–M7 COMPLETE.** All 26 projects build with 0 warnings,
> **457/457** tests pass across 14 test assemblies, and `flange_bore_gate`
> median latency is **`2.002 ms`** (8-model suite total **`283.904 ms`**).
> M0 landed the atomic rename; M1 added `tests/Sculta.Parity.Tests`; M2 landed
> the boolean-approximation surface, lint profiles, mesh certificates, exact
> CDT arrangement split (`ConstrainedDelaunay`, `ExactTriangleSplitter`),
> `SplitTouchingSolids`, and batched `at=[...]` pipe boolean ops (8/8 upstream
> CSG scripts pass `--strict`, 7/8 zero nudges); M3 landed the 0.4.7 GBNF,
> expression maths, `MeshFeatures`, and WP-08 primitives/ops; M4 landed WP-09
> (`AnalyticSurface`/`AnalyticStepExporter`), WP-10 (GLB `COLOR_0`/`TANGENT`/
> pivot/decal anchors + OBJ/STL hardening), WP-11 (`CameraFrame`/
> `PreviewOptions`/RGBA PNG), and WP-12 (`FsRootsPolicy` in `ExecutionPolicy`);
> M5 landed WP-13 (CLI `inspect`, `--part`, `--no-nudges`, `--`, `help <cmd>`),
> WP-14 (MCP `--root`/`SCULTA_MCP_ROOT` via `FsRootsPolicy`, 4-tool budget
> preserved), WP-15 (`Sculta.Server` `422`/telemetry verified), and WP-16 (WASM
> `MarkRendered`/`InsertAsset` alongside `BooleanNudgePolicyVersion` v2 &
> `SetUnit`); M6 landed WP-17 (`sculta-print` delta: `MeshUnit`,
> `ExportFormatOutputUnit`, `--detail`, `--include-faces`, `--mcp [--root DIR]`),
> WP-18/WP-19 (opt-in `Sculta.Cad` v0.1.0 with STEP AP203/214/242 import &
> inspect, NURBS/Coons, 6-check CNC DFM, ISO 286 fits & M2..M12 hardware,
> parametric schemas, spatial probe & Named Spots, CLI + 6-tool root-confined
> MCP), and fixed duplicate twin half-edges in `AnalyticStepExporter`; M7 landed
> `SKILL.md`, `llms.txt`, ADR-027–031, updated docs, and local verification.
> Optional follow-ups: `LocalPatch`, `GlbTextures`, `StepExporter` analytic
> default switch, and `bracket_agent` tangent-row nudge cleanup.
> Product docs: [`INDEX.md`](INDEX.md).

## Source material

| Role | Path | Notes |
| --- | --- | --- |
| Old upstream (behavioral reference for the C# port) | `../forma-0.4.5` | Rust, v0.4.5, single squashed commit |
| Existing C# port (migration source) | `../forma_cs` | `Forma.Net`, C# 14 / .NET 10, Phases 1–6C complete |
| New upstream (target) | `../sculta-0.4.7` | Rust, v0.4.7, project renamed to Sculta |
| Target repository | `.` (`sculta_cs`) | M0 rename baseline applied; M1–M7 pending |

`../forma_cs`, `../sculta-0.4.7` and this repository are separate git snapshots
with no shared commit history, so the delta is derived by **file-level
comparison and documentation analysis**, not by `git log`.

## Document map

| # | Document | Purpose |
| --- | --- | --- |
| 00 | [`00-EXECUTIVE-SUMMARY.md`](00-EXECUTIVE-SUMMARY.md) | One-page decision brief: goal, findings, strategy, phases, risks, decisions needed |
| 01 | [`01-SOURCE-ANALYSIS.md`](01-SOURCE-ANALYSIS.md) | What exists in each tree; current C# architecture and phase status; analysis method |
| 02 | [`02-DELTA-INVENTORY.md`](02-DELTA-INVENTORY.md) | Itemized forma 0.4.5 → sculta 0.4.7 changes and the C# disposition of each |
| 03 | [`03-TARGET-ARCHITECTURE.md`](03-TARGET-ARCHITECTURE.md) | Proposed `Sculta.Net` solution, projects, layers, namespaces and guardrails |
| 04 | [`04-RENAME-MAPPING.md`](04-RENAME-MAPPING.md) | Exhaustive Forma → Sculta rename surface and compatibility policy |
| 05 | [`05-FEATURE-INCORPORATION-PLAN.md`](05-FEATURE-INCORPORATION-PLAN.md) | Per-feature work packages: Rust source → C# target → tests → acceptance |
| 06 | [`06-MIGRATION-PHASES.md`](06-MIGRATION-PHASES.md) | Ordered execution phases, gates, exit criteria and WBS |
| 07 | [`07-TEST-AND-PARITY-STRATEGY.md`](07-TEST-AND-PARITY-STRATEGY.md) | Parity harness, golden corpus, determinism, token/size/latency budgets |
| 08 | [`08-RISKS-DECISIONS-OPEN-QUESTIONS.md`](08-RISKS-DECISIONS-OPEN-QUESTIONS.md) | Risks, unresolved choices, and questions for the repository owner |

## How to read

1. Start with **00** for the decision and **02** for *what actually changed*.
2. Use **03** and **04** as the design contract before touching any file.
3. Execute work packages from **05** in the order given by **06**.
4. Treat **07** as the definition of "done" for every package.
5. Resolve the questions in **08** before starting phases that depend on them.

## Conventions used in these documents

- `Must` / `Should` / `May` are normative for the implementation.
- "Rust ref" means files under `../sculta-0.4.7` (the authoritative target).
- "C# source" means files under `../forma_cs` (the code to be migrated).
- Paths beginning with `src/`, `tests/`, `crates/` are relative to their tree.
- A work package labelled **[NEW]** has no equivalent in the C# source;
  **[EXTEND]** means the C# source has a partial implementation; **[RENAME]**
  means only naming/branding changes are required.
