import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { z } from "zod";
import { json } from "../utils/format.js";
import { storeProject, getProjectByName } from "../database/service.js";

export function registerStoreProjectDataTool(server: McpServer) {
  server.tool(
    "store_project_data",
    "Store project metadata in the local database.",
    {
      project_name: z.string().describe("Project name."),
      project_path: z.string().optional().describe("File path."),
      project_number: z.string().optional().describe("Project number."),
      project_address: z.string().optional().describe("Address."),
      client_name: z.string().optional().describe("Client."),
      project_status: z.string().optional().describe("Status."),
      author: z.string().optional().describe("Author."),
      metadata: z.record(z.string()).optional().describe("Extra key-value fields.")
    },
    async (args: any) => {
      try {
        const projectId = storeProject(args);
        const project = getProjectByName(args.project_name);

        return {
          content: [
            {
              type: "text",
              text: json({
                success: true,
                message: "Project data stored successfully",
                project_id: projectId,
                project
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
