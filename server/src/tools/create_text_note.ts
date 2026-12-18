import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

const textNoteSchema = z.object({
  text: z.string(),
  position: z.object({ x: z.number(), y: z.number(), z: z.number().default(0) }).describe("Position in mm."),
  viewId: z.number().optional().describe("Default: active view."),
  textNoteTypeId: z.number().optional(),
  horizontalAlignment: z.enum(["Left", "Center", "Right"]).optional(),
  width: z.number().optional().describe("Text width in mm; 0 = auto."),
  ref: z.string().optional().describe("Idempotency key; skips notes created with the same ref."),
});

export function registerCreateTextNoteTool(server: McpServer) {
  server.tool(
    "create_text_note",
    "Create one or more text notes in views at millimetre coordinates.",
    {
      textNotes: z.array(textNoteSchema).min(1),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("create_text_note", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Create text note failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
