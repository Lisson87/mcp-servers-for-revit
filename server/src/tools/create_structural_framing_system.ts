import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerCreateStructuralFramingSystemTool(server: McpServer) {
  server.tool(
    "create_structural_framing_system",
    "Beam system inside a rectangle with fixed spacing, mm.",
    {
      levelName: z
        .string()
        .describe("Level name; Level N auto-created."),
      xMin: z
        .number()
        .describe("Min X, mm."),
      xMax: z
        .number()
        .describe("Max X, mm."),
      yMin: z
        .number()
        .describe("Min Y, mm."),
      yMax: z
        .number()
        .describe("Max Y, mm."),
      spacing: z
        .number()
        .positive()
        .describe("Beam spacing, mm."),
      directionEdge: z
        .enum(["bottom", "right", "top", "left"])
        .default("bottom")
        .describe("Direction edge: bottom, top, left or right."),
      layoutRule: z
        .enum(["fixed_distance"])
        .default("fixed_distance")
        .describe("Layout rule; fixed_distance only."),
      justify: z
        .enum(["beginning", "center", "end", "directionline"])
        .default("center")
        .describe("Justification: center, beginning or end."),
      beamTypeName: z
        .string()
        .optional()
        .describe("Beam type name."),
      elevation: z
        .number()
        .default(0)
        .describe("Elevation offset, mm."),
      is3d: z
        .boolean()
        .default(false)
        .describe("Create 3D beam system."),
    },
    async (args, extra) => {
      const params = {
        levelName: args.levelName,
        xMin: args.xMin,
        xMax: args.xMax,
        yMin: args.yMin,
        yMax: args.yMax,
        spacing: args.spacing,
        directionEdge: args.directionEdge,
        layoutRule: args.layoutRule,
        justify: args.justify,
        beamTypeName: args.beamTypeName,
        elevation: args.elevation,
        is3d: args.is3d,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand(
            "create_structural_framing_system",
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
              text: `Create structural framing system failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
