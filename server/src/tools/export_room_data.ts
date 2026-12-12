import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { detailSchema, roundTo, toolResult } from "../utils/format.js";
import { saveResult, warningsOf, FT2_TO_M2, FT3_TO_M3 } from "../utils/files.js";

export function registerExportRoomDataTool(server: McpServer) {
  server.tool(
    "export_room_data",
    "Export rooms to a JSON file; returns counts, area and levels.",
    {
      includeUnplacedRooms: z
        .boolean()
        .optional()
        .default(false)
        .describe("Include unplaced rooms."),
      includeNotEnclosedRooms: z
        .boolean()
        .optional()
        .default(false)
        .describe("Include rooms not fully enclosed."),
      inline: z.boolean().default(false).describe("Return the rooms array too."),
      detail: detailSchema,
    },
    async (args) => {
      const params = {
        includeUnplacedRooms: args.includeUnplacedRooms ?? false,
        includeNotEnclosedRooms: args.includeNotEnclosedRooms ?? false,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("export_room_data", params);
        });

        const payload = (response ?? {}) as Record<string, any>;
        const rooms: any[] = Array.isArray(payload.rooms) ? payload.rooms : [];

        const areaFt2 =
          typeof payload.totalArea === "number"
            ? payload.totalArea
            : rooms.reduce((sum, room) => sum + (Number(room.area) || 0), 0);
        const volumeFt3 = rooms.reduce(
          (sum, room) => sum + (Number(room.volume) || 0),
          0
        );

        const levels: Record<string, number> = {};
        for (const room of rooms) {
          const name = room.level || "No level";
          levels[name] = (levels[name] || 0) + 1;
        }

        const saved = saveResult("rooms", payload.documentTitle, payload);
        const result: Record<string, unknown> = {
          file: saved.file,
          bytes: saved.bytes,
          rooms: typeof payload.totalRooms === "number" ? payload.totalRooms : rooms.length,
          areaM2: roundTo(areaFt2 * FT2_TO_M2),
          volumeM3: roundTo(volumeFt3 * FT3_TO_M3),
          levels,
          warnings: warningsOf(payload),
        };

        if (args.inline) {
          result.data = rooms;
        }

        return toolResult(result, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Export room data failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
