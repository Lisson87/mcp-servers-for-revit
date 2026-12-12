import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { detailSchema, roundTo, toolResult } from "../utils/format.js";
import { saveResult, warningsOf, FT2_TO_M2, FT3_TO_M3 } from "../utils/files.js";

export function registerGetMaterialQuantitiesTool(server: McpServer) {
  server.tool(
    "get_material_quantities",
    "Material quantities to a JSON file; returns totals and largest materials.",
    {
      categoryFilters: z
        .array(z.string())
        .optional()
        .describe("Categories to include, e.g. OST_Walls."),
      selectedElementsOnly: z
        .boolean()
        .optional()
        .default(false)
        .describe("Only selected elements."),
      inline: z.boolean().default(false).describe("Return the materials array too."),
      detail: detailSchema,
    },
    async (args) => {
      const params = {
        categoryFilters: args.categoryFilters ?? null,
        selectedElementsOnly: args.selectedElementsOnly ?? false,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("get_material_quantities", params);
        });

        const payload = (response ?? {}) as Record<string, any>;
        const materials: any[] = Array.isArray(payload.materials) ? payload.materials : [];

        const areaFt2 =
          typeof payload.totalArea === "number"
            ? payload.totalArea
            : materials.reduce((sum, item) => sum + (Number(item.area) || 0), 0);
        const volumeFt3 =
          typeof payload.totalVolume === "number"
            ? payload.totalVolume
            : materials.reduce((sum, item) => sum + (Number(item.volume) || 0), 0);

        const top = [...materials]
          .sort((a, b) => (Number(b.area) || 0) - (Number(a.area) || 0))
          .slice(0, 5)
          .map((item) => ({
            name: item.materialName,
            areaM2: roundTo((Number(item.area) || 0) * FT2_TO_M2),
          }));

        const saved = saveResult("materials", payload.documentTitle, payload);
        const result: Record<string, unknown> = {
          file: saved.file,
          bytes: saved.bytes,
          materials:
            typeof payload.totalMaterials === "number" ? payload.totalMaterials : materials.length,
          areaM2: roundTo(areaFt2 * FT2_TO_M2),
          volumeM3: roundTo(volumeFt3 * FT3_TO_M3),
          top,
          warnings: warningsOf(payload),
        };

        if (args.inline) {
          result.data = materials;
        }

        return toolResult(result, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Get material quantities failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
