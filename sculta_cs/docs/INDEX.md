# Sculta.Net Documentation

Start with the user manual if you want to build and print parts. The remaining
documents describe how the system is put together and why.

## Using Sculta

- [User manual](USER-MANUAL.md) — installation, the Sculta-Pipe language,
  `sculta` commands, screenshots, print DFM, heatmaps, 3MF/STEP export, MCP, and
  troubleshooting.
- [Blog: your first bracket](blog/01-first-bracket.md) — a script-to-preview-to-
  drawing-to-STEP walkthrough.
- [Blog: the T that printed in mid-air](blog/02-print-readiness.md) — reading a
  failing DFM report, fixing orientation, and exporting a slicer-ready 3MF.
- [Blog: teaching an agent to check its own prints](blog/03-agent-toolchain.md)
  — a real stdio MCP session with `print_check`, `print_prep`, and inline
  heatmap images.
- [Blog: upgrading to Sculta 0.6.0](blog/04-sculta-060-upgrade.md) — universal
  20-format conversion, token ledger, `sculta-sheet`, `sculta-fem`, real AOT
  WASM, and a 110-part roofless house cutaway.

## Understanding the system

- [Architecture](ARCHITECTURE.md) — layer boundaries, dependency rules, and
  delivery surfaces.
- [Roadmap](ROADMAP.md) — completed phases and acceptance criteria.
- [Decision records](DECISIONS.md) — why the port makes the choices it does.
- [Agent guide](../AGENTS.md) — repository conventions for contributors and
  coding agents.

## Assets

The screenshots and generated artifacts used in the manual and blog posts live
in [`assets/`](assets/). They were produced by the 0.4.7 binaries (unchanged
in geometry/rendering behavior under 0.6.0) from the sample scripts shown in the
text:

| File | What it shows |
| --- | --- |
| `sculta-bracket-preview.png` | Four-view studio preview of the 60 x 40 x 12 mm bracket. |
| `sculta-bracket-blueprint.png` | Rendered 1200 x 900 third-angle blueprint sheet. |
| `sculta-bracket-blueprint.svg` | The same blueprint as vector output. |
| `print-bracket-heatmap.png` | A clean DFM heatmap (all faces green). |
| `print-t-overhang-heatmap.png` | The T part before orientation, with red unsupported undersides. |
| `print-t-oriented-heatmap.png` | The same T part after auto-orientation, all green. |
| `print-ams-thumbnail.png` | The 256 x 256 thumbnail embedded in the multi-color 3MF. |
