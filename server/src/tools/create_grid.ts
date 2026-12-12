import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { json } from "../utils/format.js";

export function registerCreateGridTool(server: McpServer) {
  server.tool(
    "create_grid",
    "Create a grid with spacing and alphabetic or numeric labels, mm.",
    {
      xCount: z
        .number()
        .int()
        .positive()
        .describe("X grid count."),
      xSpacing: z
        .number()
        .positive()
        .describe("X spacing, mm."),
      xStartLabel: z
        .string()
        .default("A")
        .describe("First X label."),
      xNamingStyle: z
        .enum(["alphabetic", "numeric"])
        .default("alphabetic")
        .describe("alphabetic or numeric."),
      yCount: z
        .number()
        .int()
        .positive()
        .describe("Y grid count."),
      ySpacing: z
        .number()
        .positive()
        .describe("Y spacing, mm."),
      yStartLabel: z
        .string()
        .default("1")
        .describe("First Y label."),
      yNamingStyle: z
        .enum(["alphabetic", "numeric"])
        .default("numeric")
        .describe("alphabetic or numeric."),
      xExtentMin: z
        .number()
        .default(0)
        .describe("Min X extent, mm."),
      xExtentMax: z
        .number()
        .default(50000)
        .describe("Max X extent, mm."),
      yExtentMin: z
        .number()
        .default(0)
        .describe("Min Y extent, mm."),
      yExtentMax: z
        .number()
        .default(50000)
        .describe("Max Y extent, mm."),
      elevation: z
        .number()
        .default(0)
        .describe("Grid elevation, mm."),
      xStartPosition: z
        .number()
        .default(0)
        .describe("First X grid position, mm."),
      yStartPosition: z
        .number()
        .default(0)
        .describe("First Y grid position, mm."),
    },
    async (args, extra) => {
      const params = {
        xCount: args.xCount,
        xSpacing: args.xSpacing,
        xStartLabel: args.xStartLabel,
        xNamingStyle: args.xNamingStyle,
        yCount: args.yCount,
        ySpacing: args.ySpacing,
        yStartLabel: args.yStartLabel,
        yNamingStyle: args.yNamingStyle,
        xExtentMin: args.xExtentMin,
        xExtentMax: args.xExtentMax,
        yExtentMin: args.yExtentMin,
        yExtentMax: args.yExtentMax,
        elevation: args.elevation,
        xStartPosition: args.xStartPosition,
        yStartPosition: args.yStartPosition,
      };

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("create_grid", params);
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
              text: `Create grid failed: ${
                error instanceof Error ? error.message : String(error)
              }`,
            },
          ],
        };
      }
    }
  );
}
