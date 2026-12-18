import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import fs from "fs";
import path from "path";
import { fileURLToPath } from "url";

const nonToolFiles = new Set(["modify_element", "search_modules", "use_module"]);

const READ: readonly string[] = [
  "model_survey", "get_element_parameters", "get_warnings", "get_current_view_info",
  "get_current_view_elements", "get_selected_elements", "get_available_family_types",
  "export_room_data", "get_material_quantities", "analyze_model_statistics", "query_stored_data",
  "get_project_info", "check_model_health", "find_untagged_elements", "find_undimensioned_elements",
  "export_schedule", "get_linked_elements", "get_compound_structure", "get_worksets", "load_selection",
];

const LITE: readonly string[] = [
  "model_survey", "get_current_view_info", "get_current_view_elements", "get_selected_elements",
  "get_element_parameters", "create_level", "create_walls_batch", "draw_level",
  "create_line_based_element", "create_point_based_element", "create_surface_based_element",
  "place_openings_batch", "create_room", "create_text_note", "create_filled_region",
  "delete_element", "operate_element", "set_view_crop",
];

const CORE: readonly string[] = [
  "send_code_to_revit", "model_survey", "get_element_parameters", "set_element_parameters",
  "get_current_view_info", "get_current_view_elements", "get_available_family_types", "get_selected_elements",
  "create_level", "create_line_based_element", "create_walls_batch", "draw_level",
  "create_point_based_element", "create_surface_based_element", "place_openings", "place_openings_batch",
  "create_room", "delete_element", "operate_element", "create_view", "set_view_crop",
  "create_schedule", "export_schedule", "load_family", "manage_links", "set_compound_structure",
  "set_element_workset", "save_selection", "navigate_view", "create_text_note", "create_filled_region",
  "override_graphics", "create_views_from_rooms", "get_linked_elements", "get_compound_structure", "get_worksets",
];

const DRAW: readonly string[] = [
  ...CORE,
  "create_dimensions", "create_grid", "create_structural_framing_system", "color_elements",
  "tag_all_rooms", "tag_all_walls", "create_sheet", "place_viewport", "batch_export",
  "get_project_info", "check_model_health", "find_untagged_elements", "find_undimensioned_elements",
];

const PROFILES: Record<string, readonly string[]> = { read: READ, lite: LITE, core: CORE, draw: DRAW };

export const CONTROL_TOOL_NAME = "set_profile";

interface ResolvedProfile { label: string; allowed: Set<string> | null; }

const registerFns = new Map<string, (server: McpServer) => void>();
const registeredNames = new Set<string>();
let currentLabel = "core";
let currentAllowed: Set<string> | null = new Set(CORE);

export function activeProfileLabel(): string { return currentLabel; }
export function activeProfileCount(): number { return registeredNames.size; }

function resolveProfile(raw: string | undefined): ResolvedProfile {
  const value = (raw ?? "").trim().toLowerCase();
  if (!value) return { label: "core", allowed: new Set(CORE) };
  if (value === "full" || value === "all") return { label: "full", allowed: null };
  if (Object.prototype.hasOwnProperty.call(PROFILES, value)) {
    return { label: value, allowed: new Set(PROFILES[value]) };
  }
  if (value.includes(",")) {
    const allowed = new Set<string>();
    for (const token of value.split(",")) {
      const name = token.trim();
      if (!name) continue;
      if (Object.prototype.hasOwnProperty.call(PROFILES, name)) {
        for (const tool of PROFILES[name]) allowed.add(tool);
      } else allowed.add(name);
    }
    if (allowed.size > 0) return { label: "custom", allowed };
  }
  console.error("Unknown REVIT_MCP_PROFILE " + value + "; falling back to core. Available: read, lite, core, draw, full, or comma-separated tool list.");
  return { label: "core", allowed: new Set(CORE) };
}

function profileFilePath(): string {
  try {
    if (process.env.REVIT_MCP_PROFILE_FILE) return process.env.REVIT_MCP_PROFILE_FILE;
    const appData = process.env.APPDATA;
    if (appData) return path.join(appData, "revit_mcp_plugin", "revit-mcp-profile.txt");
  } catch { /* best effort */ }
  try {
    return path.join(path.dirname(fileURLToPath(import.meta.url)), "..", ".revit-mcp-profile");
  } catch { return ""; }
}

function readPersistedProfile(): string | undefined {
  try {
    const file = profileFilePath();
    if (!file || !fs.existsSync(file)) return undefined;
    const value = fs.readFileSync(file, "utf8").trim();
    return value.length ? value : undefined;
  } catch { return undefined; }
}

function persistProfile(value: string): boolean {
  try {
    const file = profileFilePath();
    if (!file) return false;
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(file, value.trim(), "utf8");
    return true;
  } catch { return false; }
}
function unregisterTool(server: McpServer, name: string): boolean {
  try {
    const root = server as unknown as Record<string, unknown>;
    const map = root._registeredTools as Record<string, unknown> | undefined;
    if (map && name in map) {
      delete map[name];
      registeredNames.delete(name);
      return true;
    }
  } catch { /* SDK internals changed */ }
  return false;
}

function notifyListChanged(server: McpServer): void {
  try {
    const root = server as unknown as Record<string, unknown>;
    if (typeof root.sendToolListChanged === "function") root.sendToolListChanged();
    else if (root.server && typeof (root.server as any).sendToolListChanged === "function") {
      (root.server as any).sendToolListChanged();
    }
  } catch { /* client may not honor the notification */ }
}

export function applyProfile(
  server: McpServer,
  raw: string | undefined,
  persist = false
): { previous: string; profile: string; registered: number; removed: string[]; added: string[]; persisted: boolean } {
  const previous = currentLabel;
  const resolved = resolveProfile(raw);
  const target = resolved.allowed ?? new Set([...registerFns.keys()].filter((n) => n !== CONTROL_TOOL_NAME));

  const removed: string[] = [];
  const added: string[] = [];

  for (const name of Array.from(registeredNames)) {
    if (name === CONTROL_TOOL_NAME || target.has(name)) continue;
    if (unregisterTool(server, name)) removed.push(name);
  }

  for (const name of target) {
    if (registeredNames.has(name) || !registerFns.has(name)) continue;
    try {
      registerFns.get(name)!(server);
      registeredNames.add(name);
      added.push(name);
    } catch (error) {
      console.error("Failed to register " + name + ": " + (error instanceof Error ? error.message : String(error)));
    }
  }

  currentLabel = resolved.label;
  currentAllowed = resolved.allowed;
  const persisted = persist ? persistProfile(resolved.label) : false;

  if (added.length > 0 || removed.length > 0) notifyListChanged(server);

  return { previous, profile: resolved.label, registered: registeredNames.size, removed, added, persisted };
}
function registerControlTool(server: McpServer): void {
  server.tool(
    CONTROL_TOOL_NAME,
    "Switch the tool profile without restarting the MCP server or Revit: read, lite, core, draw, full, or a comma-separated tool list. Persists for restarts.",
    { profile: z.string().min(1).describe("read, lite, core, draw, full, or comma-separated tool names.") },
    async (args) => {
      const result = applyProfile(server, (args.profile ?? "").trim(), true);
      return {
        content: [{
          type: "text",
          text: JSON.stringify({
            ok: true, previous: result.previous, profile: result.profile, registered: result.registered,
            removed: result.removed, added: result.added, persisted: result.persisted,
            note: "Clients that cache the tool list may need to re-list tools.",
          }),
        }],
      };
    }
  );
  registeredNames.add(CONTROL_TOOL_NAME);
}

export async function registerTools(server: McpServer): Promise<void> {
  const __filename = fileURLToPath(import.meta.url);
  const __dirname = path.dirname(__filename);

  const files = fs.readdirSync(__dirname).filter(
    (file) =>
      (file.endsWith(".ts") || file.endsWith(".js")) &&
      file !== "index.ts" && file !== "index.js" &&
      file !== "register.ts" && file !== "register.js" &&
      !nonToolFiles.has(file.replace(/\.(ts|js)$/, ""))
  );

  for (const file of files) {
    const baseName = file.replace(/\.(ts|js)$/, "");
    try {
      const importPath = "./" + baseName + ".js";
      const module = await import(importPath);
      const registerFunctionName = Object.keys(module).find(
        (key) => key.startsWith("register") && typeof module[key] === "function"
      );
      if (registerFunctionName) {
        registerFns.set(baseName, module[registerFunctionName] as (server: McpServer) => void);
      } else {
        console.warn("No register function found in " + file);
      }
    } catch (error) {
      console.error("Failed to import " + file + ":", error);
    }
  }

  registerControlTool(server);

  const startupProfile = (process.env.REVIT_MCP_PROFILE ?? "").trim() || readPersistedProfile();
  const resolved = resolveProfile(startupProfile || undefined);
  currentLabel = resolved.label;
  currentAllowed = resolved.allowed;

  const initial = resolved.allowed ?? new Set([...registerFns.keys()].filter((n) => n !== CONTROL_TOOL_NAME));
  for (const name of initial) {
    if (!registerFns.has(name)) continue;
    try {
      registerFns.get(name)!(server);
      registeredNames.add(name);
    } catch (error) {
      console.error("Failed to register " + name + ": " + (error instanceof Error ? error.message : String(error)));
    }
  }

  const startMsg = "Revit MCP profile " + currentLabel + ": " +
    (registeredNames.size - 1) + " tool(s) registered (" + registerFns.size + " available)" +
    (startupProfile ? " from " + startupProfile : "");
  console.error(startMsg);
}