import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";
import { toolResult, detailSchema } from "../utils/format.js";

const fieldSchema = z.object({
  parameterName: z.string().describe("Schedulable field name as shown in Revit."),
  heading: z.string().optional().describe("Custom column heading."),
  isHidden: z.boolean().optional().describe("Hide the column."),
  horizontalAlignment: z.enum(["Left", "Center", "Right"]).optional(),
  gridColumnWidth: z.number().optional().describe("Raw Revit column width (internal units)."),
  widthMm: z.number().optional().describe("Column width in mm; takes precedence over gridColumnWidth."),
});

export function registerCreateScheduleTool(server: McpServer) {
  server.tool(
    "create_schedule",
    "Create a native Revit schedule (regular, key, material takeoff, note block, sheet/view list, revision, keynote legend) with fields, filters, sorting and totals.",
    {
      scheduleType: z
        .enum([
          "regular",
          "key_schedule",
          "material_takeoff",
          "note_block",
          "sheet_list",
          "view_list",
          "revision_schedule",
          "keynote_legend",
        ])
        .default("regular"),
      categoryName: z
        .string()
        .optional()
        .describe("BuiltInCategory, e.g. OST_Walls or Walls. Required for category schedules."),
      categoryId: z.number().optional().describe("Category id; alternative to categoryName."),
      familyId: z.number().optional().describe("Family id for note_block schedules."),
      name: z.string().optional().describe("Schedule name."),
      fields: z.array(fieldSchema).optional().describe("Fields to add, in order."),
      filters: z
        .array(
          z.object({
            fieldName: z.string(),
            filterType: z.string().default("Equal").describe("ScheduleFilterType, e.g. Equal, NotEqual, Contains."),
            filterValue: z.string().optional(),
          })
        )
        .optional(),
      sortFields: z
        .array(
          z.object({
            fieldName: z.string(),
            sortOrder: z.enum(["Ascending", "Descending"]).default("Ascending"),
          })
        )
        .optional(),
      groupFields: z
        .array(
          z.object({
            fieldName: z.string(),
            sortOrder: z.enum(["Ascending", "Descending"]).default("Ascending"),
            showHeader: z.boolean().optional(),
            showFooter: z.boolean().optional(),
            showBlankLine: z.boolean().optional(),
          })
        )
        .optional(),
      isItemized: z.boolean().optional().describe("Show every instance as a separate row."),
      showTitle: z.boolean().optional(),
      showHeaders: z.boolean().optional(),
      showGridLines: z.boolean().optional(),
      showGrandTotal: z.boolean().optional(),
      showGrandTotalCount: z.boolean().optional(),
      grandTotalTitle: z.string().optional(),
      includeLinkedFiles: z.boolean().optional(),
      detail: detailSchema,
    },
    async (args) => {
      try {
        const response = await withRevitConnection((revitClient) =>
          revitClient.sendCommand("create_schedule", args)
        );

        return toolResult(response, args.detail);
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: `Create schedule failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
