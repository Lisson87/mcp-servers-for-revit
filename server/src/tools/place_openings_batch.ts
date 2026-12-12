import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerPlaceOpeningsBatchTool(server: McpServer) {
  server.tool(
    "place_openings_batch",
    "Place doors/windows by host wall index; distance along wall, mm.",
    {
      wallIds: z.array(z.number()).optional().describe("Host wall ids in order; openings use their index."),
      openings: z
        .array(
          z.object({
            k: z.enum(["door", "window"]).describe("Kind."),
            symbolName: z.string().optional().describe("Type name; by size if omitted."),
            wall: z.number().optional().describe("Index in wallIds."),
            host: z.number().optional().describe("Host wall id instead of index."),
            at: z.number().describe("Distance from wall start, mm."),
            w: z.number().describe("Width, mm."),
            h: z.number().describe("Height, mm."),
            sill: z.number().optional().describe("Sill height, mm; windows only."),
            flip: z.boolean().optional().describe("Flip facing."),
            ref: z.string().optional().describe("Idempotency key."),
          })
        )
        .describe("Openings to place."),
      dryRun: z.boolean().default(false).describe("Validate only."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("place_openings_batch", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Place openings failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
