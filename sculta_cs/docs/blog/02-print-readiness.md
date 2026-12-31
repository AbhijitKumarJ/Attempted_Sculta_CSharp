# Blog: the T that printed in mid-air

*December 2026 · Captured on Sculta.Net 0.4.7 (current release: 0.6.0, MIT)*

A model can pass every geometry check and still be a bad print. This is the
story of a T-shaped part that was watertight, correctly sized, and completely
unsupported in the orientation it was authored in. The fix was not to redesign
it; it was to listen to the DFM report and rotate it.

## The part

```sculta
part = box(14, 14, 36, z0=0) | union(box(60, 14, 10, z0=36))
```

It is a 36 mm tall stem with a 60 mm arm on top, standing upright on the build
plate. The geometry is simple, closed, and manifold. Run the print audit:

```bash
sculta-print check t.sculta --unit mm --heatmap t-before.png
```

```text
DFM_FAIL printer=bambu_p1s material=PLA size=[60.0,14.0,46.0]mm mass=7.2g time=19min
  [CRITICAL] bridges: 2 unsupported ceiling or over-limit bridge cluster(s) detected (max span 23.0 mm vs 25.0 mm limit).
  [CRITICAL] floating_islands: 4 mid-air floating island(s) detected starting above build plate z=0.00 mm.
heatmap: t-before.png
```

Two critical findings, exit code `2`. The `bridges` line is the one that looks
contradictory at first: the maximum span is 23 mm, under the 25 mm bridge
limit, yet the check fails. The message says "unsupported ceiling **or**
over-limit bridge cluster": the arm's underside is a ceiling with nothing
under it, so the length limit is not the deciding factor. The second finding
is the same geometry seen another way: the arm's underside creates local
hanging tips with air directly beneath them.

The heatmap shows exactly where:

![The T part before orientation. Red faces mark the unsupported undersides of the arms.](../assets/print-t-overhang-heatmap.png)

Red is the critical slot. The front and isometric panels show it on the
undersides of both arm ends; the right panel shows the full overhanging face.
The stem itself is green because it is supported by the bed. This is the
useful part of the diagnostic: you do not have to guess which face the checker
disliked.

## Rotate, don't redesign

The part is fine; the orientation is not. Let the solver try resting
directions:

```bash
sculta-print orient t.sculta --unit mm --heatmap t-oriented.png
```

```text
PRINTABLE printer=bambu_p1s material=PLA size=[60.0,46.0,14.0]mm mass=7.2g time=13min
orient: source=canonical_+y rotated=True candidates=14 score=-36.4
heatmap: t-oriented.png
```

The solver evaluated 14 directions, chose `canonical_+y`, rotated the part by
`-90` degrees around X, and dropped the new footprint onto `z=0`. The bounding
box changed from 60 x 14 x 46 to 60 x 46 x 14: the arm now lies flat and the
stem lies on its side. All nine checks pass, the mass is unchanged at 7.2 g,
and the estimated print time drops from 19 to 13 minutes because the part is
no longer a tall, thin tower.

![The same T part after auto-orientation. The heatmap is green and all nine checks pass.](../assets/print-t-oriented-heatmap.png)

`rotated=True` matters. If the solver had returned the input unchanged, the
part would still be a supported-orientation gamble; here you have proof that
the output is different from the input.

## Export the oriented result

`orient` can export in the same step:

```bash
sculta-print orient t.sculta --unit mm --out t-oriented.3mf --heatmap t-oriented.png
```

The command prints the same report and writes a multi-color 3MF at millimeter
scale. If you prefer a separate export step, `export` has an `--orient` flag:

```bash
sculta-print export t.sculta --unit mm --out t-print.3mf --orient
```

```text
OK exported t-print.3mf (8707 bytes, printer=bambu_p1s, material=PLA)
```

The archive is deterministic and has the eight entries a modern slicer expects:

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

The model XML declares `unit="millimeter"`, the material table, and the part
geometry. The metadata files carry the printer and material identity plus the
`normal_part` / `modifier_part` structure. The thumbnail is a 256 x 256 render
of the oriented part, so the archive shows the same shape the slicer will
import.

## What to remember

- A watertight mesh is necessary, not sufficient. DFM is a separate question.
- Red on the heatmap is a location, not a verdict about the whole part.
- `bridges` can fail for an unsupported ceiling even when the span is under
  the limit.
- `orient` is a solver, not a randomizer: it reports the source direction,
  candidate count, score, and whether it actually rotated the input.
- The print CLI uses exit code `2` for a DFM failure and `1` for an input or
  usage error, so scripts can distinguish "fix the model" from "fix the
  command."

The full command surface, including `check`, `orient`, `export`, `profiles`,
and `--mcp`, is in the [user manual](../USER-MANUAL.md). For the agent version
of this workflow, read [teaching an agent to check its own
prints](03-agent-toolchain.md).
