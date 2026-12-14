import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerCreateViewTool(server: McpServer) {
  server.tool(
    "create_view",
    "Create a floor plan, ceiling plan, section, elevation or 3D view.",
    {
      viewType: z.enum(["FloorPlan", "CeilingPlan", "Section", "Elevation", "3D"]),
      name: z.string().optional().describe("View name."),
      levelId: z.number().optional().describe("Level id for plan views."),
      levelName: z.string().optional().describe("Level name for plan views."),
      levelElevation: z.number().optional().describe("Level elevation in mm; must match an existing level."),
      scale: z.number().optional().describe("View scale denominator, e.g. 100."),
      detailLevel: z.enum(["Coarse", "Medium", "Fine"]).optional(),
      viewFamilyTypeName: z.string().optional().describe("Specific view family type name."),
      viewFamilyTypeId: z.number().optional().describe("Specific view family type id."),
      direction: z
        .object({ x: z.number(), y: z.number(), z: z.number().default(0) })
        .optional()
        .describe("Section view direction; defaults to (0,1,0)."),
      xMm: z.number().optional().describe("Section/elevation origin X, mm."),
      yMm: z.number().optional().describe("Section/elevation origin Y, mm."),
      zMm: z.number().optional().describe("Section/elevation origin Z, mm."),
      widthMm: z.number().optional().describe("Section box width, mm (default 10000)."),
      heightMm: z.number().optional().describe("Section box height, mm (default 5000)."),
      depthMm: z.number().optional().describe("Section box depth, mm (default 20000)."),
      index: z.number().optional().describe("Elevation marker index 0-3 (default 0)."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("create_view", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Create view failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
