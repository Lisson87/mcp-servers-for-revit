import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerCreateSheetTool(server: McpServer) {
  server.tool(
    "create_sheet",
    "Create a sheet and optionally place views on it.",
    {
      number: z.string().describe("Sheet number, e.g. A-101."),
      name: z.string().optional().describe("Sheet name."),
      titleBlockName: z.string().optional().describe("Title block type or family name."),
      views: z
        .array(
          z.object({
            name: z.string().describe("View name."),
            x: z.number().optional().describe("X on sheet, mm."),
            y: z.number().optional().describe("Y on sheet, mm."),
          })
        )
        .optional()
        .describe("Views to place."),
      dryRun: z.boolean().default(false).describe("Validate only."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("create_sheet", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Create sheet failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
