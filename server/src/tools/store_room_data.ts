import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { json } from "../utils/format.js";
import { storeRoomsBatch, getProjectByName, getRoomsByProjectId } from "../database/service.js";

const RoomSchema = z.object({
  room_id: z.string().describe("Revit element id."),
  room_name: z.string().optional().describe("Room name."),
  room_number: z.string().optional().describe("Room number."),
  department: z.string().optional().describe("Department."),
  level: z.string().optional().describe("Level."),
  area: z.number().optional().describe("Area."),
  perimeter: z.number().optional().describe("Perimeter."),
  occupancy: z.string().optional().describe("Occupancy type."),
  comments: z.string().optional().describe("Comments."),
  metadata: z.record(z.string()).optional().describe("Extra key-value fields.")
});

export function registerStoreRoomDataTool(server: McpServer) {
  server.tool(
    "store_room_data",
    "Store room data for a project in the local database.",
    {
      project_name: z.string().describe("Project name."),
      rooms: z.array(RoomSchema).describe("Rooms to store.")
    },
    async (args: any) => {
      try {
        // Get or create project
        let project = getProjectByName(args.project_name);

        if (!project) {
          return {
            content: [
              {
                type: "text",
                text: json({
                  success: false,
                  error: `Project "${args.project_name}" not found. Please store project data first using store_project_data tool.`
                })
              }
            ],
            isError: true
          };
        }

        // Store rooms
        const count = storeRoomsBatch(project.id, args.rooms);
        const rooms = getRoomsByProjectId(project.id);

        return {
          content: [
            {
              type: "text",
              text: json({
                success: true,
                message: `Stored ${count} room(s) successfully`,
                project_id: project.id,
                project_name: args.project_name,
                total_rooms: rooms.length,
                rooms_stored: count
              })
            }
          ]
        };
      } catch (error: any) {
        return {
          content: [
            {
              type: "text",
              text: json({
                success: false,
                error: error.message
              })
            }
          ],
          isError: true
        };
      }
    }
  );
}
