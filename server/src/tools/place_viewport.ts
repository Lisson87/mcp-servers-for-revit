import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerPlaceViewportTool(server: McpServer) {
  server.tool(
    "place_viewport",
    "Place a view on a sheet at a position in mm.",
    {
      sheetId: z.number().optional().describe("Sheet id."),
      sheetNumber: z.string().optional().describe("Sheet number instead of id."),
      viewId: z.number().optional().describe("View id."),
      viewName: z.string().optional().describe("View name instead of id."),
      x: z.number().default(20).describe("X on sheet, mm."),
      y: z.number().default(20).describe("Y on sheet, mm."),
      dryRun: z.boolean().default(false).describe("Validate only."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("place_viewport", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Place viewport failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
