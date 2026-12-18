import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerCreateRoomTool(server: McpServer) {
  server.tool(
    "create_room",
    "Place rooms at points inside closed wall loops, mm.",
    {
      data: z
        .array(
          z.object({
            name: z
              .string()
              .describe("Room name."),
            number: z
              .string()
              .optional()
              .describe("Room number."),
            location: z
              .object({
                x: z.number().describe("X, mm."),
                y: z.number().describe("Y, mm."),
                z: z.number().describe("Z, mm."),
              })
              .describe("Point inside a closed room."),
            levelId: z
              .number()
              .optional()
              .describe("Level id; nearest by Z if omitted."),
            upperLimitId: z
              .number()
              .optional()
              .describe("Upper level id."),
            limitOffset: z
              .number()
              .optional()
              .describe("Offset from upper limit, mm."),
            baseOffset: z
              .number()
              .optional()
              .describe("Offset from base level, mm."),
            department: z
              .string()
              .optional()
              .describe("Department."),
            comments: z
              .string()
              .optional()
              .describe("Comments."),
            ref: z.string().optional().describe("Idempotency key; skips rooms created with the same ref."),
          })
        )
        .describe("Rooms to create."),
    },
    async (args, extra) => {
      const params = args;

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("create_room", params);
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
              text: `Create room failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
