import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerSaveSelectionTool(server: McpServer) {
  server.tool(
    "save_selection",
    "Save elements as a named selection filter for later recall.",
    {
      name: z.string(),
      elementIds: z.array(z.number()).optional().describe("Elements to save; empty = current selection."),
      overwrite: z.boolean().default(false),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("save_selection", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Save selection failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
