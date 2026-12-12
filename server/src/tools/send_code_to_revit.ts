import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult } from "../utils/format.js";

const transactionModeSchema = z
  .enum(["auto", "none"])
  .default("auto")
  .describe("auto: wrap in a transaction; none: code manages its own.");

export function registerSendCodeToRevitTool(server: McpServer) {
  server.tool(
    "send_code_to_revit",
    "Execute C# in Revit; code must return a value.",
    {
      code: z
        .string()
        .describe("C# for the Execute method; must return a value."),
      parameters: z
        .array(z.string())
        .optional()
        .describe("Strings passed as parameters[]."),
      transactionMode: transactionModeSchema,
    },
    async (args, extra) => {
      const params = {
        code: args.code,
        parameters: args.parameters || [],
        transactionMode: args.transactionMode,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("send_code_to_revit", params);
        });

        return toolResult(response);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Code execution failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
