import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerSetViewCropTool(server: McpServer) {
  server.tool(
    "set_view_crop",
    "Enable, disable, show or fit a view crop box from elements or explicit crop-coordinate bounds.",
    {
      viewId: z.number().optional().describe("View id; defaults to the active view."),
      cropActive: z.boolean().optional().describe("Enable or disable the crop region."),
      cropVisible: z.boolean().optional().describe("Show or hide crop boundary lines."),
      elementIds: z.array(z.number()).optional().describe("Fit crop around these elements (bounding box + offset)."),
      offsetMm: z.number().default(300).describe("Offset around elements, mm."),
      minXMm: z.number().optional().describe("Crop min X in crop coordinates, mm."),
      minYMm: z.number().optional().describe("Crop min Y in crop coordinates, mm."),
      maxXMm: z.number().optional().describe("Crop max X in crop coordinates, mm."),
      maxYMm: z.number().optional().describe("Crop max Y in crop coordinates, mm."),
      reset: z.boolean().default(false).describe("Disable the crop box."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("set_view_crop", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Set view crop failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
