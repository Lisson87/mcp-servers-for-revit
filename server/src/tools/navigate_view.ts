import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerNavigateViewTool(server: McpServer) {
  server.tool(
    "navigate_view",
    "Activate a view, zoom to fit, zoom to elements, zoom by factor, or close a view.",
    {
      action: z.enum(["activate", "zoom_to_fit", "zoom_to_elements", "zoom", "close"]),
      viewId: z.number().optional(),
      viewName: z.string().optional().describe("Partial view name."),
      elementIds: z.array(z.number()).optional(),
      zoomFactor: z.number().optional().describe(">1 zooms in, <1 zooms out."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("navigate_view", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Navigate view failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
