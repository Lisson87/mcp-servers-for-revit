import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerCreateSurfaceBasedElementTool(server: McpServer) {
  server.tool(
    "create_surface_based_element",
    "Create floors, ceilings or roofs from a boundary. Pass category and a valid typeId.",
    {
      data: z
        .array(
          z.object({
            name: z
              .string()
              .describe("Element description."),
            category: z
              .enum(["OST_Floors", "OST_Ceilings", "OST_Roofs"])
              .optional()
              .describe("OST_Floors, OST_Ceilings or OST_Roofs."),
            typeId: z
              .number()
              .optional()
              .describe("Family type id; required."),
            typeName: z
              .string()
              .optional()
              .describe("Type name; used if typeId is omitted."),
            ref: z.string().optional().describe("Idempotency key; skips elements created with the same ref."),
            boundary: z
              .object({
                outerLoop: z
                  .array(
                    z.object({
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
                  )
                  .min(3)
                  .describe("Boundary segments."),
              })
              .describe("Outer loop."),
            thickness: z.number().describe("Thickness, mm."),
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
            "create_surface_based_element",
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
              text: `Create surface-based element failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
