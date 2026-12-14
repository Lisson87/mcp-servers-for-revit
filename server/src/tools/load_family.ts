import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerLoadFamilyTool(server: McpServer) {
  server.tool(
    "load_family",
    "Load a .rfa family, list loaded families or duplicate a family type.",
    {
      action: z.enum(["load", "list", "duplicate_type"]),
      familyPath: z.string().optional().describe("Full path to a .rfa file (load)."),
      categoryFilter: z.string().optional().describe("Category name filter (list)."),
      nameFilter: z.string().optional().describe("Family name filter (list)."),
      includeTypes: z.boolean().default(false).describe("Include type names in the list."),
      includeInPlace: z.boolean().default(false).describe("Include in-place families in the list."),
      sourceTypeId: z.number().optional().describe("Family type id to duplicate."),
      newTypeName: z.string().optional().describe("Name of the duplicated type."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("load_family", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Load family failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
