# Sculta.Net User Manual

This manual is for people who want to build, inspect, convert, render, and
print parts with the `sculta` suite (`sculta`, `sculta-mcp`, `sculta-server`,
`sculta-print`, `sculta-cad`, `sculta-sheet`, `sculta-fem`). Historical sample
transcripts below were captured from the 0.4.7 binaries; version headers now
print `0.6.0` (MIT license) and the **What's New in 0.6.0** section below covers
every new command and addon.

If you are looking for the internals, see [Architecture](ARCHITECTURE.md),
[Roadmap](ROADMAP.md), and [Decision records](DECISIONS.md).

## What you get

| Binary | What it does |
| --- | --- |
| `sculta` | Evaluates Sculta-Pipe scripts, converts across 20 formats, analyzes MCP token ledgers, checks health (`doctor`), exports meshes, renders previews, draws blueprints, and prints specs. |
| `sculta-mcp` | 4-tool stdio JSON-RPC 2.0 MCP server (`eval`, `inspect`, `tx`, `export`) with `prompts/*`, `resources/*`, `inline`, and `mode`. |
| `sculta-server` | ASP.NET Core 10 NativeAOT HTTP microservice (`/health`, `/spec`, `/v1/eval`, `/v1/process`). |
| `sculta-print` | Audits parts against real printer/material profiles, calibrated fit allowances, 1-to-1 metrology gates, auto-orientation, DFM heatmaps, and slicer-ready `.3mf`, `.step`, `.stl`, `.obj`, and `.glb`. |
| `sculta-cad` | STEP inspection & import, NURBS/Coons patches, CNC DFM, ISO 286 fits, assembly joints, workplanes, 2D constraint solver, and trimmed solids. |
| `sculta-sheet` | Opt-in DIN 6935 sheet-metal bend math and layered AutoCAD R12 DXF flat-pattern unfold (`CUT`, `HOLE`, `BEND_UP`, `BEND_DOWN`). |
| `sculta-fem` | Opt-in lightweight H8 voxel linear-elastic static FEM stress & deflection solver (Jacobi-PCG). |

## What's New in 0.6.0

- **License:** updated from `GPL-3.0-or-later` to **`MIT`** to match upstream Sculta 0.6.0.
- **Sculta-Pipe 0.6.0:** comparisons (`== != < <= > >=`), logical operators (`and`/`or`/`not`), ternaries, `assert expr [, msg]`, nested/filtered comprehensions, 2D sketch ops (`rect2d`, `circle2d`, `ellipse2d`, `slot2d`, `regpoly2d`, `fillet2d`, `chamfer2d`, `offset2d`, `union2d`, `cut2d`, `intersect2d`, `extrude2d`), SDF smooth booleans (`smooth_add`, `scut`, `sintersect`), `repair()`, `deform("shear")`, and spatial/kinematic contracts.
- **Universal converter (`sculta convert`):** pure-C# conversion across GLB, glTF (embedded data URI), OBJ, STL, 3MF (read & write), PLY (ASCII & binary), OFF, USDA, USDZ, DAE, AMF, X3D, WRL, VOX (MagicaVoxel v150), DXF (`3DFACE` write / 2D profile extrude read), SVG (blueprint write / 2D profile extrude read), STEP, and PNG with unit scaling, Y-up ↔ Z-up rotation, `--merge`, and `--repair`.
- **CLI diagnostics:** `sculta doctor [--json]`, `sculta ledger [--json] [session.jsonl|-]` (5-bucket token accounting), `--mode shaded|section|wire|scale`, and new `spec` topics (`patterns`, `stdlib`, `limits`).
- **MCP & WASM:** `sculta-mcp` adds `prompts/list`, `prompts/get`, `resources/list`, `resources/read`, `inline: false`, and `mode`. `Sculta.Wasm` adds `LintWithProfile` (`0..3`, including `visual`), `ExportPartMode`, and `ExportSceneMode`.
- **New addons:** `sculta-sheet` (`bend`, `materials`) and `sculta-fem` (`materials`).

The tools are deterministic: the same script, options, and binary produce the
same mesh, the same measurements, and byte-identical PNG/3MF output on every
run. They do not need a GPU, a browser, or a slicer to run.

## 1. Build and first run

You need the .NET 10 SDK pinned by `global.json` (10.0.115 or newer).

```bash
dotnet build Sculta.slnx -c Release
```

Run from source during development:

```bash
dotnet run --project src/Sculta.Cli/Sculta.Cli.csproj -c Release -- --version
dotnet run --project src/Sculta.Addons.Print/Sculta.Addons.Print.csproj -c Release -- --version
```

Expected output:

```text
sculta 0.6.0
sculta-print 0.6.0
```

For a native, self-contained binary, publish once and put the result on your
`PATH`:

```bash
dotnet publish src/Sculta.Cli/Sculta.Cli.csproj -c Release -r linux-x64
dotnet publish src/Sculta.Addons.Print/Sculta.Addons.Print.csproj -c Release -r linux-x64
```

The binaries land in `src/Sculta.Cli/bin/Release/net10.0/linux-x64/publish/` and
`src/Sculta.Addons.Print/bin/Release/net10.0/linux-x64/publish/`. The rest of
this manual assumes `sculta` and `sculta-print` are on your `PATH`; replace them
with `dotnet run --project ... --` if you prefer.

Typing `sculta` with no arguments prints the command summary:

```text
sculta 0.4.7 — headless 3D polyhedral modeling engine for AI agents

USAGE:
  sculta eval [--scene] [--out FILE] [--render PNG] [--view VIEW] [--size 512] ...
  sculta lint ...
  sculta render ...
  sculta draw ...
  sculta spec ...
  sculta version | --version | -V
```

`sculta-print --help` prints the four print commands and `--mcp`.

## 2. Five-minute tour: a 60 x 40 x 12 mm bracket

Create `bracket.sculta`:

```sculta
bracket = box(60, 40, 12, z0=0)
  | bevel(vertical, 4, segs=2)
  | cut(cyl(5, 30, segs=20))
```

This is a 60 x 40 x 12 mm plate, sitting on the build plate (`z0=0`), with a
4 mm vertical bevel and a 10 mm diameter through-hole.

Evaluate it:

```bash
sculta eval bracket.sculta --unit mm
```

What you see:

```text
OK [192.9ms] parts=1 unit=mm
  bracket: V=209 F=418 WT=ok NM=0 B=0 g=1 vol=27648.0070 size=(60.000,40.000,12.000) bbox=[(-30.000,-20.000,0.000)..(30.000,20.000,12.000)] tags={bevel:25,bottom:122,hole:144,side:144,top:127}
```

Read the line from left to right:

| Field | Meaning |
| --- | --- |
| `OK` | The script evaluated successfully. |
| `192.9ms` | Wall-clock evaluation time; this is informational. |
| `parts=1` | The scene contains one named part. |
| `unit=mm` | Coordinates are interpreted as millimeters. |
| `V=209` | 209 vertices. |
| `F=418` | 418 polygon faces. |
| `WT=ok` | The part is watertight. |
| `NM=0` | Zero non-manifold edges. |
| `B=0` | Zero boundary edges. |
| `g=1` | Genus 1, i.e. one through-hole. |
| `vol=27648.0070` | Volume in the active unit cubed (mm³ here). |
| `size=(60.000,40.000,12.000)` | Bounding-box size. |
| `bbox=[...]` | Bounding-box minimum and maximum. |
| `tags={...}` | Semantic face groups created by the operations. |

The tags are how later operations select geometry. Here the bevel created 25
`bevel` faces, the hole created 144 `hole` faces, and the original box keeps
`top`, `bottom`, and `side` tags.

If you want machine-readable output, add `--json`. It contains the same facts
plus per-part detail:

```json
{
  "ok": true,
  "elapsed_ms": 203.93,
  "revision": 2,
  "parts": {
    "bracket": {
      "verts": 209,
      "faces": 418,
      "watertight": true,
      "genus": 1,
      "signed_volume": 27648.007024826464,
      "size": [60, 40, 12],
      "tags": { "bevel": 25, "bottom": 122, "hole": 144, "side": 144, "top": 127 }
    }
  },
  "text": "OK [203.9ms] parts=1 unit=mm ..."
}
```

(Trimmed for readability; the real response also includes edge counts, Euler
characteristic, surface area, winding checks, and warnings.)

### Look at the part

Render the default four-view studio preview:

```bash
sculta render bracket.sculta --unit mm --size 512 --out bracket-preview.png
```

The command prints the usual observation line, then writes a 512 x 512 PNG.
Open it and you get four labelled panels: `FRONT (+Y)`, `RIGHT (-X)`,
`TOP (-Z)`, and `ISO 3/4`.

![Four-view studio preview of the bracket](assets/sculta-bracket-preview.png)

The preview is a shaded solid, not a wireframe; the through-hole and bevel are
visible in the top and isometric panels. The `quad` view is the default. Use
`--view front`, `back`, `right`, `left`, `top`, or `iso` when you want a single
panel.

### Get a drawing

```bash
sculta draw bracket.sculta --unit mm --out bracket-blueprint.svg
```

This writes a 1200 x 900 third-angle orthographic sheet. It includes labelled
top/front/right views, an isometric panel, dimension lines, the part name, the
unit, volume, bounding box, and a watertight/topology title block.

![Third-angle blueprint of the bracket](assets/sculta-bracket-blueprint.png)

The SVG is vector output, so it stays sharp when printed or converted to PDF.
The generated file is also available at
[`assets/sculta-bracket-blueprint.svg`](assets/sculta-bracket-blueprint.svg).

### Export a mesh

```bash
sculta eval bracket.sculta --unit mm --out bracket.step
sculta eval bracket.sculta --unit mm --out bracket.3mf
sculta eval bracket.sculta --unit mm --out bracket.glb
```

All three commands print the observation line and create the file. The
`sculta` CLI supports `.glb`, `.step`/`.stp`, `.3mf`, `.stl`, and `.obj`. Use
`--scene` when a script has multiple named parts and you want all of them in
one export; without it, `sculta` exports only the last-modified part and warns
you on stderr.

## 3. The language in one page

A script is a sequence of assignments. The right-hand side is an expression:
a primitive followed by zero or more `|` operations.

```sculta
part = box(40, 20, 8, z0=0)
  | bevel(vertical, 2, segs=2)
  | cut(cyl(4, 20, segs=24))
  | mat("aluminium", color=(0.72, 0.74, 0.78), metallic=1.0, roughness=0.35)
```

Everything is Z-up. Coordinates are in the active unit (meters by default).
`z0=0` places the part on the build plate.

### Common primitives

| Call | Result |
| --- | --- |
| `box(sx, sy, sz, z0=0)` | Axis-aligned box. |
| `cyl(r, h, segs=32, axis=z)` | Cylinder. |
| `cone(r0, r1, h)` | Cone or truncated cone. |
| `sphere(r)` | Sphere. |
| `torus(R, r)` | Torus. |
| `pipe(ro, ri, h)` | Hollow tube. |
| `revolve([(r,z), ...], segs=32)` | Surface of revolution. |
| `extrude2d([(x,y), ...], z0, z1, holes=...)` | Profile extrusion with optional holes. |
| `loft([(z, [(x,y), ...]), ...])` | Loft between profiles. |
| `gear(z, m=..., h=..., bore=...)` | Involute gear. |
| `text3d("T", height=..., depth=...)` | Extruded text. |

### Common operations

| Operation | Result |
| --- | --- |
| `add(b)` / `cut(b)` / `intersect(b)` | Boolean union, difference, or intersection. |
| `bevel(edges, w, segs=1)` | Bevel selected edges; `vertical`, `top_rim`, `bottom_rim`, `outer_rim`, `sharp`, or `all`. |
| `extrude(faces, d)` | Pull selected faces. |
| `inset(faces, amt, depth=...)` | Inset selected faces. |
| `shell(t, open_top=true)` | Hollow the solid. |
| `subsurf(levels=1)` | Catmull-Clark subdivision. |
| `mirror(x\|y\|z)` | Mirror across an axis. |
| `array(n, step)` / `radial(n, r=...)` | Linear or radial pattern. |
| `move`, `rot`, `scale`, `align`, `align_z0`, `on` | Placement. |
| `mat(...)`, `color(...)` | Material and color assignment. |
| `smooth(angle=35)` / `flat()` | Shading mode. |
| `group("path")`, `inst(proto, at=..., group=...)` | Scene hierarchy and instancing. |
| `units("mm")` | Declare the scene unit explicitly. |
| `clearance(a, b)`, `section(part, z)` | Measurement helpers. |

Use `sculta spec` for the complete compact grammar and `sculta spec --topic
deform`, `curves`, `uv`, `remesh`, or `scene` for topic help. Add `--gbnf` if
you need the raw grammar for tooling.

### Units

There are two equivalent ways to say the coordinates are millimeters:

```sculta
units("mm")
bracket = box(60, 40, 12, z0=0)
```

```bash
sculta eval bracket.sculta --unit mm
```

`--unit` sets the CLI evaluation unit; `units(...)` inside the script sets the
scene unit. If you do neither, Sculta assumes meters. A 60-unit box is therefore
60 meters, not 60 millimeters. When `sculta-print` sees a Sculta script with a
large auto-inferred size, it warns you to pass `--unit mm` if the coordinates
were already millimeters.

### Multi-part scenes

Name each part, then render or export the whole scene with `--scene`:

```sculta
base = box(60, 40, 8, z0=0) | mat("body_blue", color=(0.15, 0.42, 0.88))
boss = cyl(8, 6, segs=24, z0=8) | mat("boss_orange", color=(0.95, 0.40, 0.12))
```

```bash
sculta render --scene parts.sculta --unit mm --out parts.png
sculta eval --scene parts.sculta --unit mm --out parts.glb
```

Parts whose names start with `_` are temporary helpers and stay out of scene
exports. `del("name")` removes a named part.

## 4. `sculta` command reference

### `sculta eval`

Evaluate a script, optionally export and render in the same run.

```bash
sculta eval part.sculta --unit mm --out part.glb --render part.png --draw part.svg
```

Useful flags:

| Flag | Effect |
| --- | --- |
| `--out FILE` | Export the mesh to `.glb`, `.step`/`.stp`, `.3mf`, `.stl`, or `.obj`. |
| `--render PNG` | Render a preview PNG during evaluation. |
| `--draw SVG` | Draw an orthographic blueprint SVG during evaluation. |
| `--view VIEW` | Preview angle: `quad` (default), `front`, `back`, `right`, `left`, `top`, `iso`. |
| `--size PX` | Preview size, default 512. |
| `--scene` | Include all named parts, not just the last-modified one. |
| `--unit UNIT` | `m`, `cm`, `mm`, `um`, `in`, or `ft`; default `m`. |
| `--strict` / `--no-strict` | Enforce or relax watertight manifold checks. Strict is the default. |
| `--no-fs` | Disable `load(...)` filesystem imports. |
| `--allow-import-dir DIR` | Restrict imports to a directory. |
| `--critique` | Append craftsmanship lint and assembly-contact diagnostics. |
| `--raw-box` | Include the "unmodified primitive box" advisory in lint output. |
| `--json` | Emit a machine-readable observation. |
| `--dialect pipe\|compact` | Choose the Sculta-Pipe or compact dialect. |

### `sculta lint`

Runs the script and prints the craftsmanship report without exporting. It does
not fail the process for findings; inspect the output or parse `--json`.

```bash
sculta lint --raw-box --unit mm <<'EOF'
p = box(20, 20, 10, z0=0)
q = box(30, 4, 4, z0=10)
EOF
```

```text
LINT: 2 finding(s)
- [INFO|RAW_BOX] p: Part 'p' is an unmodified 8-vertex primitive box; consider beveling sharp edges.
- [INFO|RAW_BOX] q: Part 'q' is an unmodified 8-vertex primitive box; consider beveling sharp edges.
contacts: p<->q=CONTACT
```

### `sculta render` and `sculta draw`

These are convenience wrappers around `eval` with an output path. `render`
requires `--out`; `draw` requires `--out`. Use `--scene` for assemblies.

```bash
sculta render part.sculta --unit mm --view iso --size 1024 --out iso.png
sculta draw --scene assembly.sculta --unit mm --out assembly.svg
```

### `sculta spec`

```bash
sculta spec
sculta spec --topic scene
sculta spec --dialect compact
sculta spec --gbnf
```

### Exit codes

| Code | Meaning |
| --- | --- |
| `0` | Success. |
| `1` | Script, I/O, or export error. |
| `2` | Invalid CLI usage or flag. |
| `3` | Strict manifold/invariant check failed. |

For example, an unknown subcommand is a usage error:

```text
$ sculta bogus
error: unknown subcommand 'bogus'. Run `sculta --help`.
$ echo $?
2
```

An unsupported output extension fails at runtime:

```text
$ sculta eval bracket.sculta --out bracket.xyz
error: Unsupported mesh export format '.xyz' (supported: .glb, .step, .stp, .3mf, .stl, .obj)
```

`--json` turns runtime errors into JSON on stdout:

```json
{"ok":false,"error":"Input script not found: 'missing.sculta'."}
```

## 5. Print-readiness with `sculta-print`

`sculta-print` is an opt-in addon. It accepts the same Sculta scripts plus
imported `.glb`, `.stl`, and `.obj` meshes. It works in millimeters internally
and ships with 18 printer profiles, 9 material profiles, and 6 heat-set insert
specs.

| Command | What it answers |
| --- | --- |
| `sculta-print check <input>` | Is this printable on this printer/material? |
| `sculta-print orient <input>` | What is the best resting direction, and does it pass? |
| `sculta-print export <input> --out <file>` | Write a slicer/CAD-ready file in millimeters. |
| `sculta-print profiles` | What printers, materials, and inserts are known? |
| `sculta-print --mcp` | Expose the four print tools to an agent over stdio. |

### 5.1 Units and inputs

| Input | Auto unit behavior |
| --- | --- |
| `.sculta`, `.pipe`, `.txt` | Uses `units(...)` from the scene if present; otherwise treats coordinates as meters. Warns when an auto-inferred meter model has a dimension above 5. |
| `.glb`, `.stl`, `.obj` | Treats a maximum dimension of 2.0 or more as millimeters; smaller meshes are treated as meters. Warns in that case. |

Pass `--unit m` or `--unit mm` to remove the guesswork. The command accepts a
path, `-` for stdin, or an inline `--script`.

```bash
sculta-print check bracket.sculta --unit mm
cat bracket.sculta | sculta-print check - --unit mm
sculta-print check --script "b = box(60, 40, 12, z0=0)" --unit mm
```

### 5.2 Profiles

```bash
sculta-print profiles
```

What you see (abbreviated):

```text
Printers (18):
  bambu_a1_mini          [FDM ]    180x   180x   180 mm  slots=4
  bambu_p1s              [FDM ]    256x   256x   256 mm  slots=16
  prusa_mk4s             [FDM ]    250x   210x   220 mm  slots=5
  voron_24_350           [FDM ]    350x   350x   350 mm  slots=1
  elegoo_mars_5_ultra    [MSLA] 153.36x 77.76x   165 mm  slots=1
  formlabs_fuse_1p       [SLS ]    165x   165x   300 mm  slots=1

Materials (9):
  PLA          [FDM ] min_wall=0.84mm overhang=50deg clearance=0.20mm
  PETG         [FDM ] min_wall=0.84mm overhang=45deg clearance=0.25mm
  TPU          [FDM ] min_wall=1.20mm overhang=40deg clearance=0.35mm
  RESIN_STD    [MSLA] min_wall=1.00mm overhang=30deg clearance=0.15mm
  SLS_PA12     [SLS ] min_wall=0.80mm overhang=90deg clearance=0.50mm

Heat-Set Inserts (6):
  M3_voron   pilot=4.0mm depth=5.0mm boss_od>=8.5mm chamfer=0.5mm
  M3_std     pilot=4.0mm depth=6.7mm boss_od>=8.5mm chamfer=0.5mm
```

Filter by technology with `--tech fdm`, `--tech msla`, or `--tech sls`. The CLI
`profiles` command lists the catalog; use the MCP `print_profiles` tool with
`printer`, `material`, or `insert` when you want one detailed record.

The default printer is `bambu_p1s`; if you do not pass `--material`,
`sculta-print` uses the printer's default material (PLA for FDM, resin for
MSLA, SLS PA12 for SLS).

### 5.3 The nine DFM checks

Run a check:

```bash
sculta-print check bracket.sculta --unit mm --heatmap bracket-heatmap.png
```

```text
PRINTABLE printer=bambu_p1s material=PLA size=[60.0,40.0,12.0]mm mass=11.3g time=18min
heatmap: bracket-heatmap.png
```

`PRINTABLE` is the headline: the part fits the chosen printer, the material,
and all nine checks. The next line is your heatmap path.

The checks are:

| Check | Fails when |
| --- | --- |
| `watertight` | The mesh has boundary or non-manifold edges and cannot be sliced reliably. |
| `build_volume` | The part or assembly exceeds the printer envelope or an exclusion zone. |
| `wall_thickness` | A wall is thinner than the material/printer minimum (0.84 mm for PLA on the P1S). |
| `overhangs` | A downward face is steeper than the material's unsupported-overhang limit. |
| `bridges` | An unsupported ceiling exceeds the profile's bridge span or has no support. |
| `floating_islands` | A disconnected shell hovers above the build plate, or a local hanging tip has air directly beneath it. |
| `bed_adhesion` | The contact patch or height-to-width ratio predicts tipping or poor adhesion. |
| `clearance` | Two parts in an assembly are closer than the material clearance. |
| `cavities_and_ams` | Internal cavities cannot be cleared, or the material/AMS setup cannot support the color assignment. |

A failure is reported with a severity and a count. A 0.35 mm sheet is below the
PLA minimum:

```sculta
sheet = box(40, 40, 0.35, z0=0)
```

```bash
sculta-print check thin.sculta --unit mm
```

```text
DFM_FAIL printer=bambu_p1s material=PLA size=[40.0,40.0,0.3]mm mass=0.7g time=1min
  [CRITICAL] wall_thickness: Thin walls detected: minimum 0.35 mm is below 0.84 mm limit (2 faces).
```

The process exit code is `2` for a DFM failure. A passing check exits `0`.
Input, usage, language, and I/O errors exit `1`.

### 5.4 Reading the JSON report

Add `--json` for automation:

```bash
sculta-print check bracket.sculta --unit mm --json
```

```json
{
  "ok": true,
  "printable": true,
  "printer": "bambu_p1s",
  "material": "PLA",
  "unit_inferred": "mm",
  "scale_to_mm": 1,
  "checks": {
    "bed_adhesion": "pass",
    "bridges": "pass",
    "build_volume": "pass",
    "cavities_and_ams": "pass",
    "clearance": "pass",
    "floating_islands": "pass",
    "overhangs": "pass",
    "wall_thickness": "pass",
    "watertight": "pass"
  },
  "stats": {
    "size_mm": [60, 40, 12],
    "volume_mm3": 27648.007,
    "est_mass_g": 11.29,
    "est_print_time_min": 18.5,
    "bed_contact_mm2": 2304,
    "min_wall_mm": 12,
    "unique_materials": 1,
    "watertight": true
  },
  "issues": []
}
```

Useful fields:

| Field | Meaning |
| --- | --- |
| `unit_inferred` / `scale_to_mm` | How input coordinates were converted to mm. |
| `stats.size_mm` | Oriented bounding-box size in mm. |
| `stats.volume_mm3` | Solid volume. |
| `stats.est_mass_g` | Estimated mass from the material density and shell/infill assumptions. |
| `stats.est_print_time_min` | Rough print time estimate. |
| `stats.bed_contact_mm2` | Area touching the build plate. |
| `stats.min_wall_mm` | Smallest measured wall, when one was measured. |
| `stats.min_clearance_mm` | Smallest part-to-part clearance in an assembly. |
| `stats.ams_swaps` / `purge_mass_g` | Color-change count and purge estimate. |
| `issues` | One object per finding with `check`, `severity`, `message`, and `count`. |

### 5.5 The heatmap

`--heatmap out.png` renders a 512 x 512 (or `--size`) diagnostic sheet with the
same four views as the studio preview. The palette has five severity slots:

| Color | Slot | Meaning |
| --- | --- | --- |
| Light green-grey | `Ok` | No finding on these faces. |
| Blue | `BedContact` | Faces flagged as build-plate contact. |
| Teal | `Bridge` | Faces participating in a bridge span. |
| Amber | `Warning` | Advisory finding; inspect before printing. |
| Red | `Critical` | DFM failure or a face that directly causes one. |

A clean part is mostly green:

![Heatmap for the printable bracket](assets/print-bracket-heatmap.png)

The image contains no side legend; the table above is the legend. The four
views are fixed (front, right, top, isometric), so downward bed-contact faces
can be hidden. A missing blue area does not mean the bed-adhesion check
failed. A red patch is the part of the model to fix or reorient.

The heatmap is written alongside the report. If the check fails, you still get
the PNG, which is often the fastest way to see which face caused the failure.

### 5.6 Auto-orientation

A T-shaped part with a tall stem and long arms may be geometrically valid but
unprintable in its authored orientation:

```sculta
part = box(14, 14, 36, z0=0) | union(box(60, 14, 10, z0=36))
```

Check it first:

```bash
sculta-print check t.sculta --unit mm --heatmap t-before.png
```

```text
DFM_FAIL printer=bambu_p1s material=PLA size=[60.0,14.0,46.0]mm mass=7.2g time=19min
  [CRITICAL] bridges: 2 unsupported ceiling or over-limit bridge cluster(s) detected (max span 23.0 mm vs 25.0 mm limit).
  [CRITICAL] floating_islands: 4 mid-air floating island(s) detected starting above build plate z=0.00 mm.
heatmap: t-before.png
```

The red patches are the unsupported undersides of the arms:

![T part before orientation, with red critical faces](assets/print-t-overhang-heatmap.png)

Now let `sculta-print` choose a better resting direction:

```bash
sculta-print orient t.sculta --unit mm --heatmap t-oriented.png
```

```text
PRINTABLE printer=bambu_p1s material=PLA size=[60.0,46.0,14.0]mm mass=7.2g time=13min
orient: source=canonical_+y rotated=True candidates=14 score=-36.4
heatmap: t-oriented.png
```

The solver evaluated 14 candidate directions, chose `canonical_+y`, rotated the
part, and dropped it onto `z=0`. The bounding box is now 60 x 46 x 14 mm
(a 60 x 46 mm footprint), and all nine checks pass. The heatmap turns green:

![T part after auto-orientation, with no critical faces](assets/print-t-oriented-heatmap.png)

`orient` can also export in the same step:

```bash
sculta-print orient t.sculta --unit mm --out t-oriented.3mf --heatmap t-oriented.png
```

If the rotated result is still not printable, the command exits `2` and shows
the remaining issues, exactly like `check`.

### 5.7 Exporting for a slicer

`sculta-print export` always writes millimeters. The format is chosen by the
output extension:

| Extension | What you get |
| --- | --- |
| `.3mf` | Multi-color, slicer-native archive with materials, part names, printer/material metadata, modifier parts, and a thumbnail. |
| `.step` / `.stp` | AP214 STEP with millimeter units. |
| `.stl` | Binary triangle mesh; no materials or units beyond the mm convention. |
| `.obj` | Wavefront OBJ; useful for interchange. |
| `.glb` | Binary glTF with millimeter scene units; useful for viewers and the web. |

```bash
sculta-print export bracket.sculta --unit mm --out bracket.3mf
```

```text
OK exported bracket.3mf (14094 bytes, printer=bambu_p1s, material=PLA)
```

Add `--orient` to auto-orient before export, and `--modifier NAME` (repeatable)
to mark named parts as modifier volumes rather than printable bodies:

```bash
sculta-print export ams.sculta --unit mm --out ams-part.3mf --modifier boss
```

A multi-color example:

```sculta
body = box(50, 30, 10, z0=0) | mat("pla_blue", color=(0.15, 0.42, 0.88))
boss = cyl(8, 8, segs=20, z0=10) | mat("pla_orange", color=(0.95, 0.40, 0.12))
```

The exported `.3mf` contains two base materials, two colors, two components, and
the expected archive entries:

```text
[Content_Types].xml
_rels/.rels
3D/3dmodel.model
Metadata/model_settings.config
Metadata/project_settings.config
Metadata/plate_1.json
Metadata/Slic3r_PE_model.config
Metadata/plate_1.png
```

The embedded thumbnail is a 256 x 256 render of the assembly:

![Thumbnail embedded in the multi-color 3MF](assets/print-ams-thumbnail.png)

In Bambu Studio or Orca, the part opens with two filaments and the named
`body` and `boss` parts. In PrusaSlicer, the included PE config maps the same
parts and materials. If your slicer shows one color, check
`stats.unique_materials` in `--json` and confirm that each part was assigned a
distinct `mat(...)` material before export. The thumbnail is a preview, not a
guarantee that a specific slicer version will auto-map every material.

Modifier parts appear in `Metadata/model_settings.config` as
`subtype="modifier_part"` and can carry per-part slicer settings; normal bodies
use `subtype="normal_part"`.

### 5.8 `sculta-print` exit codes

| Code | Meaning |
| --- | --- |
| `0` | Success; `printable=true` for `check`/`orient`. |
| `2` | The model was evaluated but DFM failed. |
| `1` | Input, language, usage, I/O, unit, or export error. |

Examples:

```text
$ sculta-print check bracket.sculta --unit mm --printer no_such_printer
ERROR [UnknownPrinter]: Unknown printer profile 'no_such_printer'.
$ echo $?
1
```

```text
$ sculta-print export bracket.sculta --unit mm --out part.xyz --json
{"ok":false,"error_kind":"Export","error":"Unsupported export format '.xyz' (expected .3mf, .step, .stl, .obj, or .glb)."}
$ echo $?
1
```

## 6. Agent and automation surfaces

### 6.1 `sculta-print --mcp`

Start the opt-in print MCP server:

```bash
sculta-print --mcp
```

It speaks newline-delimited JSON-RPC 2.0 over stdin/stdout. Each request is one
line; each response is one line of minified JSON. The server exposes exactly
four tools:

| Tool | What it does | Required arguments |
| --- | --- | --- |
| `print_check` | Run the nine DFM checks on a path or inline script. Optional `heatmap` writes a PNG. | `path` or `script` |
| `print_prep` | Auto-orient onto the build plate, audit, and optionally export and write a heatmap. | `path` or `script` |
| `print_export` | Export `.3mf`, `.step`, `.stl`, `.obj`, or `.glb`, with optional `orient` and `modifiers`. | `out` plus `path` or `script` |
| `print_profiles` | List printers/materials/inserts, or inspect one by `printer`, `material`, or `insert`. | none |

A session looks like this:

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}
{"jsonrpc":"2.0","id":2,"method":"tools/list"}
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"print_check","arguments":{"script":"bracket = box(0.060, 0.040, 0.012, z0=0) | bevel(vertical, 0.004, segs=2) | cut(cyl(0.005, 0.030, segs=20))","printer":"bambu_p1s","heatmap":"heat.png"}}}
```

The initialize response:

```json
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2024-11-05","capabilities":{"tools":{}},"serverInfo":{"name":"sculta-print","version":"0.4.7"}}}
```

The `tools/call` response has a text content block containing the same DFM JSON
as the CLI, plus an image block when a heatmap was requested:

```json
{"jsonrpc":"2.0","id":3,"result":{"content":[{"type":"text","text":"{\"ok\":true,\"printable\":true,...}"},{"type":"image","data":"iVBORw0KGgo...","mimeType":"image/png"}],"isError":false}}
```

Clients render the text as JSON and the image as an inline PNG. If you do not
pass `heatmap`, there is only the text block. The schema is deliberately
compact (about 361 tokens by the acceptance estimator) so an agent can keep it
in context.

Protocol failures use standard JSON-RPC error objects:

| Code | Meaning |
| --- | --- |
| `-32700` | Parse error; the request was not valid JSON. |
| `-32600` | Invalid request object. |
| `-32601` | Unknown method. |
| `-32602` | Invalid params, such as a missing tool name. |

A tool that fails returns `result.isError: true` with a text explanation rather
than crashing the server. Examples include an unknown tool name, a missing
`out` argument, a missing input file, or an unsupported export extension.

### 6.2 Core `sculta-mcp`

The main `Sculta.Mcp` server (`sculta-mcp`) is a separate, broader surface with
four tools:

| Tool | Purpose |
| --- | --- |
| `eval` | Evaluate Sculta-Pipe code; optional `out[]`, `scene`, `size`, and `view` for fused export/render. |
| `inspect` | Inspect invariants, a single part, lint, or a topic spec. |
| `tx` | Checkpoint, rollback, undo, or reset the scene. |
| `export` | Export one path or a `paths[]` batch across eight formats. |

Both MCP servers use the same one-JSON-object-per-line framing. The core server
also writes a non-fatal JSONL journal. The print addon is opt-in and remains a
separate binary so its profile tables and DFM engine are not linked into the
core surface.

### 6.3 HTTP and WASM

`Sculta.Server` exposes a NativeAOT HTTP service with `/health`, `/spec`,
`/v1/eval`, and `/v1/process`, bounded admission, telemetry headers, and
filesystem imports disabled by default. `Sculta.Wasm` exposes a browser runtime
with a sandboxed session registry and a pure Web-standard JS bridge. See
[Architecture](ARCHITECTURE.md) for the layer boundaries and deployment notes.

## 7. Troubleshooting

| Symptom | Likely cause | Fix |
| --- | --- | --- |
| The part is 1000x too large or too small | Coordinates were interpreted as meters or millimeters unexpectedly. | Pass `--unit mm` or add `units("mm")`. Check `unit_inferred` and `scale_to_mm` in JSON. |
| `DFM_FAIL wall_thickness` | A wall is below the material minimum. | Thicken the wall to at least the profile value (0.84 mm for PLA on the P1S; 1.20 mm for TPU). Re-run with `--material` for the real material. |
| `DFM_FAIL overhangs` or `bridges` | Downward faces or long ceilings have no support. | Run `orient`, add chamfers/teardrops, split the part, or enable supports in the slicer. |
| `DFM_FAIL floating_islands` | A region starts in mid-air. | Connect it to the bed or a supported region, or let `orient` rotate it. |
| `DFM_FAIL build_volume` | The part exceeds the chosen printer, including an exclusion zone. | Choose a larger printer in `profiles`, scale the part, or split it. |
| `DFM_FAIL clearance` | Assembly parts are too close. | Increase the gap to the material clearance (0.20 mm for PLA on the P1S by default). |
| `DFM_FAIL cavities_and_ams` | An internal cavity cannot be cleared, or the color/material count exceeds the AMS. | Add a drain hole, reduce materials, or choose a printer with more slots. |
| `Unknown printer profile` | The ID is not in the catalog. | Run `sculta-print profiles` and use an exact ID such as `bambu_p1s`. |
| `Unsupported export format` | The extension is not supported by that tool. | Use `.3mf`, `.step`/`.stp`, `.stl`, `.obj`, or `.glb`. |
| `WT=fail` or `NM>0` in `sculta eval` | The mesh is open or non-manifold. | Check the boolean inputs and sheet boundaries; use `sculta lint --json` to inspect. |
| `sculta-print --mcp` shows no image | No `heatmap` was requested, or the call returned `isError`. | Add `"heatmap": "out.png"` to the arguments and inspect the text block first. |
| 3MF opens with one color | Materials were not distinct, or the slicer did not map them. | Assign distinct `mat(...)` colors, check `unique_materials`, and re-import; map filaments in the slicer if needed. |
| `AOT publish` fails while downloading runtime packs | NuGet is unreachable. | Run the publish with network access; the framework-dependent `dotnet run` path still works offline after restore. |

## 8. File format matrix

| Format | `sculta` export | `sculta-print` export | Materials | Units |
| --- | --- | --- | --- | --- |
| `.3mf` | Yes | Yes (slicer metadata + thumbnail) | Yes | mm |
| `.step` / `.stp` | Yes | Yes (AP214) | No | mm |
| `.stl` | Yes | Yes | No | mm convention |
| `.obj` | Yes | Yes | No | mm convention |
| `.glb` | Yes | Yes | Yes (PBR) | mm scene units |
| `.svg` | Yes (`--draw`) | No | No | mm |
| `.png` | Yes (`--render`) | Yes (heatmap/thumbnail) | No | N/A |

`sculta` imports through `load(...)` when filesystem access is enabled;
`sculta-print` imports `.glb`, `.stl`, and `.obj` directly.

## 9. Where to go next

- Read the [documentation index](INDEX.md) for the architecture and decision
  records.
- Try the three walkthroughs in the [blog](blog/README.md): a first bracket, a
  print-readiness investigation, and an agent-driven print pipeline.
- Run `sculta spec` for the full language grammar.
- Run `sculta-print profiles` before choosing hardware; the profile values are
  what the DFM checks actually use.
