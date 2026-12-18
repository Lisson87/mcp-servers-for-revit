import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

const pointSchema = z.object({ x: z.number(), y: z.number() });

export function registerCreateFilledRegionTool(server: McpServer) {
  server.tool(
    "create_filled_region",
    "Create a filled region in a view from a closed boundary of millimetre points.",
    {
      boundaryPoints: z.array(pointSchema).min(3),
      viewId: z.number().optional().describe("Default: active view."),
      filledRegionTypeName: z.string().optional(),
      ref: z.string().optional().describe("Idempotency key; skips regions created with the same ref."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("create_filled_region", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Create filled region failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
