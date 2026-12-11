import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

/**
 * One-call model survey: levels, wall types with real widths, door/window
 * family symbols with their width/height parameter values and placement
 * counts, plus per-category totals. Implemented server-side on top of
 * send_code_to_revit (read-only, transactionMode "none").
 */
export function registerModelSurveyTool(server: McpServer) {
  server.tool(
    "model_survey",
    "Read model structure in one call: levels (name + elevation), wall types (name + real width), floor/roof types, door and window family symbols (name + width/height parameters) with placed-instance counts, and total counts per category.",
    {},
    async (args, extra) => {
      const code = [
        "var doc = document;",
        "double MM = 1.0 / 304.8;",
        "Func<Element, string, Parameter> P = (e, nm) => { foreach (Parameter pp in e.Parameters) { if (pp.Definition.Name == nm) return pp; } return null; };",
        "var res = new Dictionary<string, object>();",
        "var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).ToList();",
        "res[\"levels\"] = levels.Select(l => new Dictionary<string, object> { { \"name\", l.Name }, { \"elevationMM\", Math.Round(l.Elevation * 304.8) } }).ToList();",
        "var wallTypes = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().ToList();",
        "res[\"wallTypes\"] = wallTypes.Select(w => new Dictionary<string, object> { { \"id\", w.Id.Value }, { \"name\", w.Name }, { \"widthMM\", Math.Round(w.Width * 304.8) } }).ToList();",
        "res[\"floorTypes\"] = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().Select(f => new Dictionary<string, object> { { \"id\", f.Id.Value }, { \"name\", f.Name } }).ToList();",
        "res[\"roofTypes\"] = new FilteredElementCollector(doc).OfClass(typeof(RoofType)).Cast<RoofType>().Select(f => new Dictionary<string, object> { { \"id\", f.Id.Value }, { \"name\", f.Name } }).ToList();",
        "var doors = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Doors).WhereElementIsNotElementType().Cast<FamilyInstance>().ToList();",
        "var windows = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Windows).WhereElementIsNotElementType().Cast<FamilyInstance>().ToList();",
        "Func<IEnumerable<FamilyInstance>, List<object>> symInfo = (instances) => {",
        "  var outList = new List<object>();",
        "  var groups = instances.GroupBy(i => i.Symbol.Id.Value).ToList();",
        "  foreach (var g in groups) {",
        "    var s = g.First().Symbol;",
        "    var wp = P(s, \"Ширина\"); if (wp == null) wp = P(s, \"Width\");",
        "    var hp = P(s, \"Высота\"); if (hp == null) hp = P(s, \"Height\");",
        "    outList.Add(new Dictionary<string, object> { { \"id\", s.Id.Value }, { \"family\", s.Family.Name }, { \"type\", s.Name }, { \"widthMM\", wp != null ? Math.Round(wp.AsDouble() * 304.8) : -1 }, { \"heightMM\", hp != null ? Math.Round(hp.AsDouble() * 304.8) : -1 }, { \"count\", g.Count() } });",
        "  }",
        "  return outList;",
        "};",
        "res[\"doorSymbols\"] = symInfo(doors);",
        "res[\"windowSymbols\"] = symInfo(windows);",
        "res[\"counts\"] = new Dictionary<string, object> { { \"walls\", new FilteredElementCollector(doc).OfClass(typeof(Wall)).WhereElementIsNotElementType().GetElementCount() }, { \"doors\", doors.Count }, { \"windows\", windows.Count }, { \"floors\", new FilteredElementCollector(doc).OfClass(typeof(Floor)).WhereElementIsNotElementType().GetElementCount() }, { \"roofs\", new FilteredElementCollector(doc).OfClass(typeof(RoofBase)).WhereElementIsNotElementType().GetElementCount() }, { \"rooms\", new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().GetElementCount() } };",
        "res[\"doc\"] = doc.Title;",
        "return res;",
      ].join("\n");

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("send_code_to_revit", {
            code: code,
            parameters: [],
            transactionMode: "none",
          });
        });

        return {
          content: [{ type: "text", text: JSON.stringify(response, null, 2) }],
        };
      } catch (error) {
        return {
          content: [
            {
              type: "text",
              text: "model_survey failed: " + (error instanceof Error ? error.message : String(error)),
            },
          ],
        };
      }
    }
  );
}
