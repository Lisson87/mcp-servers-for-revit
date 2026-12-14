import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerGetWarningsTool(server: McpServer) {
  server.tool(
    "get_warnings",
    "Model warnings grouped by message, with counts and sample element ids.",
    {
      maxWarnings: z.number().default(100).describe("Max groups returned."),
      filter: z.string().optional().describe("Substring in the warning text."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("get_warnings", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Get warnings failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
