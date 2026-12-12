import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerOperateElementTool(server: McpServer) {
  server.tool(
    "operate_element",
    "Select, color, hide, isolate or delete elements.",
    {
      data: z
        .object({
          elementIds: z
            .array(z
              .number()
              .describe("Element id.")
            )
            .describe("Element ids."),
          action: z
            .string()
            .describe("Select, SelectionBox, SetColor, SetTransparency, Delete, Hide, TempHide, Isolate, Unhide, ResetIsolate or Highlight."),
          transparencyValue: z
            .number()
            .default(50)
            .describe("0-100 for SetTransparency."),
          colorValue: z
            .array(z.number())
            .default([255, 0, 0])
            .describe("RGB for SetColor.")
        })
        .describe("Operation parameters."),
    },
    async (args, extra) => {
      const params = args;

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "operate_element",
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
              text: `Operate elements failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
