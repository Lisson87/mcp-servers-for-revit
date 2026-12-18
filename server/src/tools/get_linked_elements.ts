import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerGetLinkedElementsTool(server: McpServer) {
  server.tool(
    "get_linked_elements",
    "Query elements from linked Revit models by category, with optional parameter values.",
    {
      linkName: z.string().optional().describe("Partial link name filter; empty = all links."),
      categories: z.array(z.string()).optional().describe("Category names or OST_ names; empty = all."),
      parameterNames: z.array(z.string()).optional().describe("Parameters to extract per element."),
      maxElements: z.number().default(5000).describe("Max elements per linked model."),
      fields: z.array(z.string()).optional().describe("Return only these keys, e.g. name,mark,category."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("get_linked_elements", args)
        );
        return toolResult(response, args.detail, args.fields);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Get linked elements failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
