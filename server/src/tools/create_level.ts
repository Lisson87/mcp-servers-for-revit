import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerCreateLevelTool(server: McpServer) {
  server.tool(
    "create_level",
    "Create levels by elevation in mm, optionally with plan views.",
    {
      data: z
        .array(
          z.object({
            name: z
              .string()
              .describe("Level name."),
            elevation: z
              .number()
              .describe("Elevation, mm."),
            description: z
              .string()
              .optional()
              .describe("Description."),
            isMainLevel: z
              .boolean()
              .default(true)
              .describe("Main level, default true."),
            isBuildingStory: z
              .boolean()
              .default(true)
              .describe("Building story, default true."),
            computationHeight: z
              .number()
              .optional()
              .describe("Computation height, mm."),
            viewPlanOffset: z
              .number()
              .optional()
              .describe("Floor plan offset, mm."),
            viewSectionOffset: z
              .number()
              .optional()
              .describe("Section view offset, mm."),
            viewElevationOffset: z
              .number()
              .optional()
              .describe("Elevation view offset, mm."),
            createFloorPlan: z
              .boolean()
              .default(true)
              .describe("Create floor plan."),
            createCeilingPlan: z
              .boolean()
              .default(true)
              .describe("Create ceiling plan."),
            ref: z.string().optional().describe("Idempotency key; skips levels created with the same ref."),
          })
        )
        .describe("Levels to create."),
    },
    async (args, extra) => {
      const params = {
        data: args.data,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("create_level", params);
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
              text: `Create level failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
