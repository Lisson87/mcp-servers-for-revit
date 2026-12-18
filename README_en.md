[![Cover](./assets/cover.png?v=2)](https://github.com/Lisson87/revit-draft-mcp)

**English** | [Русский](README.md)

# revit-draft-mcp

MCP server for Autodesk Revit: an AI client (Claude, Cline, MultiTool and others) reads the model, draws walls and openings, creates rooms and floors, and extracts data. Three parts: a TypeScript server, a Revit add-in in C#, and a command set built on the Revit API.

> revit-draft-mcp: batch drafting, tool profiles and token optimisations for the Revit MCP server. Based on [mcp-servers-for-revit](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit) (history kept).

## What changed in this fork

- **Compact output.** Single-line JSON without empty fields, `uniqueId` or duplicate `ElementId`; nested JSON is unwrapped and oversized answers are truncated.
- **Tool profiles.** `REVIT_MCP_PROFILE` (`read`, `core`, `draw`, `full`) shrinks the schema sent with every request: `core` is about 21k characters instead of 39.5k in the original full set.
- **Batch drafting.** `create_walls_batch`, `place_openings_batch` and `draw_level` accept arrays and reference walls by index, replacing the create → read ids → insert loop.
- **`draw_level`.** A whole floor: levels → walls → openings → floors → rooms. One transaction group — one undo step, failures reported by phase and index.
- **`dryRun`.** Validates levels, types, opening geometry, floor area and room contours without touching the model.
- **Idempotency.** An optional `ref` is stored in Comments/Mark; a repeated run skips existing elements (`skipped`).
- **Files instead of chat.** `export_room_data`, `get_material_quantities` and `analyze_model_statistics` write JSON to `%TEMP%\revit-mcp` and return the path and a summary; `inline: true` returns the full array.
- **Model cache.** `model_survey` is cached in `revit-data.db` per document: `cached: true` while the file is unchanged, plus `refresh`, `filter`, `limit` and `since`.
- **Parameters and output.** `get_element_parameters` and `set_element_parameters` (with `dryRun`), `get_warnings`, sheets and viewports, `batch_export` to PDF/DWG/DXF.
- **Audit and documentation.** `get_project_info`, `check_model_health`, `find_untagged_elements`, `find_undimensioned_elements`, schedules (`create_schedule`, `export_schedule`), views and crop (`create_view`, `set_view_crop`), families (`load_family`).
- **Coordination and interiors.** Links (`get_linked_elements`, `manage_links`), compound structures (`get_compound_structure`, `set_compound_structure`), worksets, saved selections, navigation, text and filled regions, graphic overrides, room sections and elevations (`create_views_from_rooms`).
- **Speed.** Roslyn compilation cache, one persistent TCP connection, one transaction and one `Regenerate()` per batch, a shared command timeout.

## Requirements

- **Node.js 20+** for the MCP server.
- **Autodesk Revit 2020–2026**.
- **.NET SDK 8** and Visual Studio (or MSBuild) to build the plugin and command set.

## Installation

### 1. Revit plugin and command set

```powershell
dotnet build plugin/RevitMCPPlugin.csproj -c "Release R26"
dotnet build commandset/RevitMCPCommandSet.csproj -c "Release R26"
```

Copy into the Revit add-ins folder:

```
%APPDATA%\Autodesk\Revit\Addins\2026\
├── mcp-servers-for-revit.addin
└── revit_mcp_plugin\
    ├── RevitMCPPlugin.dll
    ├── ... dependencies
    └── Commands\
        └── RevitMCPCommandSet\
            ├── command.json
            └── 2026\
                └── RevitMCPCommandSet.dll
```

For Revit 2020–2024 use `Release R20`–`Release R24` and the matching `Addins\<year>` folder. Prebuilt archives, when available, are published under **Releases**.

### 2. MCP server

```bash
cd server
npm install
npm run build
```

Point the client at the local build (Claude Desktop, MultiTool, Cline):

```json
{
  "mcpServers": {
    "revit-draft-mcp": {
      "command": "node",
      "args": ["C:\\revit-draft-mcp\\server\\build\\index.js"],
      "env": { "REVIT_MCP_PROFILE": "core" }
    }
  }
}
```

For Claude Code:

```bash
claude mcp add revit-draft-mcp -- node "C:\Projects\mcp-servers-for-revit\server\build\index.js"
```

The `npx mcp-server-for-revit` package (old name, npm) is the upstream project without these changes; the local build from this repo is `revit-draft-mcp`.

### 3. Revit

1. Start Revit and press **Always Load** if an unknown add-in warning appears.
2. On the **mcp-servers-for-revit** tab open **Settings**, enable the commands and press **Save**.
3. Turn on **Revit MCP Switch**.

## Configuration

The plugin listens on `127.0.0.1` only and requires a token. Both processes read the same file:

```
%APPDATA%\revit_mcp_plugin\config.json
```

```json
{
  "port": 8080,
  "token": "<generated automatically>",
  "timeoutSeconds": 300
}
```

- `timeoutSeconds` (5–3600, default 300) is the shared command timeout for the plugin and the server.
- To rotate the token, delete the file; the server re-reads it on connection.
- `send_code_to_revit` executes arbitrary C# inside Revit — keep it disabled for untrusted clients.

## Tool profiles

| Profile | Tools | Purpose |
| ------- | ----- | ------- |
| `read` | 20 | read-only audit |
| `core` (default) | 36 | everyday drafting |
| `draw` | 49 | `core` plus grids, dimensions, framing, tags |
| `full` | 59 | every tool |

Set `REVIT_MCP_PROFILE` in the client `env`/`environment` block or in the Windows environment. An explicit list is also accepted: `core,analyze_model_statistics`. Tools outside the profile are not registered and stay invisible to the model. Changing the profile restarts the MCP server (client); Revit does not need a restart.

## Tools

| Group | Tools |
| ----- | ----- |
| Read | `get_current_view_info`, `get_current_view_elements`, `get_selected_elements`, `get_available_family_types`, `model_survey`, `get_element_parameters`, `get_warnings`, `get_project_info`, `check_model_health`, `find_untagged_elements`, `find_undimensioned_elements` |
| Data | `export_room_data`, `get_material_quantities`, `analyze_model_statistics`, `query_stored_data` |
| Drafting | `create_level`, `create_walls_batch`, `place_openings_batch`, `draw_level`, `create_room`, `create_line_based_element`, `create_point_based_element`, `create_surface_based_element`, `create_structural_framing_system`, `place_openings` |
| Annotation | `create_grid`, `create_dimensions`, `tag_all_walls`, `tag_all_rooms`, `color_elements` |
| Edit and code | `delete_element`, `operate_element`, `set_element_parameters`, `send_code_to_revit` |
| Documentation | `create_sheet`, `place_viewport`, `batch_export`, `create_schedule`, `export_schedule` |
| Views and families | `create_view`, `set_view_crop`, `load_family` |
| Coordination | `get_linked_elements`, `manage_links` |
| Compound structures | `get_compound_structure`, `set_compound_structure` |
| Worksets | `get_worksets`, `set_element_workset` |
| Selection and navigation | `save_selection`, `load_selection`, `navigate_view` |
| Presentation | `create_text_note`, `create_filled_region`, `override_graphics`, `create_views_from_rooms` |
| Other | `ai_element_filter`, `store_project_data`, `store_room_data`, `say_hello` |

Large results (`export_room_data`, `get_material_quantities`, `analyze_model_statistics`) are saved to `%TEMP%\revit-mcp\<document>-<kind>.json`; the response carries `file`, size and a summary. `model_survey` is cached in `%APPDATA%\revit_mcp_plugin\revit-data.db`.

## Architecture

```mermaid
flowchart LR
    Client["MCP client"] <-->|stdio| Server["MCP server<br/><code>server/</code>"]
    Server <-->|TCP, JSON-RPC| Plugin["Revit plugin<br/><code>plugin/</code>"]
    Plugin --> CommandSet["Command set<br/><code>commandset/</code>"]
    CommandSet --> Revit["Revit API"]
```

## Development

```bash
# server
cd server
npm install
npm run build

# plugin and commands
dotnet build mcp-servers-for-revit.sln -c "Release R26"
```

The solution build produces an installable layout under `plugin/bin/AddIn 2026 Release R26/`.

Tests are integration tests against a running Revit:

```bash
dotnet test -c Debug.R26 -r win-x64 tests/commandset
```

## Project layout

```
mcp-servers-for-revit/
├── command.json          # command set manifest
├── server/               # MCP server (TypeScript)
├── plugin/               # Revit add-in (C#)
├── commandset/           # Revit API commands (C#)
├── tests/                # integration tests
└── assets/               # documentation images
```

## Acknowledgements and license

A fork of [mcp-servers-for-revit](https://github.com/mcp-servers-for-revit/mcp-servers-for-revit); originals: [revit-mcp](https://github.com/mcp-servers-for-revit/revit-mcp), [revit-mcp-plugin](https://github.com/mcp-servers-for-revit/revit-mcp-plugin), [revit-mcp-commandset](https://github.com/mcp-servers-for-revit/revit-mcp-commandset).

License — [MIT](LICENSE).
