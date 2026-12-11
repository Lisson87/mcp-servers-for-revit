using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;

namespace revit_mcp_plugin.Core
{
    [Transaction(TransactionMode.Manual)]
    public class MCPServiceConnection : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                // 获取socket服务
                // Obtain socket service.
                SocketService service = SocketService.Instance;

                if (service.IsRunning)
                {
                    service.Stop();
                    TaskDialog.Show("revitMCP", "MCP server stopped");
                }
                else
                {
                    service.Initialize(commandData.Application);
                    service.Start();
                    TaskDialog.Show("revitMCP", $"MCP server started on 127.0.0.1:{service.Port}");
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = $"Failed to start Revit MCP server: {ex.Message}";
                TaskDialog.Show("revitMCP", message);
                return Result.Failed;
            }
        }
    }
}
