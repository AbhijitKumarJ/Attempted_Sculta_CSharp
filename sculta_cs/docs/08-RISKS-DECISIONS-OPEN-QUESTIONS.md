# 08 — Risks, decisions and open questions

## 1. Inherited decisions (carry forward from `forma_cs/docs/DECISIONS.md`)

ADR-001…026 remain in force after renaming, in particular:

- **ADR-009** — upstream Rust is the behavioral reference; now points at `../sculta-0.4.7` v0.4.7.
- **ADR-010/012/013/014** — documented intentional divergences (selector thresholds, contact classification, boolean repair, analytic mechanical primitives) must be **re-validated** against sculta's new boolean code before being kept.
- **ADR-017/018** — GLB normal/tangent behavior; re-check against the new GLB round-trip matrix (WP-10).
- **ADR-020/021/022/023** — repository field-name adaptations and assembly-metadata workarounds; keep but rename.
- **ADR-024** — 50 ms gate case is the single-bore flange, not the five-hole flange; keep.

New ADRs to write during migration: **ADR-027** hard rename & compatibility, **ADR-028** parity harness and golden corpus, **ADR-029** `Sculta.Cad` isolation, **ADR-030** boolean-approximation policy, **ADR-031** managed-WASM divergence.

## 2. Risk register

| Risk | P | I | Mitigation | Phase |
| --- | --- | --- | --- | --- |
| Rename misses an embedded string or binary brand contract | High | High | doc 04 exhaustive table + word-boundary grep + regenerate goldens + parser/writer changed together | M0 |
| Localized CSG changes topology vs golden corpus | High | High | keep whole-mesh fallback, WP-01 corpus, internal switch until parity proven | M2 |
| Certificates produce stale fast paths | Med | High | fingerprint-keyed invalidation; assert invariants identical with/without shortcut | M2 |
| `Sculta.Cad` scope overwhelms migration | High | High | sequence last, staged subset option (question 2), no core dependency | M6 |
| MCP token budget exceeds upstream ceiling (~1,000 vs <800 docs conflict) | Med | Med | measure C# schema, ≤1,000 gate, publish number, flag divergence | M5 |
| Managed .NET WASM cannot match ~0.8 MB Rust module | High | Med | document intentional divergence (ADR-031); keep opt-in | M5 |
| New JSON DTOs break NativeAOT | Med | High | add to `JsonSerializerContext` in same WP; local AOT publish smoke | all |
| Determinism regression from new hash/comprehension code | Med | High | fuzz + cross-process byte identity + ordered collections only | M3 |
| Import hardening (welding change) alters golden geometry | Med | Med | golden corpus + format matrix; update with documented reason | M4 |
| No automated CI (owner decision: no CI/CD reliance) | High | Med | **resolved:** mandatory local verification checklist per WP; parity harness still lands in M1; any `.github/` content is future reference only, never run or used as a gate | all |
| GPL-3.0-or-later obligations for redistributed archives | Low | High | carry license + notice in manifests | M7 |
| Doc benchmark numbers copied from Rust without C# measurement | Med | Low | policy: publish measured numbers only | M7 |

## 3. Open questions for the repository owner

**Owner decision log:** all recommendations in this plan were accepted. Q1 = A
(hard rename); Q2 = A with internal staging; Q3 = A (measure, local ≤1,000 gate);
Q4 = no CI/CD (resolved above); Q5 = goldens-only by default with optional live
differential when `SCULTA_RUST_BIN` exists; Q6 = A (API parity, not byte parity);
Q7 = mirror upstream addon versions; Q8 = documented npm names in docs/bridges,
no npm publish; Q9 = LSP/notebooks/goal-planner out of scope; Q10 = raise soak to
11,000 ops and publish measured timings. The headings below keep the rationale.

### Q1 — Compatibility policy **(DECIDED: hard rename)**

- **A.** Hard rename, no `Forma.*` shims, no `forma` dialect aliases, no `.forma` reader. Matches upstream exactly; smallest public surface.
- **B.** Transition release with internal-only alias recognition for `forma-pipe`/`forma-dsl` and a migration note.
- **Impact:** A changes `Dialect.parse_name`, CLI help and docs; B adds hidden behavior not present upstream (parity risk). Recommended: **A**.

### Q2 — `Sculta.Cad` scope **(DECIDED: full port, internally staged)**

- **A.** Full 6-module port + CLI + 6 MCP tools in M6 (WP-18/19).
- **B.** Staged: `step_import` + `fits` + `params` first; `nurbs`/`cnc_dfm`/`spatial` follow in a later release.
- **C.** Defer entire CAD addon; ship core-only Sculta.Net 0.4.7.
- **Impact:** A is largest single cost but matches target; B/C require documenting a deliberate gap. Recommended: **A with internal staging** (land modules in order 18a–18f, each green) so a time-box can stop cleanly.

### Q3 — MCP token budget **(DECIDED: measure, local gate ≤1,000)**

Upstream docs disagree: 721 (`llms.txt`), 723 (architecture/CONTRIBUTING), 789 (archived), ~900 (README/SKILL), ~1,000 (AGENTS.md + delta analysis). CONTRIBUTING states a non-negotiable `<800` ceiling.
- **A.** Measure C# schema; set **local** gate to ≤1,000 and publish exact number; treat `<800` as stretch.
- **B.** Enforce `<800` strictly even if that means trimming tool descriptions.
- **Impact:** B may break agent-facing grammar/budget parity; A may violate a contributor rule. Recommended: **A**, with an explicit ADR noting the upstream inconsistency.

### Q4 — CI/CD reliance — **RESOLVED by owner: none**

No GitHub Actions workflow is created, run or relied upon. All gates are local
commands (`dotnet build`, `dotnet test`, parity runner, AOT publish smoke; see
`07-TEST-AND-PARITY-STRATEGY.md` §6). The **parity harness itself still lands in
M1** — it is a local test project, not a CI job. A `.github/` folder may be added
later purely as future reference (e.g. example YAML in a markdown fenced block);
it must never be active or required for a phase gate.

### Q5 — Rust binary availability for differential testing **(non-blocking)** · recommended: **optional live mode**

Can a `sculta` 0.4.7 native binary (or Rust toolchain to build it) be made available at `SCULTA_RUST_BIN`? If not, M1 proceeds with embedded goldens extracted from the upstream repo and docs only; exact CLI-vs-Rust differential is skipped with a documented note.

### Q6 — WASM scope **(DECIDED: parity of API, not of bytes)**

- **A.** Keep `Sculta.Wasm` as opt-in managed surface with equivalent exports; document size/runtime divergence (ADR-031).
- **B.** Attempt zero-import byte-size parity — **not feasible** with .NET browser-WASM; not recommended.
- **Impact:** choose A.

### Q7 — Addon version stamps **(non-blocking)** · recommended: **mirror upstream**

`sculta-print` is v0.4.2 and `sculta-cad` is v0.1.0 in the Rust workspace. Mirror those versions in C# addon assemblies rather than forcing 0.4.7, to preserve parity. Confirm acceptable.

### Q8 — Package/npm identity **(non-blocking)**

Should C# deliverables advertise npm name `sculta-3d` and bin aliases `sculta`/`sculta-3d`/`sculta-mcp` for compatibility, or use .NET-native naming only (`Sculta.Net`, `sculta`)? Recommended: use the documented npm names in docs/bridge files where an equivalent surface exists, without publishing an npm package.

### Q9 — Scope confirmation: LSP / notebooks / goal planner **(non-blocking)**

Neither upstream nor C# has LSP or notebook execution; `examples/goal-planner` and `rigid-stack` are Python companion demos. Confirm these remain **out of scope** (recommended) or specify which examples to port.

### Q10 — Fuzz/soak budget **(non-blocking)**

Upstream reports 11,000 ops in 2.46 s; C# currently gates 10,000 ops at 50 ms for a single model. Confirm whether to raise the C# soak target to 11,000 ops and publish measured timings.

## 4. Sign-off checklist before implementation

- [x] Q1–Q10 decided — recommendations accepted (decision log above); **no CI/CD reliance**
- [ ] Q5 environment checked at M1 (`SCULTA_RUST_BIN` present → live differential; otherwise goldens-only)
- [x] Local verification commands recorded in `07-TEST-AND-PARITY-STRATEGY.md` §6
- [ ] This plan reviewed; `docs/README.md` status changed from **PLAN ONLY** to **IN PROGRESS**
- [ ] M0 branch created from current empty `sculta_cs` HEAD
