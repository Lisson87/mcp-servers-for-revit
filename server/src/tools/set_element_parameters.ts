import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerSetElementParametersTool(server: McpServer) {
  server.tool(
    "set_element_parameters",
    "Set a parameter on many elements; dryRun previews without changes.",
    {
      requests: z
        .array(
          z.object({
            ids: z.array(z.number()).describe("Element ids."),
            name: z.string().describe("Parameter name."),
            value: z
              .union([z.string(), z.number(), z.boolean()])
              .describe("Value; numbers are Revit internal units."),
          })
        )
        .describe("Parameter assignments."),
      typeParameters: z.boolean().default(true).describe("Allow type parameters."),
      dryRun: z.boolean().default(false).describe("Preview only."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("set_element_parameters", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Set element parameters failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
