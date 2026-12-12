import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

const wallSchema = z.object({
  p: z.array(z.number()).length(4).describe("[x0,y0,x1,y1], mm."),
  h: z.number().optional().describe("Height, mm."),
  t: z.number().optional().describe("Thickness, mm."),
  wallTypeName: z.string().optional().describe("Wall type name."),
  offset: z.number().optional().describe("Base offset, mm."),
  ref: z.string().optional().describe("Idempotency key."),
});

const openingSchema = z.object({
  k: z.enum(["door", "window"]).describe("Kind."),
  symbolName: z.string().optional().describe("Type name; by size if omitted."),
  wall: z.number().describe("Index in walls."),
  at: z.number().describe("Distance from wall start, mm."),
  w: z.number().describe("Width, mm."),
  h: z.number().describe("Height, mm."),
  sill: z.number().optional().describe("Sill height, mm; windows only."),
  flip: z.boolean().optional().describe("Flip facing."),
  ref: z.string().optional().describe("Idempotency key."),
});

const floorSchema = z.object({
  boundary: z.array(z.array(z.number()).length(2)).describe("Closed boundary [[x,y],...], mm."),
  typeName: z.string().optional().describe("Floor type name."),
  offset: z.number().optional().describe("Offset from level, mm."),
  ref: z.string().optional().describe("Idempotency key."),
});

const roomSchema = z.object({
  n: z.string().optional().describe("Room number."),
  name: z.string().optional().describe("Room name."),
  at: z.array(z.number()).length(2).describe("[x,y] inside a closed contour, mm."),
  ref: z.string().optional().describe("Idempotency key."),
});

export function registerDrawLevelTool(server: McpServer) {
  server.tool(
    "draw_level",
    "Draw a floor in one call: levels, walls, openings, floors, rooms; one undo step.",
    {
      levelName: z.string().describe("Level name."),
      levels: z
        .array(z.object({ name: z.string(), elevation: z.number() }))
        .optional()
        .describe("Levels to create if missing; elevation in mm."),
      height: z.number().default(3000).describe("Wall height, mm."),
      thickness: z.number().default(200).describe("Wall thickness, mm."),
      wallTypeName: z.string().optional().describe("Wall type name; by thickness if omitted."),
      offset: z.number().default(0).describe("Wall base offset, mm."),
      walls: z.array(wallSchema).optional().describe("Walls; index is used by openings."),
      openings: z.array(openingSchema).optional().describe("Doors and windows."),
      floors: z.array(floorSchema).optional().describe("Floors."),
      rooms: z.array(roomSchema).optional().describe("Rooms."),
      dryRun: z.boolean().default(false).describe("Validate only."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("draw_level", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Draw level failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
