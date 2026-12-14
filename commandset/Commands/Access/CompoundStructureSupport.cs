using System;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitMCPCommandSet.Commands.Access
{
    internal static class CompoundStructureSupport
    {
        internal static HostObjAttributes ResolveType(Document doc, int? typeId, string typeName, string category)
        {
            if (typeId.HasValue && typeId.Value > 0)
            {
                HostObjAttributes byId = doc.GetElement(Utils.ElementIdExtensions.FromValue(typeId.Value)) as HostObjAttributes;
                if (byId == null)
                {
                    throw new InvalidOperationException($"Element {typeId.Value} is not a wall, floor, roof or ceiling type");
                }
                return byId;
            }

            if (string.IsNullOrWhiteSpace(typeName))
            {
                throw new InvalidOperationException("Provide typeId or typeName + category");
            }

            Type typeClass = ResolveCategoryType(category);
            if (typeClass == null)
            {
                throw new InvalidOperationException($"Unsupported category '{category}'. Use Walls, Floors, Roofs or Ceilings.");
            }

            HostObjAttributes match = new FilteredElementCollector(doc)
                .OfClass(typeClass)
                .Cast<HostObjAttributes>()
                .FirstOrDefault(t => string.Equals(t.Name, typeName.Trim(), StringComparison.OrdinalIgnoreCase));

            if (match == null)
            {
                throw new InvalidOperationException($"Type '{typeName}' not found in category '{category}'");
            }

            return match;
        }

        internal static Type ResolveCategoryType(string category)
        {
            switch ((category ?? "").Trim().ToLowerInvariant())
            {
                case "walls":
                case "wall":
                    return typeof(WallType);
                case "floors":
                case "floor":
                    return typeof(FloorType);
                case "roofs":
                case "roof":
                    return typeof(RoofType);
                case "ceilings":
                case "ceiling":
                    return typeof(CeilingType);
                default:
                    return null;
            }
        }

        internal static string MaterialName(Document doc, ElementId materialId)
        {
            if (materialId == null || materialId == ElementId.InvalidElementId)
            {
                return "By Category";
            }

            Element material = doc.GetElement(materialId);
            return material?.Name ?? "By Category";
        }

        internal static string LayerFunction(CompoundStructureLayer layer)
        {
            return layer.Function.ToString();
        }
    }
}
