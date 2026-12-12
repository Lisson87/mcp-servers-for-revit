import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { detailSchema, toolResult } from "../utils/format.js";
import { saveResult, warningsOf } from "../utils/files.js";

export function registerAnalyzeModelStatisticsTool(server: McpServer) {
  server.tool(
    "analyze_model_statistics",
    "Model statistics to a JSON file; returns totals and top categories.",
    {
      includeDetailedTypes: z
        .boolean()
        .optional()
        .default(true)
        .describe("Include type/family breakdown."),
      inline: z.boolean().default(false).describe("Return the full statistics too."),
      detail: detailSchema,
    },
    async (args) => {
      const params = {
        includeDetailedTypes: args.includeDetailedTypes ?? true,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("analyze_model_statistics", params);
        });

        const payload = (response ?? {}) as Record<string, any>;
        const categories: any[] = Array.isArray(payload.categories) ? payload.categories : [];

        const topCategories: Record<string, number> = {};
        for (const category of [...categories]
          .sort((a, b) => (Number(b.elementCount) || 0) - (Number(a.elementCount) || 0))
          .slice(0, 6)) {
          topCategories[category.categoryName ?? "unknown"] = Number(category.elementCount) || 0;
        }

        const saved = saveResult("statistics", payload.projectName, payload);
        const result: Record<string, unknown> = {
          file: saved.file,
          bytes: saved.bytes,
          elements: payload.totalElements ?? 0,
          types: payload.totalTypes ?? 0,
          families: payload.totalFamilies ?? 0,
          categories: categories.length,
          views: payload.totalViews ?? 0,
          sheets: payload.totalSheets ?? 0,
          topCategories,
          warnings: warningsOf(payload),
        };

        if (args.inline) {
          result.data = payload;
        }

        return toolResult(result, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Analyze model statistics failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
