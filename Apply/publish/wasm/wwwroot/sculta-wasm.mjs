// Pure Web-standard ESM wrapper for Sculta.Wasm (.NET 10 browser-wasm [JSExport]).
// Zero Node.js built-in imports; automatic WebAssembly.RuntimeError trap-recovery cache eviction.

let defaultEnginePromise = null;
let runtimeFactory = null;

function parseDialectCode(dialect = "pipe") {
  const d = String(dialect).trim().toLowerCase();
  return d === "compact" || d === "dsl" || d === "sculta-dsl" || d === "b" ? 1 : 0;
}

function isWasmTrap(err) {
  return typeof WebAssembly !== "undefined" && err instanceof WebAssembly.RuntimeError;
}

/** Register a custom .NET browser-wasm exports factory (used by Edge/Workers or tests). */
export function setRuntimeFactory(factory) {
  runtimeFactory = factory;
  defaultEnginePromise = null;
}

export class ScultaEngine {
  constructor(exports, onTrap = null) {
    this.exports = exports;
    this._onTrap = onTrap;
    this._trapped = false;
  }

  _run(fn) {
    try {
      return fn();
    } catch (err) {
      if (isWasmTrap(err)) {
        this._trapped = true;
        if (typeof this._onTrap === "function") {
          this._onTrap(this);
        }
      }
      throw err;
    }
  }

  spec({ dialect = "pipe", gbnf = false } = {}) {
    const code = parseDialectCode(dialect);
    return this._run(() => this.exports.Spec(code, Boolean(gbnf)));
  }

  specTopic(topic) {
    return this._run(() => this.exports.SpecTopic(String(topic)));
  }

  createSession() {
    const id = this._run(() => this.exports.CreateSession());
    return new ScultaSession(this, id);
  }
}

export class ScultaSession {
  constructor(engine, id) {
    this._engine = engine;
    this._id = id;
    this._freed = false;
    this._unit = "m";
  }

  _checkOpen() {
    if (this._freed) {
      throw new Error("ScultaSession has been freed");
    }
  }

  setUnit(unit) {
    this._checkOpen();
    const canonical = this._engine._run(() => this._engine.exports.SetUnit(this._id, String(unit)));
    this._unit = canonical;
    return canonical;
  }

  eval(code, { dialect = "pipe", strict = true, unit } = {}) {
    this._checkOpen();
    const prevUnit = this._unit;
    let unitChanged = false;
    if (unit != null) {
      this.setUnit(unit);
      unitChanged = true;
    }
    try {
      const json = this._engine._run(() =>
        this._engine.exports.Eval(this._id, String(code), parseDialectCode(dialect), Boolean(strict))
      );
      return JSON.parse(json);
    } catch (err) {
      if (unitChanged && !this._engine._trapped) {
        try {
          this.setUnit(prevUnit);
        } catch {
          // Preserve original eval error
        }
      }
      throw err;
    }
  }

  inspect() {
    this._checkOpen();
    return JSON.parse(this._engine._run(() => this._engine.exports.Inspect(this._id)));
  }

  inspectPart(part) {
    this._checkOpen();
    return this._engine._run(() => this._engine.exports.InspectPart(this._id, String(part || "")));
  }

  syncStatus() {
    this._checkOpen();
    return JSON.parse(this._engine._run(() => this._engine.exports.SyncStatus(this._id)));
  }

  lint({ includeRawBox = false } = {}) {
    this._checkOpen();
    return JSON.parse(this._engine._run(() => this._engine.exports.Lint(this._id, Boolean(includeRawBox))));
  }

  invariants(part = "") {
    this._checkOpen();
    return JSON.parse(this._engine._run(() => this._engine.exports.Invariants(this._id, String(part || ""))));
  }

  tx(action, tag = "default") {
    this._checkOpen();
    const res = this._engine._run(() =>
      this._engine.exports.Tx(this._id, String(action), String(tag || "default"))
    );
    if (action === "reset") {
      this._unit = "m";
    }
    return res;
  }

  exportBytes(format, { part = "", size = 512, view = "quad" } = {}) {
    this._checkOpen();
    const raw = this._engine._run(() =>
      this._engine.exports.ExportPart(this._id, String(format), String(part || ""), size >>> 0, String(view || "quad"))
    );
    return raw instanceof Uint8Array ? raw : new Uint8Array(raw);
  }

  exportSceneBytes(format = "glb", { size = 512, view = "quad" } = {}) {
    this._checkOpen();
    const raw = this._engine._run(() =>
      this._engine.exports.ExportScene(this._id, String(format), size >>> 0, String(view || "quad"))
    );
    return raw instanceof Uint8Array ? raw : new Uint8Array(raw);
  }

  exportScenePngBytes(size = 512, view = "quad") {
    return this.exportSceneBytes("png", { size, view });
  }

  exportViewPngBytes({ part = "", size = 512, view = "quad", scene = false } = {}) {
    return scene
      ? this.exportSceneBytes("png", { size, view })
      : this.exportBytes("png", { part, size, view });
  }

  exportSceneSvg() {
    this._checkOpen();
    return this._engine._run(() => this._engine.exports.ExportSceneSvg(this._id));
  }

  free() {
    if (!this._freed) {
      this._freed = true;
      if (!this._engine._trapped) {
        this._engine._run(() => this._engine.exports.FreeSession(this._id));
      }
    }
  }
}

async function createDotnetExports() {
  if (typeof runtimeFactory === "function") {
    return await runtimeFactory();
  }
  const { dotnet } = await import("./_framework/dotnet.js");
  const { getAssemblyExports, getConfig } = await dotnet.create();
  const config = getConfig();
  const exports = await getAssemblyExports(config.mainAssemblyName);
  return exports.Sculta.Wasm.ScultaWasmExports;
}

export async function loadForma({ fresh = false } = {}) {
  if (!fresh && defaultEnginePromise) {
    const existing = await defaultEnginePromise;
    if (!existing._trapped) {
      return existing;
    }
    defaultEnginePromise = null;
  }

  let loader;
  const evict = () => {
    if (defaultEnginePromise === loader) {
      defaultEnginePromise = null;
    }
  };

  loader = createDotnetExports().then((exports) => new ScultaEngine(exports, evict));
  loader.catch(evict);

  if (!fresh) {
    defaultEnginePromise = loader;
  }
  return await loader;
}

export async function evalPipe(code, opts = {}) {
  const engine = await loadForma();
  const s = engine.createSession();
  try {
    return s.eval(code, opts);
  } finally {
    s.free();
  }
}

export async function exportMesh(code, format = "glb", opts = {}) {
  const engine = await loadForma();
  const s = engine.createSession();
  try {
    s.eval(code, opts);
    return opts.scene
      ? s.exportSceneBytes(format, opts)
      : s.exportBytes(format, opts);
  } finally {
    s.free();
  }
}

export async function renderPng(code, size = 512, opts = {}) {
  return exportMesh(code, "png", { ...opts, size });
}

export async function drawSvg(code, opts = {}) {
  const bytes = await exportMesh(code, "svg", opts);
  return new TextDecoder().decode(bytes);
}

export async function getSpec(opts = {}) {
  const engine = await loadForma();
  return engine.spec(opts);
}

export async function getSpecTopic(topic) {
  const engine = await loadForma();
  return engine.specTopic(topic);
}

