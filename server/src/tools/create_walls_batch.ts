import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerCreateWallsBatchTool(server: McpServer) {
  server.tool(
    "create_walls_batch",
    "Create walls in one call; mm, level by name, type by name or thickness.",
    {
      levelName: z.string().describe("Level name."),
      height: z.number().default(3000).describe("Wall height, mm."),
      thickness: z.number().default(200).describe("Default thickness, mm."),
      wallTypeName: z.string().optional().describe("Default wall type name; by thickness if omitted."),
      offset: z.number().default(0).describe("Default base offset, mm."),
      walls: z
        .array(
          z.object({
            p: z.array(z.number()).length(4).describe("[x0,y0,x1,y1], mm."),
            h: z.number().optional().describe("Height, mm."),
            t: z.number().optional().describe("Thickness, mm."),
            wallTypeName: z.string().optional().describe("Type name."),
            offset: z.number().optional().describe("Base offset, mm."),
            ref: z.string().optional().describe("Idempotency key."),
          })
        )
        .describe("Walls to create; index is used by place_openings_batch."),
      dryRun: z.boolean().default(false).describe("Validate only."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("create_walls_batch", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Create walls failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
