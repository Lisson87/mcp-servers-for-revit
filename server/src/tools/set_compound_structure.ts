import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

const layerSchema = z.object({
  function: z.enum(["Structure", "Substrate", "Insulation", "Finish1", "Finish2", "Membrane", "StructuralDeck"]),
  widthMm: z.number().describe("Layer thickness in mm; membrane layers are forced to 0."),
  materialName: z.string().optional(),
  materialId: z.number().optional(),
  wraps: z.boolean().optional(),
});

export function registerSetCompoundStructureTool(server: McpServer) {
  server.tool(
    "set_compound_structure",
    "Replace the layer stratigraphy of a wall, floor, roof or ceiling type; optionally duplicate the type first.",
    {
      typeId: z.number().optional().describe("Type id; alternative to typeName + category."),
      typeName: z.string().optional(),
      category: z.enum(["Walls", "Floors", "Roofs", "Ceilings"]).optional(),
      duplicateAsName: z.string().optional().describe("Duplicate the type with this name before modifying."),
      layers: z.array(layerSchema).min(1).max(20).describe("Layers from exterior to interior or top to bottom."),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("set_compound_structure", args)
        );
        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Set compound structure failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
