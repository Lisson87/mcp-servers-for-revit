import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerExportScheduleTool(server: McpServer) {
  server.tool(
    "export_schedule",
    "Export a schedule to CSV/TSV/TXT using Revit's own formatter.",
    {
      scheduleId: z.number().optional().describe("Schedule element id."),
      scheduleName: z.string().optional().describe("Schedule name; alternative to scheduleId."),
      exportPath: z.string().optional().describe("Target file path; defaults to a temp folder."),
      delimiter: z
        .enum(["Tab", "Comma", "Space", "Semicolon", "Pipe"])
        .default("Comma")
        .describe("Field delimiter."),
      includeHeaders: z.boolean().default(true).describe("Write column headers."),
      includeTitle: z.boolean().default(false).describe("Keep schedule title, footers and blank lines."),
      overwrite: z.boolean().default(false).describe("Replace an existing file."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("export_schedule", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Export schedule failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
