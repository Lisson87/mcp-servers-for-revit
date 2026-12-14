import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerSetElementWorksetTool(server: McpServer) {
  server.tool(
    "set_element_workset",
    "Move elements to worksets (workshared projects only).",
    {
      requests: z
        .array(
          z.object({
            elementId: z.number(),
            worksetName: z.string(),
          })
        )
        .min(1),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("set_element_workset", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Set element workset failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
