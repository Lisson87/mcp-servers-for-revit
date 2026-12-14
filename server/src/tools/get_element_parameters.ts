import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerGetElementParametersTool(server: McpServer) {
  server.tool(
    "get_element_parameters",
    "Read instance and type parameters of elements, optionally filtered by name.",
    {
      elementIds: z.array(z.number()).describe("Element ids."),
      names: z.array(z.string()).optional().describe("Parameter name substrings."),
      typeParameters: z.boolean().default(true).describe("Include type parameters."),
      limit: z.number().default(100).describe("Max elements."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("get_element_parameters", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Get element parameters failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
