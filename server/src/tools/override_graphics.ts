import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

const colorSchema = z.object({ r: z.number().min(0).max(255), g: z.number().min(0).max(255), b: z.number().min(0).max(255) });

export function registerOverrideGraphicsTool(server: McpServer) {
  server.tool(
    "override_graphics",
    "Set or reset per-element graphic overrides in a view: colors, transparency, halftone, lineweight.",
    {
      elementIds: z.array(z.number()).min(1),
      viewId: z.number().optional().describe("Default: active view."),
      action: z.enum(["set", "reset"]).default("set"),
      projectionLineColor: colorSchema.optional(),
      surfaceForegroundColor: colorSchema.optional(),
      transparency: z.number().min(0).max(100).optional(),
      halftone: z.boolean().optional(),
      projectionLineWeight: z.number().min(1).max(16).optional(),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("override_graphics", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Override graphics failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
