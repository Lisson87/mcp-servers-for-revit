import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerCreateDimensionsTool(server: McpServer) {
  server.tool(
    "create_dimensions",
    "Create dimensions between elements or points in the active view.",
    {
      dimensions: z
        .array(
          z.object({
            startPoint: z
              .object({
                x: z.number().describe("Start X, mm."),
                y: z.number().describe("Start Y, mm."),
                z: z.number().describe("Start Z, mm."),
              })
              .describe("Start point, mm."),
            endPoint: z
              .object({
                x: z.number().describe("End X, mm."),
                y: z.number().describe("End Y, mm."),
                z: z.number().describe("End Z, mm."),
              })
              .describe("End point, mm."),
            linePoint: z
              .object({
                x: z.number().describe("Line X, mm."),
                y: z.number().describe("Line Y, mm."),
                z: z.number().describe("Line Z, mm."),
              })
              .optional()
              .describe("Dimension line location, mm."),
            elementIds: z
              .array(z.number())
              .optional()
              .describe("Element ids to dimension between."),
            dimensionType: z
              .string()
              .optional()
              .default("Linear")
              .describe("Dimension type, default Linear."),
            dimensionStyleId: z
              .number()
              .optional()
              .default(-1)
              .describe("Dimension style id; -1 default."),
            viewId: z
              .number()
              .optional()
              .default(-1)
              .describe("View id; -1 active view."),
          })
        )
        .describe("Dimensions to create."),
    },
    async (args, extra) => {
      const params = {
        dimensions: args.dimensions,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("create_dimensions", params);
        });

        return {
          content: [
            {
              type: "text",
              text: json(response),
            },
          ],
        };
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Dimension creation failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
