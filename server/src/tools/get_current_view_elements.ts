import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json, detailSchema } from "../utils/format.js";

export function registerGetCurrentViewElementsTool(server: McpServer) {
  server.tool(
    "get_current_view_elements",
    "Elements of the active view, filtered by category.",
    {
      modelCategoryList: z
        .array(z.string())
        .optional()
        .describe("Model categories, e.g. OST_Walls."),
      annotationCategoryList: z
        .array(z.string())
        .optional()
        .describe("Annotation categories, e.g. OST_Dimensions."),
      includeHidden: z
        .boolean()
        .optional()
        .describe("Include hidden elements."),
      limit: z
        .number()
        .optional()
        .describe("Max elements, default 100."),
      fields: z.array(z.string()).optional().describe("Return only these keys, e.g. name,mark,category."),
      detail: detailSchema,
    },
    async (args, extra) => {
      const params = {
        modelCategoryList: args.modelCategoryList || [],
        annotationCategoryList: args.annotationCategoryList || [],
        includeHidden: args.includeHidden || false,
        limit: args.limit || 100,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "get_current_view_elements",
            params
          );
        });

        return {
          content: [
            {
              type: "text",
              text: json(response, args.detail, args.fields),
            },
          ],
        };
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `get current view elements failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
