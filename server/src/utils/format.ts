import { z } from "zod";

/**
 * Compact tool output.
 *
 * MCP tool results are read by a model, not by a parser, so indentation,
 * nulls, duplicated ids and escaped JSON only cost tokens. Everything below
 * keeps the payload semantically identical while shrinking it:
 *  - single-line JSON (no `null, 2`),
 *  - null/undefined and empty arrays/objects are dropped,
 *  - numbers are rounded (mm-level precision is enough),
 *  - nested JSON strings are unwrapped (Revit used to double-encode results),
 *  - `uniqueId` and the duplicated `properties.ElementId` are dropped in
 *    summary mode.
 */

export type Detail = "summary" | "full";

export const detailSchema = z
  .enum(["summary", "full"])
  .default("summary")
  .describe("summary (default) or full");

const MAX_TEXT_CHARS = 200_000;

function looksLikeJson(value: string): boolean {
  const text = value.trimStart();
  if (text.length < 2) return false;
  const first = text[0];
  const last = text[text.length - 1];
  return (first === "{" && last === "}") || (first === "[" && last === "]");
}

function tryParseJson(value: string): unknown {
  if (!looksLikeJson(value)) return undefined;
  try {
    return JSON.parse(value);
  } catch {
    return undefined;
  }
}

export function clean(
  value: unknown,
  detail: Detail = "summary",
  parentKey = ""
): unknown {
  if (value === null || value === undefined) return undefined;

  switch (typeof value) {
    case "number":
      if (!Number.isFinite(value)) return undefined;
      return Number.isInteger(value) ? value : Math.round(value * 1000) / 1000;
    case "string": {
      if (detail === "summary" && value.trim() === "") return undefined;
      const parsed = tryParseJson(value);
      return parsed === undefined ? value : clean(parsed, detail, parentKey);
    }
    case "boolean":
      return value;
    case "bigint":
      return Number(value);
    case "object":
      break;
    default:
      return undefined;
  }

  if (Array.isArray(value)) {
    const items = value
      .map((item) => clean(item, detail, parentKey))
      .filter((item) => item !== undefined);
    return items.length ? items : undefined;
  }

  const source = value as Record<string, unknown>;
  const out: Record<string, unknown> = {};

  for (const [key, raw] of Object.entries(source)) {
    if (detail === "summary") {
      if (key === "uniqueId" || key === "UniqueId") continue;
      if (parentKey.toLowerCase() === "properties" && key === "ElementId") continue;
    }
    const item = clean(raw, detail, key);
    if (item !== undefined) out[key] = item;
  }

  return Object.keys(out).length ? out : undefined;
}

export function roundTo(value: number, digits = 2): number {
  if (!Number.isFinite(value)) return 0;
  const factor = 10 ** digits;
  return Math.round(value * factor) / factor;
}

export function json(value: unknown, detail: Detail = "summary"): string {
  let text: string;
  try {
    text = JSON.stringify(clean(value, detail) ?? null) as string;
  } catch {
    text = JSON.stringify({ error: "result is not serializable" });
  }

  if (text.length > MAX_TEXT_CHARS) {
    return JSON.stringify({
      truncated: true,
      chars: text.length,
      preview: text.slice(0, MAX_TEXT_CHARS),
    });
  }

  return text;
}

export function toolResult(value: unknown, detail: Detail = "summary") {
  return {
    content: [{ type: "text" as const, text: json(value, detail) }],
  };
}
