import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import fs from "fs";
import path from "path";
import { fileURLToPath } from "url";

/**
 * Tool profiles.
 *
 * Every tool definition is sent to the model on each request, so registering
 * all of them costs several thousand tokens even when a session only draws
 * walls and openings. REVIT_MCP_PROFILE selects a preset:
 *
 *   read  - audit only, no model changes
 *   core  - everyday drafting (default)
 *   draw  - core plus grids, dimensions, framing, tags
 *   full  - every tool
 *
 * A comma-separated list is also accepted, e.g.
 * REVIT_MCP_PROFILE=core,analyze_model_statistics
 */

const CORE = [
  "send_code_to_revit",
  "model_survey",
  "get_element_parameters",
  "set_element_parameters",
  "get_current_view_info",
  "get_current_view_elements",
  "get_available_family_types",
  "get_selected_elements",
  "create_level",
  "create_line_based_element",
  "create_walls_batch",
  "draw_level",
  "create_point_based_element",
  "create_surface_based_element",
  "place_openings",
  "place_openings_batch",
  "create_room",
  "delete_element",
  "operate_element",
  "create_view",
  "set_view_crop",
  "create_schedule",
  "export_schedule",
  "load_family",
  "manage_links",
  "set_compound_structure",
  "set_element_workset",
  "save_selection",
  "navigate_view",
  "create_text_note",
  "create_filled_region",
  "override_graphics",
  "create_views_from_rooms",
  "get_linked_elements",
  "get_compound_structure",
  "get_worksets",
];

const READ = [
  "model_survey",
  "get_element_parameters",
  "get_warnings",
  "get_current_view_info",
  "get_current_view_elements",
  "get_selected_elements",
  "get_available_family_types",
  "export_room_data",
  "get_material_quantities",
  "analyze_model_statistics",
  "query_stored_data",
  "get_project_info",
  "check_model_health",
  "find_untagged_elements",
  "find_undimensioned_elements",
  "export_schedule",
  "get_linked_elements",
  "get_compound_structure",
  "get_worksets",
  "load_selection",
];

const DRAW = [
  ...CORE,
  "create_dimensions",
  "create_grid",
  "create_structural_framing_system",
  "color_elements",
  "tag_all_rooms",
  "tag_all_walls",
  "create_sheet",
  "place_viewport",
  "batch_export",
  "get_project_info",
  "check_model_health",
  "find_untagged_elements",
  "find_undimensioned_elements",
];

const PROFILES: Record<string, readonly string[]> = {
  read: READ,
  core: CORE,
  draw: DRAW,
};

interface ResolvedProfile {
  label: string;
  allowed: Set<string> | null;
}

export function resolveProfile(raw: string | undefined): ResolvedProfile {
  const value = (raw ?? "").trim().toLowerCase();

  if (!value) {
    return { label: "core", allowed: new Set(CORE) };
  }

  if (value === "full" || value === "all") {
    return { label: "full", allowed: null };
  }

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
      } else {
        allowed.add(name);
      }
    }
    if (allowed.size > 0) {
      return { label: "custom", allowed };
    }
  }

  console.error(
    `Unknown REVIT_MCP_PROFILE "${value}"; falling back to "core". ` +
      `Available: read, core, draw, full, or a comma-separated tool list.`
  );
  return { label: "core", allowed: new Set(CORE) };
}

export async function registerTools(server: McpServer) {
  const __filename = fileURLToPath(import.meta.url);
  const __dirname = path.dirname(__filename);

  const files = fs.readdirSync(__dirname);

  // Files that live in the tools directory but are not MCP tools.
  const nonToolFiles = new Set(["modify_element", "search_modules", "use_module"]);

  const toolFiles = files.filter(
    (file) =>
      (file.endsWith(".ts") || file.endsWith(".js")) &&
      file !== "index.ts" &&
      file !== "index.js" &&
      file !== "register.ts" &&
      file !== "register.js" &&
      !nonToolFiles.has(file.replace(/\.(ts|js)$/, ""))
  );

  const profile = resolveProfile(process.env.REVIT_MCP_PROFILE);
  const available = new Set(toolFiles.map((file) => file.replace(/\.(ts|js)$/, "")));

  if (profile.allowed) {
    const missing = [...profile.allowed].filter((name) => !available.has(name));
    if (missing.length > 0) {
      console.error(`Unknown tool name(s) in REVIT_MCP_PROFILE: ${missing.join(", ")}`);
    }
  }

  let registered = 0;

  for (const file of toolFiles) {
    const baseName = file.replace(/\.(ts|js)$/, "");
    if (profile.allowed && !profile.allowed.has(baseName)) {
      continue;
    }

    try {
      const importPath = `./${baseName}.js`;
      const module = await import(importPath);

      const registerFunctionName = Object.keys(module).find(
        (key) => key.startsWith("register") && typeof module[key] === "function"
      );

      if (registerFunctionName) {
        module[registerFunctionName](server);
        registered += 1;
      } else {
        console.warn(`No register function found in ${file}`);
      }
    } catch (error) {
      console.error(`Failed to register ${file}:`, error);
    }
  }

  console.error(
    `Revit MCP profile "${profile.label}": ${registered} tool(s) registered` +
      (profile.allowed ? ` of ${toolFiles.length}` : "")
  );
}
