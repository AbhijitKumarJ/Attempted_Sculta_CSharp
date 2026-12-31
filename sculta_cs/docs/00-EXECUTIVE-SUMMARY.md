# 00 — Executive summary

## Goal

Create `Sculta.Net`: a **C# 14 / .NET 10 reimplementation of `sculta-0.4.7`** in
this repository by migrating the existing, complete C# port of `forma-0.4.5`
(`../forma_cs`) to the renamed and evolved upstream project. Deliver a managed,
NativeAOT-ready, zero-third-party-dependency port that is behaviorally parity
with the Rust `sculta` workspace at v0.4.7 — not an interop wrapper.

## What we found

| Fact | Implication |
| --- | --- |
| `../forma_cs` is **complete through Phase 6C** (23 projects, ~265 tests, 26 ADRs, all checkboxes ticked) | This is a **rebase + rename + delta port**, not a greenfield port. Preserve its architecture and guardrails. |
| Its layering is strict and **enforced by `Forma.Architecture.Tests`** (37-type public kernel whitelist, banned edges) | Rename must update the firewall *and* `docs/ARCHITECTURE.md` together; new projects need new firewall rules in the same commit. |
| Upstream was renamed `forma` → `sculta` and advanced `0.4.5` → `0.4.7` | Requires an exhaustive rename surface (namespaces, binaries, env vars, headers, GBNF, dialect aliases, `.forma` → `.sculta`, embedded brand strings, version literals). |
| `sculta-0.4.7` adds an **eighth crate, `sculta-cad`**, entirely absent from forma and from C# | Largest **[NEW]** work package: STEP import, NURBS, CNC DFM, ISO 286 fits, parametric schemas, surface probing, CLI + 6-tool MCP. |
| Sculta documents **localized CSG** (`LocalPatch`), exact CDT split, self-intersection/manifold certificates, compact rebuilt faces | Performance/correctness **[EXTEND]** in `CsgBooleanEngine` + `MeshInvariantsVerifier`; must be gated by CSG parity + benchmark suites. |
| Language surfaces gained `//`, `%`, arbitrary/target-list comprehensions, `rand`, `len`, `sum`, `pow`, `clamp`, `floor/ceil/round`, `icosphere`, `extrude2d`, `tangents`, `vcolor`, `decal_anchor`, `pivot`, group frames, `load_scene`, extended materials | **[EXTEND]** in `Sculta.Language`, `Sculta.Kernel`, `Sculta.IO`, `Sculta.Application`. |
| MCP added `--root`/`SCULTA_MCP_ROOT` path sandboxing (all three servers), staleness `sync:`, fused `eval(out=[])`, batched `export(paths=[])` | Fused/batched/journal already exist in C#; **[EXTEND]** = root sandboxing + renamed error/lint code + token-budget revalidation. |
| CLI gained `lint`, `--profile`, `--camera`, `--pivot`, `--smooth`, spec topic `normals`, `--critique` | C# CLI already has `lint`/`--critique`; **[EXTEND]** = new flags + `SCULTA_BOOLEAN_APPROXIMATE` + exit-code semantics. |
| Print addon reached Tier 1 (18 profiles, 9 materials, 6 inserts, 9 checks, heatmaps, 3MF/STEP, MCP) | C# `Forma.Addons.Print` already matches this scope; **[RENAME + VERIFY]** only. |
| No LSP exists in either upstream or C# | Explicitly **out of scope** unless requested. |

## Strategy

1. **Preserve the proven shape.** Keep the 6-layer architecture, immutable
   `PolyMesh`, O(1) copy-on-write snapshots, deterministic `double` math,
   AOT/source-generated JSON, and the architecture firewall. Rename them, do
   not redesign them.
2. **Rename first, delta second (M0).** A single mechanical commit flips
   `Forma.*` → `Sculta.*`, binaries `forma*` → `sculta*`, version `0.4.5` →
   `0.4.7`, dialect/grammar/extension/env/header/artifact strings, and adds
   `Sculta.slnx`. This creates a *clean baseline* against which the Rust delta
   can be measured. No behavior change.
3. **Lock parity before and after each change (M1).** Port the Rust golden
   corpus and parity harnesses (`csg_parity.py`, `stress_matrix_100`, fuzz,
   GLB byte determinism) into C# so every subsequent work package is
   measurable.
4. **Incorporate the delta in dependency order (M2–M5).** Kernel/CSG →
   language/grammar → IO/rendering → application/delivery surfaces →
   `Sculta.Cad` addon. Each package lands with tests and a parity gate.
5. **Finish with distribution and docs (M6).** Agent artifacts (`AGENTS.md`,
   `SKILL.md`, `llms.txt`), Docker/native publish, WASM entry points.

## Proposed phases (detail in `06-MIGRATION-PHASES.md`)

| Phase | Name | Exit gate |
| --- | --- | --- |
| **M0** | Rename & baseline | `Sculta.slnx` builds, all renamed tests green, zero `Forma`/`forma` literals in tracked source (except documented compat shims) |
| **M1** | Parity harness & golden corpus | Rust-vs-C# golden corpus runs; GLB/STEP/3MF byte identity; fuzz + 50 ms latency gate green |
| **M2** | Kernel & CSG delta | Localized patching, exact split, certificates; CSG parity suite green, no regression in 8-model suite |
| **M3** | Language & spec delta | GBNF/spec parity, new operators and comprehension semantics, topic `normals`, 0 syntax-error corpus |
| **M4** | IO, rendering, application delta | Extended materials, vertex colors/tangents, group frames, `--camera` render, pinned pivots; round-trip matrix green |
| **M5** | Delivery surfaces delta | CLI flags, MCP root sandboxing + token budget, server headers, WASM bridge entry points |
| **M6** | `Sculta.Cad` addon + distribution | 6 CAD modules, CLI + 6 MCP tools, firewall isolation (core unchanged), CAD E2E suite |
| **M7** | Docs, agent kit & release | `SKILL.md`/`llms.txt`/`AGENTS.md`, Docker, native/AOT smoke, final full-suite green |

> M6 is deliberately last: `sculta-cad` is opt-in and must add **zero** weight
> to core, mirroring the upstream `default-members` firewall.

## Non-negotiable invariants (carried forward)

1. **Double precision.** All geometry uses `double`; `PolyMesh` immutable once frozen.
2. **Determinism.** No unordered hash iteration in geometry/export/observation;
   invariant culture everywhere; no `object.GetHashCode()` ordering keys.
3. **O(1) copy-on-write.** Snapshots share immutable meshes by reference.
4. **Strict layer isolation.** Enforced by `Sculta.Architecture.Tests`, not convention.
5. **AOT-safe.** No reflection/dynamic code; every JSON type registered in a `JsonSerializerContext`.
6. **Public surface is a budget.** New public types require a reason; workers stay `internal`.

## Top risks

- **Scope of `Sculta.Cad`** (~7 Rust modules incl. STEP parser and NURBS) — largest single cost; mitigate by sequencing it last and reusing existing kernel/application facades.
- **Performance parity.** Rust's localized CSG and certificates are numerical-engineering changes; C# must be validated by the same parity corpora, not by intuition.
- **Token/size budgets.** MCP schema (900 `o200k` tokens) and core surface must not grow with addons.
- **Exported brand strings are wire contracts** (`asset.extras.forma_yup`, STEP/STL generator strings) — rename must be coordinated with importer readers and golden artifacts.
- **Determinism across native/WASM.** Existing ADR-017/018 divergences must be re-checked against sculta's GLB round-trip matrix.

## Decisions needed from the repository owner

See `08-RISKS-DECISIONS-OPEN-QUESTIONS.md`. The blocking ones are:

1. **Compatibility policy** — hard rename (recommended) vs. keeping `Forma.*` shims/`forma` aliases for one release?
2. **Scope of M6** — full `Sculta.Cad` port now, or a staged subset (STEP import + fits first)?
3. **MCP token budget** — measure and gate at ≤1,000 (recommended), or enforce the stated `<800` ceiling?

**Resolved by owner:** no CI/CD reliance. All verification is local (`dotnet build`,
`dotnet test`, parity runner, AOT publish smoke). A `.github/` folder may be added
later purely as non-executing future reference; it is never a gate and no
workflow is run. All other recommendations were accepted: hard rename; full but
internally staged `Sculta.Cad`; measured MCP schema with local ≤1,000 gate;
API-level WASM parity (not byte size); goldens-only parity by default with
optional live Rust differential; LSP/notebooks/goal-planner out of scope; soak
target 11,000 ops. See the decision log in doc 08.

## Definition of done

`dotnet build Sculta.slnx -c Release` and
`dotnet test --solution Sculta.slnx -c Release` are green; the Rust-vs-C#
parity corpora pass; MCP/CLI token and latency budgets hold; `Sculta.Cad`
adds zero core dependencies; all docs and agent artifacts describe Sculta 0.4.7.
