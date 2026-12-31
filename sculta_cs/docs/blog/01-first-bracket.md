# Blog: your first bracket, from one script to three artifacts

*December 2026 · Captured on Sculta.Net 0.4.7 (current release: 0.6.0, MIT)*

Most CAD tools ask you to learn a window, a mouse vocabulary, and a file
format before you can make a hole in a plate. Sculta asks for a text file. This
walkthrough makes a 60 x 40 x 12 mm bracket, looks at it, draws it, and ships
it to another tool. Every command and every line of output below is real.

## The script

Create `bracket.sculta`:

```sculta
bracket = box(60, 40, 12, z0=0)
  | bevel(vertical, 4, segs=2)
  | cut(cyl(5, 30, segs=20))
```

The first line makes a plate and puts its bottom at `z0=0`. The second bevels
the four vertical edges by 4 mm with two segments. The third cuts a 10 mm
diameter cylinder through it. The result is a single named part, `bracket`.

Evaluate it in millimeters:

```bash
sculta eval bracket.sculta --unit mm
```

```text
OK [192.9ms] parts=1 unit=mm
  bracket: V=209 F=418 WT=ok NM=0 B=0 g=1 vol=27648.0070 size=(60.000,40.000,12.000) bbox=[(-30.000,-20.000,0.000)..(30.000,20.000,12.000)] tags={bevel:25,bottom:122,hole:144,side:144,top:127}
```

The `WT=ok` and `NM=0` are the important ones for manufacturing: the mesh is
watertight and has no non-manifold edges. `g=1` confirms the through-hole. The
tag counts tell you which semantic groups the operations produced; `hole:144`
will be useful if you later want to select the bore without knowing its face
indices.

If you want the same result as JSON, add `--json`. The `parts.bracket` object
contains vertex/face counts, volume, surface area, bounds, genus, winding, and
the same tags. It is the same observation the CLI prints, just structured.

## Look at it

A terminal line is a good contract, but a picture is a faster sanity check:

```bash
sculta render bracket.sculta --unit mm --size 512 --out bracket-preview.png
```

The default `quad` view writes four labelled panels: front, right, top, and a
shaded isometric. The bevel reads as a soft edge and the bore is visible from
above.

![Four-view studio preview of the bracket](../assets/sculta-bracket-preview.png)

Want a drawing instead of a render?

```bash
sculta draw bracket.sculta --unit mm --out bracket-blueprint.svg
```

That produces a 1200 x 900 third-angle sheet with top, front, right, and
isometric views. The title block carries the part name, unit, size, volume,
bounding box, watertight status, vertex/face counts, and genus. It is vector
output, so it prints cleanly.

![Third-angle blueprint of the bracket](../assets/sculta-bracket-blueprint.png)

The generated SVG is also checked in at
[`sculta-bracket-blueprint.svg`](../assets/sculta-bracket-blueprint.svg).

## Ship a file

Now export the mesh. STEP is a good neutral choice for another CAD tool:

```bash
sculta eval bracket.sculta --unit mm --out bracket.step
```

The observation line prints as usual, and `bracket.step` appears next to your
script. The header tells you exactly what you got:

```text
ISO-10303-21;
HEADER;
FILE_DESCRIPTION(('Sculta faceted B-Rep'),'2;1');
FILE_NAME('sculta.step','2026-01-01T00:00:00',('sculta'),('sculta'),'sculta-io 0.4.7','sculta','');
FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));
ENDSEC;
DATA;
```

For a web viewer or game engine, switch the extension to `.glb`; for a slicer,
try `.3mf` or `.stl`. The CLI picks the writer from the extension and refuses
unknown ones instead of silently writing the wrong format:

```text
$ sculta eval bracket.sculta --unit mm --out bracket.xyz
error: Unsupported mesh export format '.xyz' (supported: .glb, .step, .stp, .3mf, .stl, .obj)
```

## Why this is nice

The same script produced a watertight mesh, a four-view preview, a dimensioned
blueprint, and a STEP file. No dialog boxes, no hidden state, no "save early,
save often." If the script is in version control, the part is in version
control. And because the renderer and exporters are deterministic, a diff in
the output means a diff in the input, not a different random seed.

Next: take the same bracket through the print auditor in
[the T that printed in mid-air](02-print-readiness.md), or read the full
[user manual](../USER-MANUAL.md).
