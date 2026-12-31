Sculta.Wasm Vanilla HTML / JS / WASM Sample
===========================================

Self-contained browser CAD demo running the real AOT-compiled, IL-stripped
.NET 10 browser-wasm Sculta kernel entirely client-side (zero backend calls,
zero build tools, zero external CDN dependencies).

Files:
  index.html          Semantic UI layout
  styles.css          Standalone CAD studio stylesheet
  app.js              Vanilla ESM controller (presets, eval, lint, tx, export)
  sculta-wasm.mjs     Pure Web-standard JS bridge to ScultaWasmExports
  sculta-wasm.d.ts    TypeScript declarations for sculta-wasm.mjs
  _framework/         Published AOT browser-wasm runtime & IL-stripped assemblies
  serve.py            Zero-dependency local HTTP server (sets application/wasm)

Run locally (from the forma workspace root):
  cd Apply/three
  python3 serve.py
  # Open http://127.0.0.1:8780/

Note: Browsers block ES module imports and WebAssembly streaming from file://
URLs, so serve this directory over HTTP (any static host works if .wasm is
served as application/wasm and .mjs as text/javascript).
