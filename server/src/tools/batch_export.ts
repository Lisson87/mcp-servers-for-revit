import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

export function registerBatchExportTool(server: McpServer) {
  server.tool(
    "batch_export",
    "Export sheets or views to PDF, DWG or DXF.",
    {
      format: z.enum(["pdf", "dwg", "dxf"]).default("pdf").describe("Export format."),
      outputDirectory: z.string().optional().describe("Target folder; temp if omitted."),
      name: z.string().default("Export").describe("File name prefix."),
      paperSize: z.string().default("A4").describe("PDF paper size."),
      sheetIds: z.array(z.number()).optional().describe("Sheets; all if omitted."),
      viewIds: z.array(z.number()).optional().describe("Views instead of sheets."),
      dryRun: z.boolean().default(false).describe("Validate only."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("batch_export", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Batch export failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
