import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json, detailSchema } from "../utils/format.js";

export function registerAIElementFilterTool(server: McpServer) {
  server.tool(
    "ai_element_filter",
    "Query elements by category, type, visibility or bounding box.",
    {
      data: z.object({
        filterCategory: z
          .string()
          .optional()
          .describe("BuiltInCategory, e.g. OST_Walls."),
        filterElementType: z
          .string()
          .optional()
          .describe("Revit class name, e.g. Wall."),
        filterFamilySymbolId: z
          .number()
          .optional()
          .describe("Family type id; -1 for any."),
        includeTypes: z
          .boolean()
          .default(false)
          .describe("Include element types."),
        includeInstances: z
          .boolean()
          .default(true)
          .describe("Include element instances."),
        filterVisibleInCurrentView: z
          .boolean()
          .optional()
          .describe("Only elements visible in the active view."),
        boundingBoxMin: z
          .object({
            p0: z.object({
              x: z.number().describe("Start X, mm."),
              y: z.number().describe("Start Y, mm."),
              z: z.number().describe("Start Z, mm."),
            }),
            p1: z.object({
              x: z.number().describe("End X, mm."),
              y: z.number().describe("End Y, mm."),
              z: z.number().describe("End Z, mm."),
            }),
          })
          .optional()
          .describe("Min point, mm."),
        boundingBoxMax: z
          .object({
            p0: z.object({
              x: z.number().describe("Start X, mm."),
              y: z.number().describe("Start Y, mm."),
              z: z.number().describe("Start Z, mm."),
            }),
            p1: z.object({
              x: z.number().describe("End X, mm."),
              y: z.number().describe("End Y, mm."),
              z: z.number().describe("End Z, mm."),
            }),
          })
          .optional()
          .describe("Max point, mm."),
          maxElements: z
          .number()
          .optional()
          .describe("Max elements, default 50."),
      })
        .describe("Filter parameters."),
      fields: z.array(z.string()).optional().describe("Return only these keys, e.g. name,mark,category."),
      detail: detailSchema,
    },
    async (args, extra) => {
      const { detail, ...params } = args;

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "ai_element_filter",
            params
          );
        });

        return {
          content: [
            {
              type: "text",
              text: json(response, detail, args.fields),
            },
          ],
        };
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Get element information failed: ${error instanceof Error ? error.message : String(error)
                }`,
            },
          ],
        };
      }
    }
  );
}
