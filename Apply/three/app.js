import { loadForma } from "./sculta-wasm.mjs";

const PRESETS = {
  flange: {
    unit: "mm",
    dialect: "pipe",
    code: `units("mm")

# Flanged Mounting Plate & Hollow Brass Boss
plate_w = 80
plate_d = 50
plate_t = 12
bore_r = 8

plate = box(plate_w, plate_d, plate_t, z0=0)
  | bevel(vertical, 6, segs=2)
  | cut(cyl(bore_r, plate_t + 8, segs=32, z0=-4))
  | mat("aluminum", color=(0.76, 0.80, 0.84), metallic=0.85, roughness=0.28)

boss = cyl(16, 10, segs=32, z0=plate_t)
  | cut(cyl(bore_r, 16, segs=32, z0=plate_t - 2))
  | mat("brass", color=(0.82, 0.66, 0.28), metallic=0.90, roughness=0.25)
`,
  },
  table: {
    unit: "mm",
    dialect: "pipe",
    code: `units("mm")

# Parametric Modern Hardwood Dining Table (Z-up, millimeters)
table_len = 1600      # [1000..2400, step=50] mm: Tabletop length (X)
table_wid = 850       # [600..1200, step=25] mm: Tabletop width (Y)
table_h = 750         # [680..780, step=10] mm: Total finished height (Z)
top_t = 40            # [25..60, step=5] mm: Tabletop slab thickness
leg_w = 60            # [45..90, step=5] mm: Square leg width
foot_h = 18           # [10..30, step=2] mm: Brass leveling glide height
apron_h = 100         # [70..140, step=5] mm: Recessed apron rail height
apron_t = 26          # [18..40, step=2] mm: Apron rail thickness
overhang_x = 110      # [60..220, step=10] mm: End overhang past legs
overhang_y = 85       # [50..160, step=5] mm: Side overhang past legs

lx = table_len / 2 - overhang_x - leg_w / 2
ly = table_wid / 2 - overhang_y - leg_w / 2
leg_h = table_h - top_t - foot_h
apron_z0 = table_h - top_t - apron_h
apron_len_x = 2 * lx - leg_w
apron_len_y = 2 * ly - leg_w

def make_leg(x, y) = box(leg_w, leg_w, leg_h, z0=foot_h, at=(x, y, 0)) | bevel(vertical, 6, segs=2) | mat("oak_apron", color=(0.56, 0.40, 0.24), metallic=0.0, roughness=0.52)
def make_foot(x, y) = cyl(26, foot_h, segs=32, z0=0, at=(x, y, 0)) | mat("brushed_brass", color=(0.82, 0.66, 0.28), metallic=0.90, roughness=0.26)

top = box(table_len, table_wid, top_t, z0=table_h - top_t)
  | bevel(vertical, 25, segs=3)
  | mat("walnut", color=(0.36, 0.22, 0.13), metallic=0.0, roughness=0.42)

leg_fl = make_leg(-lx, -ly)
leg_fr = make_leg(lx, -ly)
leg_bl = make_leg(-lx, ly)
leg_br = make_leg(lx, ly)

foot_fl = make_foot(-lx, -ly)
foot_fr = make_foot(lx, -ly)
foot_bl = make_foot(-lx, ly)
foot_br = make_foot(lx, ly)

apron_front = box(apron_len_x, apron_t, apron_h, z0=apron_z0, at=(0, -ly, 0)) | mat("oak_apron", color=(0.56, 0.40, 0.24), metallic=0.0, roughness=0.52)
apron_back = box(apron_len_x, apron_t, apron_h, z0=apron_z0, at=(0, ly, 0)) | mat("oak_apron", color=(0.56, 0.40, 0.24), metallic=0.0, roughness=0.52)
apron_left = box(apron_t, apron_len_y, apron_h, z0=apron_z0, at=(-lx, 0, 0)) | mat("oak_apron", color=(0.56, 0.40, 0.24), metallic=0.0, roughness=0.52)
apron_right = box(apron_t, apron_len_y, apron_h, z0=apron_z0, at=(lx, 0, 0)) | mat("oak_apron", color=(0.56, 0.40, 0.24), metallic=0.0, roughness=0.52)
`,
  },
  chair: {
    unit: "mm",
    dialect: "pipe",
    code: `units("mm")

# Parametric Modern Dining Chair (Z-up, millimeters)
seat_w = 460
seat_d = 440
seat_frame_h = 430
seat_t = 30
leg_w = 38
foot_h = 14
inset_x = 22
inset_y = 22

lx = seat_w / 2 - inset_x - leg_w / 2
ly = seat_d / 2 - inset_y - leg_w / 2
leg_h = seat_frame_h - seat_t - foot_h

def make_leg(x, y) = box(leg_w, leg_w, leg_h, z0=foot_h, at=(x, y, 0)) | bevel(vertical, 4, segs=2) | mat("oak", color=(0.58, 0.42, 0.25), metallic=0.0, roughness=0.50)
def make_foot(x, y) = cyl(17, foot_h, segs=32, z0=0, at=(x, y, 0)) | mat("brushed_brass", color=(0.82, 0.66, 0.28), metallic=0.90, roughness=0.26)

seat = box(seat_w, seat_d, seat_t, z0=seat_frame_h - seat_t)
  | bevel(vertical, 18, segs=3)
  | mat("walnut", color=(0.38, 0.24, 0.14), metallic=0.0, roughness=0.42)

leg_fl = make_leg(-lx, -ly)
leg_fr = make_leg(lx, -ly)
leg_bl = make_leg(-lx, ly)
leg_br = make_leg(lx, ly)

foot_fl = make_foot(-lx, -ly)
foot_fr = make_foot(lx, -ly)
foot_bl = make_foot(-lx, ly)
foot_br = make_foot(lx, ly)

str_z0 = 140
str_h = 26
str_t = 22
str_len_x = 2 * lx - leg_w
str_len_y = 2 * ly - leg_w

stretcher_l = box(str_t, str_len_y, str_h, z0=str_z0, at=(-lx, 0, 0)) | mat("oak", color=(0.58, 0.42, 0.25), metallic=0.0, roughness=0.50)
stretcher_r = box(str_t, str_len_y, str_h, z0=str_z0, at=(lx, 0, 0)) | mat("oak", color=(0.58, 0.42, 0.25), metallic=0.0, roughness=0.50)
stretcher_f = box(str_len_x, str_t, str_h, z0=str_z0, at=(0, -ly, 0)) | mat("oak", color=(0.58, 0.42, 0.25), metallic=0.0, roughness=0.50)
stretcher_b = box(str_len_x, str_t, str_h, z0=str_z0, at=(0, ly, 0)) | mat("oak", color=(0.58, 0.42, 0.25), metallic=0.0, roughness=0.50)

back_h = 430
stile_d = 34
rail_len = 2 * lx - leg_w
low_z0 = 530
low_h = 36
top_z0 = 776
top_h = 68
slat_h = top_z0 - (low_z0 + low_h)

stile_l = box(leg_w, stile_d, back_h, z0=seat_frame_h, at=(-lx, ly, 0)) | bevel(vertical, 4, segs=2) | mat("oak", color=(0.58, 0.42, 0.25), metallic=0.0, roughness=0.50)
stile_r = box(leg_w, stile_d, back_h, z0=seat_frame_h, at=(lx, ly, 0)) | bevel(vertical, 4, segs=2) | mat("oak", color=(0.58, 0.42, 0.25), metallic=0.0, roughness=0.50)

back_top = box(rail_len, 24, top_h, z0=top_z0, at=(0, ly, 0)) | mat("walnut", color=(0.38, 0.24, 0.14), metallic=0.0, roughness=0.42)
back_low = box(rail_len, 22, low_h, z0=low_z0, at=(0, ly, 0)) | mat("oak", color=(0.58, 0.42, 0.25), metallic=0.0, roughness=0.50)

slat_l = box(42, 14, slat_h, z0=low_z0 + low_h, at=(-86, ly, 0)) | mat("walnut", color=(0.38, 0.24, 0.14), metallic=0.0, roughness=0.42)
slat_c = box(42, 14, slat_h, z0=low_z0 + low_h, at=(0, ly, 0)) | mat("walnut", color=(0.38, 0.24, 0.14), metallic=0.0, roughness=0.42)
slat_r = box(42, 14, slat_h, z0=low_z0 + low_h, at=(86, ly, 0)) | mat("walnut", color=(0.38, 0.24, 0.14), metallic=0.0, roughness=0.42)

cushion_t = 30
cushion = box(416, 360, cushion_t, z0=seat_frame_h, at=(0, -22, 0))
  | bevel(vertical, 16, segs=3)
  | mat("linen", color=(0.82, 0.78, 0.70), metallic=0.0, roughness=0.88)
`,
  },
};

const MIME = {
  glb: "model/gltf-binary",
  step: "application/step",
  "3mf": "model/3mf",
  stl: "model/stl",
  obj: "text/plain",
  png: "image/png",
  svg: "image/svg+xml",
};

const statusEl = document.getElementById("runtime-status");
const metricsEl = document.getElementById("metrics-pill");
const presetEl = document.getElementById("preset-select");
const dialectEl = document.getElementById("dialect-select");
const unitEl = document.getElementById("unit-select");
const viewEl = document.getElementById("view-select");
const sizeEl = document.getElementById("size-select");
const editorEl = document.getElementById("code-editor");
const runBtn = document.getElementById("run-btn");
const txCheckpointBtn = document.getElementById("tx-checkpoint");
const txRollbackBtn = document.getElementById("tx-rollback");
const txUndoBtn = document.getElementById("tx-undo");
const txResetBtn = document.getElementById("tx-reset");
const previewImg = document.getElementById("preview-img");
const renderEmpty = document.getElementById("render-empty");
const blueprintImg = document.getElementById("blueprint-img");
const svgEmpty = document.getElementById("svg-empty");
const outputLog = document.getElementById("output-log");
const exportBtns = Array.from(document.querySelectorAll(".export-btn"));
const tabs = Array.from(document.querySelectorAll('[role="tab"]'));

let session = null;
let hasGeometry = false;
let pngUrl = null;
let svgUrl = null;
let lastLoadMs = 0;

function setBadge(state, text) {
  statusEl.className = `badge ${state}`;
  statusEl.textContent = text;
}

function setControlsEnabled(enabled) {
  runBtn.disabled = !enabled;
  txCheckpointBtn.disabled = !enabled;
  txRollbackBtn.disabled = !enabled;
  txUndoBtn.disabled = !enabled;
  txResetBtn.disabled = !enabled;
  for (const btn of exportBtns) {
    btn.disabled = !enabled || !hasGeometry;
  }
}

function appendLog(text) {
  outputLog.textContent = text;
}

function revokeUrl(url) {
  if (url) {
    URL.revokeObjectURL(url);
  }
}

function clearPreviews(message = "Scene is empty. Run the script to render.") {
  hasGeometry = false;
  revokeUrl(pngUrl);
  revokeUrl(svgUrl);
  pngUrl = null;
  svgUrl = null;
  previewImg.hidden = true;
  previewImg.removeAttribute("src");
  renderEmpty.hidden = false;
  renderEmpty.textContent = message;
  blueprintImg.hidden = true;
  blueprintImg.removeAttribute("src");
  svgEmpty.hidden = false;
  svgEmpty.textContent = message;
  for (const btn of exportBtns) {
    btn.disabled = true;
  }
}

function selectTab(targetTab) {
  for (const tab of tabs) {
    const active = tab === targetTab;
    tab.classList.toggle("active", active);
    tab.setAttribute("aria-selected", String(active));
    const panel = document.getElementById(tab.getAttribute("aria-controls"));
    panel.hidden = !active;
  }
}

for (const tab of tabs) {
  tab.addEventListener("click", () => selectTab(tab));
  tab.addEventListener("keydown", (ev) => {
    const idx = tabs.indexOf(tab);
    if (ev.key === "ArrowRight") {
      ev.preventDefault();
      const next = tabs[(idx + 1) % tabs.length];
      next.focus();
      selectTab(next);
    } else if (ev.key === "ArrowLeft") {
      ev.preventDefault();
      const prev = tabs[(idx - 1 + tabs.length) % tabs.length];
      prev.focus();
      selectTab(prev);
    }
  });
}

function renderOutputs(evalText = "", evalMs = null) {
  if (!session) return;

  const size = Number(sizeEl.value);
  const view = viewEl.value;

  const tRender0 = performance.now();
  const pngBytes = session.exportSceneBytes("png", { size, view });
  const tRender = performance.now() - tRender0;

  revokeUrl(pngUrl);
  pngUrl = URL.createObjectURL(new Blob([pngBytes], { type: "image/png" }));
  previewImg.src = pngUrl;
  previewImg.hidden = false;
  renderEmpty.hidden = true;

  const svgText = session.exportSceneSvg();
  revokeUrl(svgUrl);
  svgUrl = URL.createObjectURL(new Blob([svgText], { type: "image/svg+xml" }));
  blueprintImg.src = svgUrl;
  blueprintImg.hidden = false;
  svgEmpty.hidden = true;

  const lint = session.lint();
  const lintLine = lint.clean
    ? "LINT: OK (0 findings)"
    : `LINT:\n${lint.text}`;

  hasGeometry = true;
  for (const btn of exportBtns) {
    btn.disabled = false;
  }

  const timing = evalMs !== null
    ? `eval ${evalMs.toFixed(1)} ms · render ${tRender.toFixed(1)} ms`
    : `render ${tRender.toFixed(1)} ms`;
  metricsEl.textContent = timing;

  const sections = [];
  if (evalText) {
    sections.push(evalText);
  }
  sections.push(lintLine);
  sections.push(
    `TIMING: load=${lastLoadMs.toFixed(1)}ms` +
      (evalMs !== null ? `, eval=${evalMs.toFixed(1)}ms` : "") +
      `, render=${tRender.toFixed(1)}ms (${size}px ${view})`
  );
  appendLog(sections.join("\n\n"));
}

function runScript({ resetFirst = false } = {}) {
  if (!session) return;

  const code = editorEl.value;
  const dialect = dialectEl.value;
  const unit = unitEl.value;

  try {
    if (resetFirst) {
      session.tx("reset");
    }
    const t0 = performance.now();
    const res = session.eval(code, { dialect, strict: true, unit });
    const evalMs = performance.now() - t0;

    if (!res.ok) {
      setBadge("error", "Eval error");
      appendLog(`ERROR:\n${res.text}`);
      selectTab(document.getElementById("tab-log"));
      return;
    }

    renderOutputs(res.text, evalMs);
    setBadge("ready", `Ready (${lastLoadMs.toFixed(0)} ms load)`);
  } catch (err) {
    setBadge("error", "Error");
    appendLog(`ERROR:\n${err && err.message ? err.message : String(err)}`);
    selectTab(document.getElementById("tab-log"));
  }
}

function loadPreset(key, { execute = true } = {}) {
  const preset = PRESETS[key] || PRESETS.flange;
  editorEl.value = preset.code.trim();
  unitEl.value = preset.unit;
  dialectEl.value = preset.dialect;
  if (execute && session) {
    runScript({ resetFirst: true });
  }
}

function triggerDownload(format) {
  if (!session || !hasGeometry) return;

  const size = Number(sizeEl.value);
  const view = viewEl.value;
  const presetName = presetEl.value || "model";

  let blob;
  if (format === "svg") {
    const svg = session.exportSceneSvg();
    blob = new Blob([svg], { type: MIME.svg });
  } else {
    const bytes = session.exportSceneBytes(format, { size, view });
    blob = new Blob([bytes], { type: MIME[format] || "application/octet-stream" });
  }

  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = `${presetName}.${format}`;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

presetEl.addEventListener("change", () => loadPreset(presetEl.value, { execute: true }));
runBtn.addEventListener("click", () => runScript({ resetFirst: false }));

editorEl.addEventListener("keydown", (ev) => {
  if ((ev.ctrlKey || ev.metaKey) && ev.key === "Enter") {
    ev.preventDefault();
    runScript({ resetFirst: false });
  }
});

viewEl.addEventListener("change", () => {
  if (session && hasGeometry) {
    try {
      renderOutputs(session.inspect().text, null);
    } catch (err) {
      appendLog(`Render error: ${err.message || err}`);
    }
  }
});

sizeEl.addEventListener("change", () => {
  if (session && hasGeometry) {
    try {
      renderOutputs(session.inspect().text, null);
    } catch (err) {
      appendLog(`Render error: ${err.message || err}`);
    }
  }
});

txCheckpointBtn.addEventListener("click", () => {
  if (!session) return;
  try {
    const msg = session.tx("checkpoint", "user");
    appendLog(`${msg}\n\n${outputLog.textContent}`);
    setBadge("ready", "Checkpoint saved");
  } catch (err) {
    appendLog(`Checkpoint error: ${err.message || err}`);
  }
});

txRollbackBtn.addEventListener("click", () => {
  if (!session) return;
  try {
    const msg = session.tx("rollback", "user");
    const info = session.inspect();
    if (info.text && info.text.includes("parts=0")) {
      clearPreviews();
      appendLog(msg);
    } else {
      renderOutputs(msg, null);
    }
    setBadge("ready", "Rolled back");
  } catch (err) {
    setBadge("error", "Rollback failed");
    appendLog(`Rollback error: ${err.message || err}`);
    selectTab(document.getElementById("tab-log"));
  }
});

txUndoBtn.addEventListener("click", () => {
  if (!session) return;
  try {
    const msg = session.tx("undo");
    const info = session.inspect();
    if (info.text && info.text.includes("parts=0")) {
      clearPreviews();
      appendLog(msg);
    } else {
      renderOutputs(msg, null);
    }
    setBadge("ready", "Undone");
  } catch (err) {
    appendLog(`Undo error: ${err.message || err}`);
  }
});

txResetBtn.addEventListener("click", () => {
  if (!session) return;
  const msg = session.tx("reset");
  clearPreviews("Scene reset. Click Run & Render to rebuild.");
  metricsEl.textContent = "parts=0";
  appendLog(msg);
  setBadge("ready", "Scene reset");
});

for (const btn of exportBtns) {
  btn.addEventListener("click", () => triggerDownload(btn.dataset.format));
}

async function init() {
  loadPreset("flange", { execute: false });
  try {
    const t0 = performance.now();
    const engine = await loadForma();
    lastLoadMs = performance.now() - t0;
    session = engine.createSession();
    setControlsEnabled(true);
    setBadge("ready", `Ready (${lastLoadMs.toFixed(0)} ms load)`);
    runScript({ resetFirst: true });
  } catch (err) {
    setBadge("error", "WASM failed to load");
    renderEmpty.textContent = "Failed to load Sculta.Wasm. Make sure this folder is served over HTTP with application/wasm MIME type.";
    appendLog(err && err.stack ? err.stack : String(err));
    selectTab(document.getElementById("tab-log"));
  }
}

window.addEventListener("beforeunload", () => {
  revokeUrl(pngUrl);
  revokeUrl(svgUrl);
  if (session) {
    session.free();
    session = null;
  }
});

init();
