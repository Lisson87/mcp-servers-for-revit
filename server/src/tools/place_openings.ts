import { z } from "zod";
import { McpServer } from "@modelcontextprotocol/sdk/server/mcp.js";
import { withRevitConnection } from "../utils/ConnectionManager.js";

/**
 * Batch doors/windows placement with explicit host wall and automatic
 * type creation/reuse for the requested width/height/sill. Implemented
 * server-side on top of send_code_to_revit so it works with the current
 * plugin build (no commandset redeployment needed).
 *
 * The generated C# code:
 *  - resolves the host wall by id (long-id safe),
 *  - projects the given (x, y) onto the wall location curve,
 *  - finds or creates a family symbol of the requested size
 *    (type name "KP D<W>x<H" for doors, "KP W<W>x<H" for windows),
 *  - places the instance and sets the sill height for windows,
 *  - returns per-item results (ok/id/type/width or error).
 */
export function registerPlaceOpeningsTool(server: McpServer) {
  server.tool(
    "place_openings",
    "Batch-place doors/windows into an explicit host wall. Each item: kind (door|window), wallId, point x/y in mm near the wall (projected onto it), width, height in mm; sill in mm for windows (default 800). A family type with matching size is reused or created by duplication. Returns per-item success with element id and actual type name.",
    {
      data: z
        .array(
          z.object({
            kind: z.enum(["door", "window"]),
            wallId: z.number().describe("ElementId of the host wall"),
            x: z.number().describe("Point X in mm (projected onto the host wall)"),
            y: z.number().describe("Point Y in mm (projected onto the host wall)"),
            width: z.number().describe("Opening width in mm"),
            height: z.number().describe("Opening height in mm"),
            sill: z.number().optional().describe("Sill height in mm for windows (default 800; ignored for doors)"),
            flipFacing: z.boolean().optional().describe("Flip facing orientation (default false)"),
          })
        )
        .describe("Array of openings to place"),
    },
    async (args, extra) => {
      const items = args.data;
      const payload = JSON.stringify(items);
      const code = [
        "var doc = document;",
        "var res = new List<object>();",
        "double MM = 1.0 / 304.8;",
        "var items = Newtonsoft.Json.Linq.JArray.Parse(System.Convert.ToString(parameters[0]));",
        "var lvl = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).FirstOrDefault();",
        "var walls = new FilteredElementCollector(doc).OfClass(typeof(Wall)).WhereElementIsNotElementType().Cast<Wall>().ToList();",
        "Func<Element, string, Parameter> P = (e, nm) => { foreach (Parameter pp in e.Parameters) { if (pp.Definition.Name == nm) return pp; } return null; };",
        "foreach (var it in items) {",
        "  string kind = it.Value<string>(\"kind\");",
        "  long wallId = it.Value<long>(\"wallId\");",
        "  double px = it.Value<double>(\"x\") * MM;",
        "  double py = it.Value<double>(\"y\") * MM;",
        "  double width = it.Value<double>(\"width\") * MM;",
        "  double height = it.Value<double>(\"height\") * MM;",
        "  double sill = it[\"sill\"] != null ? it.Value<double>(\"sill\") * MM : (kind == \"window\" ? 800.0 * MM : 0.0);",
        "  bool flip = it[\"flipFacing\"] != null && it.Value<bool>(\"flipFacing\");",
        "  try {",
        "    var wall = walls.FirstOrDefault(w => w.Id.Value == wallId);",
        "    if (wall == null) { res.Add(new Dictionary<string, object> { { \"ok\", false }, { \"why\", \"wall not found: \" + wallId } }); continue; }",
        "    var cat = kind == \"door\" ? (int)BuiltInCategory.OST_Doors : (int)BuiltInCategory.OST_Windows;",
        "    var allSyms = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().Where(s => s.Category != null && s.Category.Id.Value == cat).ToList();",
        "    if (allSyms.Count == 0) { res.Add(new Dictionary<string, object> { { \"ok\", false }, { \"why\", \"no family symbols of kind \" + kind } }); continue; }",
        "    string tname = (kind == \"door\" ? \"KP D\" : \"KP W\") + Math.Round(width * 304.8) + \"x\" + Math.Round(height * 304.8);",
        "    var sym = allSyms.FirstOrDefault(s => s.Name == tname);",
        "    if (sym == null) {",
        "      var baseSym = allSyms.OrderByDescending(s => s.Family.Id.Value).First();",
        "      sym = baseSym.Duplicate(tname) as FamilySymbol;",
        "      var wp = P(sym, \"Ширина\");",
        "      if (wp == null) wp = P(sym, \"Width\");",
        "      if (wp != null && !wp.IsReadOnly) wp.Set(width);",
        "      var hp = P(sym, \"Высота\");",
        "      if (hp == null) hp = P(sym, \"Height\");",
        "      if (hp != null && !hp.IsReadOnly) hp.Set(height);",
        "    }",
        "    if (!sym.IsActive) sym.Activate();",
        "    var locCurve = wall.Location as LocationCurve;",
        "    var targetPt = new XYZ(px, py, 0);",
        "    XYZ placePt = targetPt;",
        "    if (locCurve != null) {",
        "      var pr = locCurve.Curve.Project(targetPt);",
        "      if (pr != null) placePt = pr.XYZPoint;",
        "    }",
        "    var fi = doc.Create.NewFamilyInstance(placePt, sym, wall, lvl, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);",
        "    if (fi == null) { res.Add(new Dictionary<string, object> { { \"ok\", false }, { \"why\", \"instance not created\" } }); continue; }",
        "    if (kind == \"window\") {",
        "      var sp = fi.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);",
        "      if (sp != null && !sp.IsReadOnly) sp.Set(sill);",
        "    }",
        "    if (flip) { var lp2 = fi.Location as LocationPoint; if (lp2 != null) lp2.Rotate(Line.CreateBound(placePt, placePt + XYZ.BasisZ), 3.14159265); }",
        "    res.Add(new Dictionary<string, object> { { \"ok\", true }, { \"id\", fi.Id.Value }, { \"type\", sym.Name }, { \"wall\", wall.Id.Value } });",
        "  } catch (Exception ex) {",
        "    res.Add(new Dictionary<string, object> { { \"ok\", false }, { \"why\", ex.Message }, { \"kind\", kind }, { \"wall\", wallId } });",
        "  }",
        "}",
        "return new Dictionary<string, object> { { \"placed\", res } };",
      ].join("\n");

      try {
        const response = await withRevitConnection(async (revitClient) => {
          return await revitClient.sendCommand("send_code_to_revit", {
            code: code,
            parameters: [payload],
            transactionMode: "auto",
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
              text: `place_openings failed: ${error instanceof Error ? error.message : String(error)}`,
            },
          ],
        };
      }
    }
  );
}
