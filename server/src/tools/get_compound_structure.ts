import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerGetCompoundStructureTool(server: McpServer) {
  server.tool(
    "get_compound_structure",
    "Read the layer stratigraphy of a wall, floor, roof or ceiling type.",
    {
      typeId: z.number().optional().describe("Type id; alternative to typeName + category."),
      typeName: z.string().optional().describe("Type name."),
      category: z.enum(["Walls", "Floors", "Roofs", "Ceilings"]).optional(),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("get_compound_structure", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Get compound structure failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
