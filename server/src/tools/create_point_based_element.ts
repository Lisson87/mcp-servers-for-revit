import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerCreatePointBasedElementTool(server: McpServer) {
  server.tool(
    "create_point_based_element",
    "Batch create point-hosted elements: doors, windows, furniture, mm.",
    {
      data: z
        .array(
          z.object({
            name: z
              .string()
              .describe("Element description."),
            typeId: z
              .number()
              .optional()
              .describe("Family type id."),
            typeName: z
              .string()
              .optional()
              .describe("Type name; used if typeId is omitted."),
            locationPoint: z
              .object({
                x: z.number().describe("X, mm."),
                y: z.number().describe("Y, mm."),
                z: z.number().describe("Z, mm."),
              })
              .describe("Placement point."),
            width: z.number().describe("Width, mm."),
            depth: z.number().optional().describe("Depth, mm."),
            height: z.number().describe("Height, mm."),
            baseLevel: z.number().describe("Base level elevation, mm."),
            baseOffset: z.number().describe("Offset from base level, mm."),
            rotation: z
              .number()
              .optional()
              .describe("Rotation, degrees."),
            hostWallId: z
              .number()
              .optional()
              .describe(
                "The ElementId of a specific wall to use as host for doors/windows. " +
                "If not provided, the nearest wall will be auto-detected, which is unreliable and can time out. ALWAYS provide hostWallId for doors and windows; prefer the place_openings tool for batch door/window placement."
              ),
            facingFlipped: z
              .boolean()
              .optional()
              .default(false)
              .describe(
                "Whether to flip the facing direction of the door/window. " +
                "When true, the element faces the opposite side of the wall."
              ),
          })
        )
        .describe("Elements to create."),
    },
    async (args, extra) => {
      const params = args;

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "create_point_based_element",
            params
          );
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
              text: `Create point-based element failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
