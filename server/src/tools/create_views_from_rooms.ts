import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerCreateViewsFromRoomsTool(server: McpServer) {
  server.tool(
    "create_views_from_rooms",
    "Create cropped plan/callout, section or four interior elevation views for rooms, with optional template and naming pattern.",
    {
      roomIds: z.array(z.number()).optional().describe("Specific rooms; omitted = all placed rooms."),
      allRooms: z.boolean().default(false),
      viewType: z.enum(["callout", "section", "elevation"]).default("callout"),
      offsetMm: z.number().default(500),
      scale: z.number().default(50),
      detailLevel: z.enum(["Coarse", "Medium", "Fine"]).default("Medium"),
      viewTemplateName: z.string().optional(),
      namingPattern: z.string().default("{RoomNumber} - {RoomName}"),
      maxRooms: z.number().default(200).describe("Safety cap for all-rooms mode."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("create_views_from_rooms", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Create views from rooms failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
