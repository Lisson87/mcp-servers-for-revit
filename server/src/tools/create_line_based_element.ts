import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerCreateLineBasedElementTool(server: McpServer) {
  server.tool(
    "create_line_based_element",
    "Batch create walls, beams or pipes along lines, mm.",
    {
      data: z
        .array(
          z.object({
            category: z
              .string()
              .describe("BuiltInCategory, e.g. OST_Walls."),
            typeId: z
              .number()
              .optional()
              .describe("Family type id."),
            typeName: z
              .string()
              .optional()
              .describe("Type name; used if typeId is omitted."),
            locationLine: z
              .object({
                p0: z.object({
                  x: z.number().describe("Start X, mm."),
                  y: z.number().describe("Start Y, mm."),
                  z: z.number().describe("Start Z, mm."),
                }),
                p1: z.object({
                  x: z.number().describe("End X, mm."),
                  y: z.number().describe("End Y, mm."),
                  z: z.number().describe("End Z, mm."),
                }),
              })
              .describe("Location line."),
            thickness: z
              .number()
              .describe("Thickness, mm."),
            height: z
              .number()
              .describe("Height, mm."),
            baseLevel: z.number().describe("Base level elevation, mm."),
            baseOffset: z.number().describe("Offset from base level, mm."),
          })
        )
        .describe("Elements to create."),
    },
    async (args, extra) => {
      const params = args;

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "create_line_based_element",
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
              text: `Create line-based element failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
