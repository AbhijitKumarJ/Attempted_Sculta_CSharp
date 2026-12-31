export type ScultaDialect = "pipe" | "compact";
export type ScultaUnit = "m" | "cm" | "mm" | "um" | "in" | "ft";
export type ScultaExportFormat = "glb" | "step" | "3mf" | "stl" | "obj" | "svg" | "png";
export type ScultaRenderView = "quad" | "front" | "back" | "right" | "left" | "top" | "iso";
export type ScultaSpecTopic = "deform" | "curves" | "uv" | "remesh" | "scene";

export interface ScultaSyncStatus {
  rev: number;
  stale_render: boolean;
  stale_export: boolean;
  last_rendered_rev?: number | null;
  last_exported_rev?: number | null;
  text: string;
}

export interface ScultaObservation {
  ok: boolean;
  elapsed_ms: number;
  revision: number;
  parts: Record<string, unknown>;
  diff: string;
  warnings: string[];
  text: string;
}

export interface ScultaLintReport {
  clean: boolean;
  findings: Array<{ severity: string; code: string; part: string; message: string }>;
  contacts: Array<{ part_a: string; part_b: string; kind: string; min_distance: number }>;
  text: string;
}

export class ScultaEngine {
  spec(opts?: { dialect?: ScultaDialect; gbnf?: boolean }): string;
  specTopic(topic: ScultaSpecTopic | string): string;
  createSession(): ScultaSession;
}

export class ScultaSession {
  setUnit(unit: ScultaUnit | string): string;
  eval(code: string, opts?: { dialect?: ScultaDialect; strict?: boolean; unit?: ScultaUnit | string }): ScultaObservation;
  inspect(): ScultaObservation;
  inspectPart(part: string): string;
  syncStatus(): ScultaSyncStatus;
  lint(opts?: { includeRawBox?: boolean }): ScultaLintReport;
  invariants(part?: string): Record<string, unknown>;
  tx(action: "checkpoint" | "rollback" | "undo" | "reset", tag?: string): string;
  exportBytes(format: ScultaExportFormat, opts?: { part?: string; size?: number; view?: ScultaRenderView }): Uint8Array;
  exportSceneBytes(format?: ScultaExportFormat, opts?: { size?: number; view?: ScultaRenderView }): Uint8Array;
  exportScenePngBytes(size?: number, view?: ScultaRenderView): Uint8Array;
  exportViewPngBytes(opts?: { part?: string; size?: number; view?: ScultaRenderView; scene?: boolean }): Uint8Array;
  exportSceneSvg(): string;
  free(): void;
}

export function loadForma(opts?: { fresh?: boolean }): Promise<ScultaEngine>;
export function evalPipe(code: string, opts?: { dialect?: ScultaDialect; strict?: boolean; unit?: ScultaUnit | string }): Promise<ScultaObservation>;
export function exportMesh(code: string, format?: ScultaExportFormat, opts?: { scene?: boolean; size?: number; view?: ScultaRenderView; unit?: ScultaUnit | string }): Promise<Uint8Array>;
export function renderPng(code: string, size?: number, opts?: { scene?: boolean; view?: ScultaRenderView }): Promise<Uint8Array>;
export function drawSvg(code: string, opts?: { scene?: boolean }): Promise<string>;
export function getSpec(opts?: { dialect?: ScultaDialect; gbnf?: boolean }): Promise<string>;
export function getSpecTopic(topic: ScultaSpecTopic | string): Promise<string>;

