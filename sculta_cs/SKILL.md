---
name: sculta-net
description: Create, modify, inspect, lint, render, convert, and export watertight 3D polyhedral models using Sculta.Net (C# 14 / .NET 10 NativeAOT port of Sculta 0.6.0, MIT). Supports Sculta-Pipe scripts, universal 20-format conversion, CLI (`convert`/`ledger`/`doctor`), 4-tool MCP (`prompts`/`resources`), HTTP server, opt-in browser WASM, `sculta-print`, `sculta-cad`, `sculta-sheet`, and `sculta-fem`.
---

# Sculta.Net — Headless 3D Modeling Skill

`Sculta.Net` is a deterministic, double-precision, pure-C# 14 / .NET 10 port of **Sculta 0.6.0** (`MIT`) built for AI agents. It evaluates declarative `Sculta-Pipe` scripts into strict, watertight polyhedral solids with zero GPU required, full NativeAOT compatibility, and source-generated JSON serialization.

## 1. Choose Your Interface

### Option A — Core MCP Server (`sculta-mcp`, 4 tools)
Run the stdio JSON-RPC 2.0 MCP server (pass `--root DIR` or set `SCULTA_MCP_ROOT=DIR[:DIR]` to confine all file reads/writes):
```bash
dotnet run --project src/Sculta.Mcp/Sculta.Mcp.csproj -c Release -- --root /path/to/workdir
```
Tools:
- `eval` — Evaluate transactional `Sculta-Pipe` code (`strict: true` rolls back non-manifold edits); supports `out: [...]` fused render/export.
- `inspect` — Read scene invariants, drill into a part (`part: "name"`), run craftsmanship lint (`lint: true`), or load topic specs (`topic: "deform"|"curves"|"uv"|"remesh"|"scene"`).
- `tx` — Copy-on-write state control: `checkpoint`, `rollback`, `undo`, `reset`.
- `export` — Export to `.glb`, `.step`, `.3mf`, `.stl`, `.obj`, `.svg`, or `.png`; supports `paths: [...]` batching, `scene: true`, and `view`.

### Option B — Core CLI (`sculta`)
```bash
dotnet run --project src/Sculta.Cli/Sculta.Cli.csproj -c Release -- spec
dotnet run --project src/Sculta.Cli/Sculta.Cli.csproj -c Release -- spec --topic deform
dotnet run --project src/Sculta.Cli/Sculta.Cli.csproj -c Release -- spec --gbnf
dotnet run --project src/Sculta.Cli/Sculta.Cli.csproj -c Release -- help eval
dotnet run --project src/Sculta.Cli/Sculta.Cli.csproj -c Release -- inspect part.glb --json
dotnet run --project src/Sculta.Cli/Sculta.Cli.csproj -c Release -- eval --strict --no-nudges --critique --scene \
  --out scene.glb --render preview.png --draw blueprint.svg script.sculta
```

Exit codes: `0` success, `1` runtime/parse/IO error, `2` usage/argument error, `3` strict invariant/nudge failure.

### Option C — Opt-In Addons (zero core overhead)
- **3D Printing (`sculta-print`):** 18 printers, 9 materials, 6 heat-set inserts, 9 DFM checks, auto-orientation, 5-slot heatmap PNG, Deflate multi-color `.3mf`, millimeter `.step`, `--detail summary|compact|full`, `--include-faces`, and 4-tool `--mcp [--root DIR]`.
  ```bash
  dotnet run --project src/Sculta.Addons.Print/Sculta.Addons.Print.csproj -c Release -- check part.sculta --printer bambu_p1s --json --detail summary
  dotnet run --project src/Sculta.Addons.Print/Sculta.Addons.Print.csproj -c Release -- export part.sculta --out part.3mf --orient --json
  ```
- **Mechanical CAD (`sculta-cad` v0.1.0):** ISO 10303-21 STEP AP203/214/242 inspection & analytic import, rational NURBS evaluation/Coons patches, 6-check CNC DFM (`3axis`/`5axis`/`lathe` × `alu6061`/`steel304`/`brass360`/`delrin`), ISO 286-1/2 fits (`1..500 mm`, `IT5..IT11`), M2..M12 metric hardware table, parametric slider schemas (`# [min..max, step=s] unit: Label`), spatial surface probing & Named Spot anchors, and 6-tool `--mcp [--root DIR]`.
  ```bash
  dotnet run --project src/Sculta.Cad/Sculta.Cad.csproj -c Release -- inspect-step assembly.step --json
  dotnet run --project src/Sculta.Cad/Sculta.Cad.csproj -c Release -- import-step assembly.step --out preview.png --view quad
  dotnet run --project src/Sculta.Cad/Sculta.Cad.csproj -c Release -- cnc-check bracket.sculta --machine 3axis --material alu6061
  dotnet run --project src/Sculta.Cad/Sculta.Cad.csproj -c Release -- fit 20 H7 g6 --json
  dotnet run --project src/Sculta.Cad/Sculta.Cad.csproj -c Release -- hardware M4 --json
  dotnet run --project src/Sculta.Cad/Sculta.Cad.csproj -c Release -- params flange.sculta --set width=80 --out flange_v2.step
  dotnet run --project src/Sculta.Cad/Sculta.Cad.csproj -c Release -- probe bracket.sculta --point 7.9,0,0 --json
  ```

## 2. Modeling Workflow & Quick Reference

1. **Declare units upfront:** `units("mm")` (`m|cm|mm|um|in|ft`, default `m`). `.glb`/`.gltf` exports scale to meters per glTF 2.0 spec; `.3mf`/`.step` carry declared units.
2. **Batch multi-hole cuts:** `plate | cut(cyl(r, h), at=[(x1,y1,z), (x2,y2,z), ...])` routes through `ApplyBatch` for cleaner, faster CSG.
3. **Keep scenes clean:** prefix temporary helpers with `_` (`_hole = ...`). Use `--scene` / `scene: true` to export all named parts together.
4. **Through-cuts & overlaps:** make cutters taller than the target solid; overlap `add()` unions slightly instead of kissing coplanar zero-thickness faces.
5. **Bevel before shell:** apply `bevel(vertical, w)` before `shell(t)` so inner and outer walls remain uniform.
6. **Selectors:** faces (`top`, `bottom`, `sides`, `all`), edges (`vertical`, `top_rim`, `bottom_rim`, `outer_rim`, `sharp`, `seam`, `between`, `all`).
7. **0.4.7 primitives & render ops:** `icosphere(r, subdiv=1)`, `vcolor(color=(r,g,b))`, `tangents()`, `pivot("base")`, `decal_anchor(...)`, `group("path")`, `inst(...)`.
8. **0.6.0 additions:** `rect2d`/`circle2d`/`ellipse2d`/`slot2d`/`regpoly2d` + `fillet2d`/`chamfer2d`/`offset2d`/`union2d`/`cut2d`/`intersect2d`/`extrude2d`, `smooth_add`/`scut`/`sintersect`, `repair()`, `deform("shear")`, `assert` contracts, `patterns`/`stdlib`/`limits` spec topics, CLI `convert`/`ledger`/`doctor`/`--mode`, MCP `prompts/*`/`resources/*`/`inline`/`mode`, plus opt-in `sculta-sheet` and `sculta-fem` NativeAOT binaries.

## 3. Security & Confinement

When running MCP servers (`sculta-mcp`, `sculta-print --mcp`, `sculta-cad --mcp`) with untrusted inputs, always supply `--root DIR` (repeatable) or set `SCULTA_MCP_ROOT=DIR[:DIR]`. Every path is canonicalized through symlinks and `..` via `FsRootsPolicy` before reading or writing; invalid roots fail closed with exit code `2`.

## License

MIT.
