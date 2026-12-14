import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerGetProjectInfoTool(server: McpServer) {
  server.tool(
    "get_project_info",
    "Project metadata, phases, worksets, Revit links and levels of the active document.",
    {
      includePhases: z.boolean().default(true).describe("Include project phases."),
      includeWorksets: z.boolean().default(true).describe("Include user worksets."),
      includeLinks: z.boolean().default(true).describe("Include Revit links."),
      includeLevels: z.boolean().default(true).describe("Include levels."),
      compact: z.boolean().default(false).describe("Return only counts instead of full arrays."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("get_project_info", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Get project info failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
