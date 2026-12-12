import { z } from "zod";
import fs from "fs";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { detailSchema, toolResult } from "../utils/format.js";
import { loadDigest, loadDigestAtOrBefore, saveDigest } from "../database/modelDigest.js";

const SURVEY_CODE = [
  "var doc = document;",
  "double MM = 1.0 / 304.8;",
  "Func<Element, string, Parameter> P = (e, nm) => { foreach (Parameter pp in e.Parameters) { if (pp.Definition.Name == nm) return pp; } return null; };",
  "var res = new Dictionary<string, object>();",
  "var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();",
  "res[\"levels\"] = levels.Select(l => new Dictionary<string, object> { { \"name\", l.Name }, { \"elevationMM\", Math.Round(l.Elevation * 304.8) } }).ToList();",
  "var wallTypes = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().ToList();",
  "res[\"wallTypes\"] = wallTypes.Select(w => new Dictionary<string, object> { { \"id\", w.Id.Value }, { \"name\", w.Name }, { \"widthMM\", Math.Round(w.Width * 304.8) } }).ToList();",
  "res[\"floorTypes\"] = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().Select(f => new Dictionary<string, object> { { \"id\", f.Id.Value }, { \"name\", f.Name } }).ToList();",
  "res[\"roofTypes\"] = new FilteredElementCollector(doc).OfClass(typeof(RoofType)).Cast<RoofType>().Select(f => new Dictionary<string, object> { { \"id\", f.Id.Value }, { \"name\", f.Name } }).ToList();",
  "var doors = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Doors).WhereElementIsNotElementType().Cast<FamilyInstance>().ToList();",
  "var windows = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Windows).WhereElementIsNotElementType().Cast<FamilyInstance>().ToList();",
  "Func<IEnumerable<FamilyInstance>, List<object>> symInfo = (instances) => {",
  "  var outList = new List<object>();",
  "  var groups = instances.GroupBy(i => i.Symbol.Id.Value).ToList();",
  "  foreach (var g in groups) {",
  "    var s = g.First().Symbol;",
  "    var wp = P(s, \"Ширина\"); if (wp == null) wp = P(s, \"Width\");",
  "    var hp = P(s, \"Высота\"); if (hp == null) hp = P(s, \"Height\");",
  "    outList.Add(new Dictionary<string, object> { { \"id\", s.Id.Value }, { \"family\", s.Family.Name }, { \"type\", s.Name }, { \"widthMM\", wp != null ? Math.Round(wp.AsDouble() * 304.8) : -1 }, { \"heightMM\", hp != null ? Math.Round(hp.AsDouble() * 304.8) : -1 }, { \"count\", g.Count() } });",
  "  }",
  "  return outList;",
  "};",
  "res[\"doorSymbols\"] = symInfo(doors);",
  "res[\"windowSymbols\"] = symInfo(windows);",
  "res[\"counts\"] = new Dictionary<string, object> { { \"walls\", new FilteredElementCollector(doc).OfClass(typeof(Wall)).WhereElementIsNotElementType().GetElementCount() }, { \"doors\", doors.Count }, { \"windows\", windows.Count }, { \"floors\", new FilteredElementCollector(doc).OfClass(typeof(Floor)).WhereElementIsNotElementType().GetElementCount() }, { \"roofs\", new FilteredElementCollector(doc).OfClass(typeof(RoofBase)).WhereElementIsNotElementType().GetElementCount() }, { \"rooms\", new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().GetElementCount() } };",
  "res[\"doc\"] = doc.Title;",
  "return res;",
].join("\n");

const STAMP_CODE = [
  "var d = document;",
  "return new Dictionary<string, object> { { \"title\", d.Title }, { \"path\", d.PathName }, { \"modified\", d.IsModified } };",
].join("\n");

function unwrap(response: any): any {
  let value =
    response && typeof response === "object" && "result" in response ? response.result : response;

  if (typeof value === "string") {
    try {
      value = JSON.parse(value);
    } catch {
      // keep the string as is
    }
  }

  return value ?? {};
}

async function callCode(code: string): Promise<any> {
  const response = await withRevitConnection((revitClient) =>
    revitClient.sendCommand("send_code_to_revit", {
      code,
      parameters: [],
      transactionMode: "none",
    })
  );

  return unwrap(response);
}

interface Stamp {
  title: string;
  path: string;
  modified: boolean;
}

async function fetchStamp(): Promise<Stamp> {
  const result = await callCode(STAMP_CODE);
  return {
    title: typeof result.title === "string" && result.title ? result.title : "model",
    path: typeof result.path === "string" ? result.path : "",
    modified: Boolean(result.modified),
  };
}

async function fetchSurvey(): Promise<any> {
  const result = await callCode(SURVEY_CODE);
  if (!result || typeof result !== "object") {
    throw new Error("model_survey returned no data");
  }
  return result;
}

function itemName(item: any): string {
  if (!item) return "";
  if (item.name) return String(item.name);
  if (item.family || item.type) return `${item.family ?? ""}:${item.type ?? ""}`;
  return String(item.id ?? "");
}

function listView(
  list: any,
  filter: string,
  limit: number,
  key: (item: any) => string
): { items: any[]; total: number } {
  const all = Array.isArray(list) ? list : [];
  const matched = filter ? all.filter((item) => key(item).toLowerCase().includes(filter)) : all;
  const items = limit > 0 ? matched.slice(0, limit) : matched;
  return { items, total: matched.length };
}

function buildView(
  digest: any,
  args: { filter?: string; limit?: number },
  meta: { cached: boolean; capturedAt: number; stale: boolean }
) {
  const filter = (args.filter ?? "").trim().toLowerCase();
  const limit = args.limit ?? 50;

  const levels = listView(digest.levels, filter, limit, (item) => String(item.name ?? ""));
  const wallTypes = listView(digest.wallTypes, filter, limit, (item) => String(item.name ?? ""));
  const floorTypes = listView(digest.floorTypes, filter, limit, (item) => String(item.name ?? ""));
  const roofTypes = listView(digest.roofTypes, filter, limit, (item) => String(item.name ?? ""));
  const doorSymbols = listView(digest.doorSymbols, filter, limit, itemName);
  const windowSymbols = listView(digest.windowSymbols, filter, limit, itemName);

  const totals: Record<string, number> = {};
  const lists: Array<[string, { items: any[]; total: number }]> = [
    ["levels", levels],
    ["wallTypes", wallTypes],
    ["floorTypes", floorTypes],
    ["roofTypes", roofTypes],
    ["doorSymbols", doorSymbols],
    ["windowSymbols", windowSymbols],
  ];
  for (const [name, view] of lists) {
    if (view.total > view.items.length) totals[name] = view.total;
  }

  const result: Record<string, unknown> = {
    doc: digest.doc,
    levels: levels.items,
    wallTypes: wallTypes.items,
    floorTypes: floorTypes.items,
    roofTypes: roofTypes.items,
    doorSymbols: doorSymbols.items,
    windowSymbols: windowSymbols.items,
    counts: digest.counts,
    cached: meta.cached,
    capturedAt: new Date(meta.capturedAt).toISOString(),
  };

  if (meta.stale) result.stale = true;
  if (Object.keys(totals).length) result.totals = totals;

  return result;
}

function diffDigests(before: any, after: any) {
  const keys: Array<[string, (item: any) => string]> = [
    ["levels", itemName],
    ["wallTypes", itemName],
    ["floorTypes", itemName],
    ["roofTypes", itemName],
    ["doorSymbols", itemName],
    ["windowSymbols", itemName],
  ];

  const changes: Record<string, { added: string[]; removed: string[] }> = {};

  for (const [key, name] of keys) {
    const previous = new Set<string>((before?.[key] ?? []).map(name));
    const current = new Set<string>((after?.[key] ?? []).map(name));

    const added = [...current].filter((item) => !previous.has(item)).slice(0, 50);
    const removed = [...previous].filter((item) => !current.has(item)).slice(0, 50);

    if (added.length || removed.length) {
      changes[key] = { added, removed };
    }
  }

  return changes;
}

export function registerModelSurveyTool(server: McpServer) {
  server.tool(
    "model_survey",
    "Model digest: levels, types, door/window symbols; cached per document.",
    {
      refresh: z.boolean().default(false).describe("Ignore the cache."),
      since: z.string().optional().describe("ISO time; return changes since then."),
      filter: z.string().optional().describe("Substring in type or level names."),
      limit: z.number().default(50).describe("Max items per list."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const stamp = await fetchStamp();
        const docKey = stamp.path
          ? stamp.path.toLowerCase()
          : `title:${stamp.title.toLowerCase()}`;

        let fileMtime = 0;
        if (stamp.path) {
          try {
            fileMtime = Math.round(fs.statSync(stamp.path).mtimeMs);
          } catch {
            fileMtime = 0;
          }
        }

        const cached = args.refresh ? null : loadDigest(docKey);
        const cacheValid =
          !!cached && (fileMtime === 0 || Math.abs(cached.fileMtime - fileMtime) < 1000);

        let digest: any;
        let capturedAt: number;
        const usedCache = cacheValid;

        if (cacheValid) {
          digest = cached!.digest;
          capturedAt = cached!.capturedAt;
        } else {
          digest = await fetchSurvey();
          capturedAt = saveDigest({
            docKey,
            title: stamp.title,
            path: stamp.path,
            fileMtime,
            digest,
          });
        }

        if (args.since) {
          const sinceMs = Date.parse(args.since);
          if (Number.isNaN(sinceMs)) {
            throw new Error(`since is not a valid date: ${args.since}`);
          }

          const baseline = loadDigestAtOrBefore(docKey, sinceMs);
          if (!baseline) {
            return toolResult({
              since: new Date(sinceMs).toISOString(),
              baseline: null,
              capturedAt: new Date(capturedAt).toISOString(),
              changes: {},
              note: "no snapshot at or before since",
            });
          }

          return toolResult({
            since: new Date(sinceMs).toISOString(),
            baseline: new Date(baseline.capturedAt).toISOString(),
            capturedAt: new Date(capturedAt).toISOString(),
            changes: diffDigests(baseline.digest, digest),
            cached: usedCache,
          });
        }

        return toolResult(
          buildView(digest, args, {
            cached: usedCache,
            capturedAt,
            stale: usedCache && stamp.modified,
          }),
          args.detail
        );
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: "model_survey failed: " + (error instanceof Error ? error.message : String(error)),
            },
          ],
        };
      }
    }
  );
}
