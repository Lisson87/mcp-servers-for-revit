# mcp-server-for-revit

MCP server for interacting with Autodesk Revit through AI assistants like Claude.

This package is the MCP server component of [mcp-servers-for-revit](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit). It exposes Revit operations as MCP tools that AI clients can call. The server communicates with the [Revit plugin](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit) over WebSocket to execute commands inside Revit.

> [!NOTE]
> This server requires the mcp-servers-for-revit Revit plugin to be installed and running inside Revit. See the [full project README](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit) for setup instructions.

## Setup

**Claude Code**

```bash
claude mcp add mcp-server-for-revit -- npx -y mcp-server-for-revit
```

**Claude Desktop**

Claude Desktop → Settings → Developer → Edit Config → `claude_desktop_config.json`:

```json
{
    "mcpServers": {
        "mcp-server-for-revit": {
            "command": "npx",
            "args": ["-y", "mcp-server-for-revit"]
        }
    }
}
```

Restart Claude Desktop. When you see the hammer icon, the MCP server is connected.

## Supported Tools

Tool registration is limited by `REVIT_MCP_PROFILE`: `read` (20 tools), `lite` (18), `core` (36, default), `draw` (49) or `full` (59). The table below lists the full set. An explicit comma-separated list is also accepted.

The profile can be switched at runtime with the MCP tool `set_profile` (read, lite, core, draw, full, or a comma-separated tool list; persists for restarts): excluded tools are unregistered, new ones registered, and a tools/list_changed notification is sent. Revit and the MCP server process keep running; clients that cache the tool list may re-list on that notification. The active profile is persisted to %APPDATA%\revit_mcp_plugin\revit-mcp-profile.txt (overridable via env REVIT_MCP_PROFILE / REVIT_MCP_PROFILE_FILE), so a later server restart keeps it.

| Tool | Description |
| ---- | ----------- |
| `get_current_view_info` | Get current active view info |
| `get_element_parameters` | Read instance and type parameters |
| `get_warnings` | Model warnings grouped by message |
| `get_current_view_elements` | Get elements from the current active view |
| `get_available_family_types` | Get available family types in current project |
| `get_selected_elements` | Get currently selected elements |
| `get_material_quantities` | Calculate material quantities and takeoffs |
| `ai_element_filter` | Intelligent element querying tool for AI assistants |
| `analyze_model_statistics` | Analyze model complexity with element counts |
| `create_point_based_element` | Create point-based elements (door, window, furniture) |
| `create_line_based_element` | Create line-based elements (wall, beam, pipe) |
| `create_walls_batch` | Create walls in one call by segments |
| `draw_level` | Draw a floor in one call: levels, walls, openings, floors, rooms |
| `place_openings_batch` | Place doors/windows by host wall index |
| `create_surface_based_element` | Create surface-based elements (floor, ceiling, roof) |
| `create_grid` | Create a grid system with smart spacing generation |
| `create_level` | Create levels at specified elevations |
| `create_room` | Create and place rooms at specified locations |
| `create_dimensions` | Create dimension annotations in the current view |
| `create_sheet` | Create a sheet and place views |
| `place_viewport` | Place a view on a sheet |
| `batch_export` | Export sheets or views to PDF, DWG or DXF |
| `create_structural_framing_system` | Create a structural beam framing system |
| `delete_element` | Delete elements by ID |
| `operate_element` | Operate on elements (select, setColor, hide, etc.) |
| `set_element_parameters` | Set parameters on many elements |
| `color_elements` | Color elements based on a parameter value |
| `tag_all_walls` | Tag all walls in the current view |
| `tag_all_rooms` | Tag all rooms in the current view |
| `export_room_data` | Export all room data from the project |
| `store_project_data` | Store project metadata in local database |
| `store_room_data` | Store room metadata in local database |
| `query_stored_data` | Query stored project and room data |
| `send_code_to_revit` | Send C# code to Revit to execute |
| `get_project_info` | Project metadata, phases, worksets, links and levels |
| `check_model_health` | Model health score, warnings and cleanup recommendations |
| `find_untagged_elements` | Find elements without tags in a view |
| `find_undimensioned_elements` | Find elements without dimensions in a view |
| `create_schedule` | Create a native Revit schedule with fields and filters |
| `export_schedule` | Export a schedule to CSV, TSV or TXT |
| `create_view` | Create plan, section, elevation or 3D views |
| `set_view_crop` | Enable, disable or fit a view crop box |
| `load_family` | Load a family, list families or duplicate a type |
| `get_linked_elements` | Query elements from linked Revit models |
| `manage_links` | List, reload or unload Revit links |
| `get_compound_structure` | Read layered wall, floor, roof or ceiling structure |
| `set_compound_structure` | Replace compound structure layers |
| `get_worksets` | List worksets with element counts |
| `set_element_workset` | Move elements to a workset |
| `save_selection` | Save named element selection |
| `load_selection` | Load or list saved selections |
| `navigate_view` | Activate, zoom or close a view |
| `create_text_note` | Create text notes in views |
| `create_filled_region` | Create a filled region from boundary points |
| `override_graphics` | Set or reset element graphic overrides |
| `create_views_from_rooms` | Create callout, section or elevation views from rooms |
| `say_hello` | Display a greeting dialog in Revit (connection test) |

## Development

```bash
npm install
npm run build
```

## License

[MIT](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit/blob/main/LICENSE)
