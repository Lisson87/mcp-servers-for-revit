import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerFindUndimensionedElementsTool(server: McpServer) {
  server.tool(
    "find_undimensioned_elements",
    "Find elements in a view that are not referenced by any dimension; QA/QC check for documentation.",
    {
      categories: z
        .array(z.string())
        .optional()
        .describe("BuiltInCategory names, e.g. OST_Walls, OST_Grids, Columns. Defaults to common structural/architectural categories."),
      viewId: z.number().optional().describe("View id; defaults to the active view."),
      limit: z.number().default(500).describe("Max elements returned."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("find_undimensioned_elements", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Find undimensioned elements failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
