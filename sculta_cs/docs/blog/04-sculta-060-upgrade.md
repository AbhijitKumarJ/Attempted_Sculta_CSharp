# Blog: upgrading to Sculta 0.6.0 — 20 formats, sheet metal, voxel FEM, and a roofless house

*December 2026 · Sculta.Net 0.6.0 (MIT)*

Sculta.Net started as a strict, double-precision C# 14 / .NET 10 port of
Sculta 0.4.7. With the **0.6.0** upgrade (7 phases, 30 projects, **514/514**
tests passing, 0 warnings, `flange_bore_gate` median **`1.980 ms`**), the
toolkit switched to **MIT** and grew from a single-kernel modeling CLI into a
full pure-managed engineering suite.

Every command and number below was captured from the published `0.6.0`
NativeAOT `linux-x64` binaries and real AOT `browser-wasm` bundle.

## 1. Seven NativeAOT binaries + real AOT WASM

Publishing all seven executables into `Apply/publish/` produces compact,
stripped native binaries with zero .NET runtime required:

| Artifact | Size | Highlight |
| --- | --- | --- |
| `sculta` | `12M` | `convert`, `ledger`, `doctor`, `--mode`, `Sculta-Pipe 0.6.0` |
| `sculta-mcp` | `5.1M` | `tools`, `prompts`, `resources`, `inline: false`, `mode` |
| `sculta-server` | `13M` | NativeAOT ASP.NET Core 10 HTTP API |
| `sculta-print` | `4.4M` | `FitCalibration` & 1-to-1 `MetrologyGate` |
| `sculta-cad` | `5.9M` | `AssemblyJoints`, `Workplanes`, `SketchConstraintSolver`, `TrimmedSolid` |
| `sculta-sheet` | `1.2M` | DIN 6935 bend math & layered R12 DXF unfold |
| `sculta-fem` | `1.1M` | H8 voxel linear-elastic static FEM (Jacobi-PCG) |
| `wasm/` (`dotnet.native.*.wasm`) | `11M` raw / `2.3M` `.br` | 19 assemblies AOT-compiled & IL-stripped, **`197.7 ms`** cold load in Node v24 |

Native C11 `fastlibjpeg` was intentionally skipped so PNG rendering remains
100% pure managed C# across NativeAOT and `browser-wasm`.

## 2. Check health and convert formats in one binary

```bash
Apply/publish/sculta doctor
```

```text
sculta doctor: ok (v0.6.0)
  SCULTA_MCP_ROOT: (unset)
  import formats:  18 (.glb, .gltf, .obj, .stl, .3mf, .ply, .off, .usda, .usdz, .dae, .amf, .x3d, .wrl, .fbx, .vox, .dxf, .svg, .blend)
  export formats:  21 (.glb, .gltf, .obj, .stl, .3mf, .ply, .off, .usda, .usdz, .dae, .amf, .x3d, .wrl, .vox, .dxf, .step, .stp, .svg, .png, .blend, .fbx)
```

Converting between formats uses zero external libraries:

```bash
cd Apply/four
../publish/sculta convert house.glb house.obj
../publish/sculta convert house.glb house.ply
```

```text
converted glb -> obj: 36 part(s), 926v/1492f, 48641 bytes (m)
converted glb -> ply: 36 part(s), 926v/1492f, 30718 bytes (m)
```

## 3. Measure agent token spend with `sculta ledger`

Running `sculta ledger` against the live `sculta-mcp` session journal for the
21-part chair (`Apply/two/session.jsonl`) splits spend into five buckets:

```bash
Apply/publish/sculta ledger Apply/two/session.jsonl
```

```text
ledger: records=3 errors=0 retries=0 images=1 total=5294 tok (largest=diagnostics_renders)
  skill_docs:           900
  script_source:        932
  retries_after_errors: 0
  diagnostics_renders:  3395
  exports:              67
```

Notice `diagnostics_renders` dominates — which is exactly why `0.6.0` added
`inline: false` to `eval` and `export` when an agent does not need the base64
PNG preview re-sent every turn.

## 4. Two new opt-in NativeAOT addons

```bash
Apply/publish/sculta-sheet bend 2 2 90 0.4
# BA=4.3982 OSSB=4.0000 BD=3.6018 Rn=2.8000

Apply/publish/sculta-fem materials | head -n 3
# alu6061    E=   68900MPa nu=0.330 yield= 276MPa  Aluminum 6061-T6
# steel1018  E=  205000MPa nu=0.290 yield= 370MPa  Mild Steel 1018
# steel304   E=  193000MPa nu=0.290 yield= 215MPa  Stainless Steel 304
```

Both addons live behind bidirectional architecture firewalls enforced by
`Sculta.Architecture.Tests`: they may reference core layers, and no core
assembly may ever reference them.

## 5. Stress-testing `0.6.0` with a 110-part roofless house cutaway

`Apply/four/house.sculta` models a complete `10,000 × 8,000 mm` (80 m²)
single-story 2-bedroom house plan without a roof — exterior walls with window
and door openings, interior partitions, L-shaped kitchen with island, dining set,
living room sofa/rug/TV, two furnished bedrooms, and a bathroom with a CSG-cut
hollow porcelain bathtub — plus `Sculta-Pipe 0.6.0` `assert` contracts:

```sculta
assert volume(foundation) > 15000000000, "foundation slab volume invalid"
assert volume(sofa_base) > 0 and volume(bed1_matt) > 0, "furniture missing"
assert size_x(foundation) == 10000 and size_y(foundation) == 8000, "house footprint mismatch"
```

Evaluation, strict invariant checking, craftsmanship linting, GLB/STEP/3MF
export, 1024 px studio renders, and third-angle SVG blueprint generation ran
cleanly in **`~8 ms`** per eval:

- **110/110** watertight manifold parts (`110` analytic B-Rep solids in `house.step`)
- **0** lint warnings after `--critique` caught an ajar bedroom door overlapping
  the study desk, the entry door overlapping the living floor, and thin floor
  slabs.

## 6. NativeAOT vs. real AOT `browser-wasm` byte parity

Syncing the `0.6.0` `browser-wasm` bundle into `Apply/three/` and evaluating
the same `table` and `chair` scripts in Node v24 (`210.7 ms` cold load)
produced byte-identical `glb`, `step`, `3mf`, and `svg` outputs:

| Model | GLB (B) | STEP (B) | 3MF (B) | SVG (B) |
| --- | --- | --- | --- | --- |
| `table` (13 parts) | `15,980` | `53,204` | `65,169` | `108,296` |
| `chair` (21 parts) | `24,376` | `68,410` | `81,959` | `136,944` |
