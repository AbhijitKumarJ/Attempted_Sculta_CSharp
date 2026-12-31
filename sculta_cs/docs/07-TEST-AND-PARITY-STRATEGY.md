# 07 — Test, parity and budget strategy

## 1. Test layers

| Layer | Project | Purpose |
| --- | --- | --- |
| Contract / unit | `Sculta.Primitives.Tests`, `Sculta.Kernel.Tests`, `Sculta.IO.Tests`, `Sculta.Language.Tests`, `Sculta.Application.Tests` | Deterministic value semantics, invariant math, parser/evaluator contracts, round-trips |
| Architecture | `Sculta.Architecture.Tests` | Acyclic layers, public-surface whitelist, no unordered DTOs, addon isolation |
| Behavior E2E | `Sculta.Cli.Tests`, `Sculta.Mcp.Tests`, `Sculta.Server.Tests`, `Sculta.Wasm.Tests`, `Sculta.Addons.Print.Tests`, `Sculta.Cad.Tests` | Exit codes, JSON-RPC framing, HTTP status/headers, JS hygiene, DFM/CAD workflows |
| Fuzz / determinism | `Sculta.Fuzz.Tests` | 10k-op soak chains, adversarial soundness, cross-thread byte identity, 50 ms gate |
| **Parity** | `Sculta.Parity.Tests` **[NEW]** | Golden observations + binary hashes vs upstream 0.4.7 corpus; optional live differential vs Rust `sculta` |
| Performance | `Sculta.Benchmarks` | 8-model CSG suite, 100-scene stress, latency/allocation reports |

All test projects use xUnit v3 on Microsoft.Testing.Platform (`dotnet test --solution …`).
No new test framework or NuGet package is introduced.

## 2. Golden corpus to port

| Corpus | Upstream source | Count | Used for |
| --- | --- | --- | --- |
| Canonical meshes | `assets/launch/*`, `bench/` | 12 | build + GLB/STEP/3MF/PNG/SVG golden bytes, watertight/NM=0 |
| CSG workloads | `bench/csg/*.sculta` | 8 | localized boolean parity + latency |
| Script fixtures | `tests/e2e/fixtures/*.sculta` | 22 | print DFM + general eval |
| Behavior tests | `tests/*.tear.ts` + `tests/native/` | ~99+9 | observation text, error messages, help, GLB attributes, MCP journal/roots |
| Rust integration tests | core 16 · lang 21 · cli 7 · mcp 1 · cad 2+1 | ~48 | port assertions into matching C# projects |
| New CLI flags | `sculta-cli/tests/*.rs` | 7 | inspect/profile/camera/nudge/help |
| CAD E2E | `sculta-cad/tests/cad_pipeline.rs` + Tear | 3 | STEP/NURBS/CNC/fits/params/probe |

Golden artifacts live under `tests/Sculta.Parity.Tests/Corpora/` as **text**
(`.sculta`, observation `.json`, expected metric `.json`) plus **hash manifests**
for binary outputs (SHA-256), not committed binaries unless small and essential.

**M1 status:** `Corpora/supported/` holds 9 baselines that pass strictly today;
`Corpora/golden/canonical-metrics.json` records their invariant tuples and
SHA-256 prefixes for glb/step/3mf/stl/png/svg, and
`Corpora/golden/upstream-csg-targets.json` preserves the Rust
`csg_bench_localized.json` "new" targets. `Corpora/pending/` holds the 8 upstream
CSG scripts and 22 print fixtures with an explicit reason per case
(`Corpora/pending.json`): 3 CSG scripts need `%` maths (WP-07), 5 need localized
CSG (WP-03), and the fixtures belong to print-addon parity (WP-17). The live
differential returns without assertions when `SCULTA_RUST_BIN` is unset — this
is a documented skip, not a failure.

## 3. Differential harness

`Sculta.Parity.Tests` operates in two modes:

1. **Offline (default):** read embedded golden observations/hashes. No Rust
   toolchain required. Any C# change that alters topology, volume, bounding
   box, genus, observation text, or exported bytes must update the golden in
   the same commit with a documented reason.
2. **Optional live (`SCULTA_RUST_BIN=/path/to/sculta`):** run the same script
   through the Rust 0.4.7 binary and the C# `sculta` CLI, then compare:
   - invariant tuple `(watertight, non_manifold_edges, boundary_edges, winding, nan_verts, degenerate_faces, signed_volume, surface_area, genus, verts, faces)`
   - observation text (normalised for line endings)
   - exported GLB SHA-256 (with both exporters writing identical brand strings)
   - exit code

The live mode is skipped (not failed) when the env var is absent, so local runs
stay self-contained. Document any intentional C# divergence in `docs/DECISIONS.md`.

## 4. Determinism protocol

Carry forward the four C# invariants (doc 00) and add target-specific checks:

- Run every geometry/export test twice in **separate processes** and once on a
  different thread; assert byte identity.
- No `Dictionary<,>` iteration in geometry/export/observation paths; use
  sorted/`BTreeMap`-equivalent structures and `EdgeKeyComparer`-style
  deterministic hashing.
- `CultureInfo.InvariantCulture` for every parse/format; no `object.GetHashCode()`
  ordering.
- `rand(i, seed)` must be SplitMix64 over IEEE-754 bits with `-0 → 0`; assert
  identical values across native/WASM and call orders.
- Normalise line endings (`\r\n` → `\n`) before observation-text comparison.

## 5. Budgets

| Budget | Target | Source / enforcement |
| --- | --- | --- |
| Core native footprint | keep AOT publish lean; addon binaries excluded | AOT publish smoke test |
| MCP tool schema | **≤1,000 `o200k` tokens** measured (stretch <800); exactly 4 tools | `Sculta.Mcp.Tests` gate |
| Print MCP schema | ≤400 tokens, 4 tools | `Sculta.Addons.Print.Tests` gate |
| CAD MCP schema | 6 tools, no core token cost | `Sculta.Cad.Tests` gate |
| Single-bore flange latency | <50 ms (`--gate-ms 50`) | `Sculta.Benchmarks` parity runner |
| 8-model CSG suite | no regression vs pre-M2 baseline | `Sculta.Benchmarks` |
| Import safety | 32 MiB / 200k faces / 4,096 instances / 16,384 node visits | `Sculta.IO.Tests` |
| Language limits | 512 range items · 8,192 comprehension steps · 2,048 macro calls · 16 macro depth · 128 parse levels · 512 placements/batch | `Sculta.Language.Tests` |
| Fuzz | 11,000 operations, 0 panics/NaNs, measured timing published | `Sculta.Fuzz.Tests` |

Upstream MCP token figures are inconsistent across docs (721 / 723 / 789 /
~900 / ~1,000). Treat the **measured C# value** as authoritative, publish it in
`README.md`, and enforce a **local** ≤1,000 gate in `Sculta.Mcp.Tests`
(doc 08, question 3).

## 6. Local verification only — no CI/CD

All gates above are executed **locally by the developer**, in this order. No
GitHub Actions workflow is created, triggered or relied upon; a `.github/`
folder, if added later, is non-executing future reference only (for example a
`README.md` holding sample YAML in a fenced block).

```bash
dotnet restore Sculta.slnx
dotnet build Sculta.slnx -c Release
dotnet test --solution Sculta.slnx -c Release
dotnet test --project tests/Sculta.Parity.Tests/Sculta.Parity.Tests.csproj -c Release
dotnet run -c Release --project benchmarks/Sculta.Benchmarks -- --parity --gate-ms 50
dotnet publish src/Sculta.Cli/Sculta.Cli.csproj -c Release -r linux-x64      # + Mcp, Server, Addons.Print, Cad
dotnet publish src/Sculta.Wasm/Sculta.Wasm.csproj -c Release -p:ScultaEnableWasm=true
grep -rniE '\bforma\b' --exclude-dir=.git --exclude-dir=bin --exclude-dir=obj \
  --exclude='0[0-8]-*.md' --exclude='README.md' .   # zero hits (plan docs exempt)
```

Each WP's definition of done is satisfied by running these commands locally and
recording the result in the WP/PR description. There is no automated pipeline
dependency.

## 7. Per-WP definition of done

- [ ] `dotnet build Sculta.slnx -c Release` green with warnings-as-errors
- [ ] `dotnet test --solution Sculta.slnx -c Release` green
- [ ] `Sculta.Architecture.Tests` updated if public surface or edges changed
- [ ] Golden corpus extended/updated with reason documented
- [ ] New DTOs registered in the relevant `JsonSerializerContext`
- [ ] AOT publish smoke test for any touched executable surface
- [ ] `docs/ROADMAP.md` checkbox and `README.md` status updated
- [ ] No unverified upstream benchmark numbers copied into C# docs
