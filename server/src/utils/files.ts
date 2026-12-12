import fs from "fs";
import os from "os";
import path from "path";

/**
 * Large read results (rooms, materials, statistics) are written to disk and
 * only a summary is returned to the model. The path is stable per document
 * and kind, so a follow-up call can read the same file again.
 */
export const RESULT_DIR = path.join(os.tmpdir(), "revit-mcp");

export const FT2_TO_M2 = 0.09290304;
export const FT3_TO_M3 = 0.028316846592;

function slug(value: string | undefined): string {
  const text = (value || "model").trim();
  const cleaned = text
    .replace(/[^\p{L}\p{N}._-]+/gu, "-")
    .replace(/-+/g, "-")
    .replace(/^-|-$/g, "");
  return (cleaned || "model").slice(0, 60);
}

export interface SavedResult {
  file: string;
  bytes: number;
}

export function saveResult(kind: string, docTitle: string | undefined, data: unknown): SavedResult {
  fs.mkdirSync(RESULT_DIR, { recursive: true });

  const file = path.join(RESULT_DIR, `${slug(docTitle)}-${kind}.json`);
  const text = JSON.stringify(data, null, 2);

  fs.writeFileSync(file, text, "utf8");

  return { file, bytes: Buffer.byteLength(text, "utf8") };
}

/** Command results carry a human message; warnings only matter when it failed. */
export function warningsOf(payload: Record<string, any> | null | undefined): string[] {
  if (!payload || payload.success !== false) return [];
  const message = payload.message;
  return typeof message === "string" && message ? [message] : [];
}
