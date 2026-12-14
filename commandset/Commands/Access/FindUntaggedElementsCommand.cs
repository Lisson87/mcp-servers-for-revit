using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;
using ElementIdExtensions = RevitMCPCommandSet.Utils.ElementIdExtensions;

namespace RevitMCPCommandSet.Commands.Access
{
    public class FindUntaggedElementsCommand : ExternalEventCommandBase
    {
        private FindUntaggedElementsEventHandler _handler => (FindUntaggedElementsEventHandler)base.Handler;

        public override string CommandName => "find_untagged_elements";

        public FindUntaggedElementsCommand(UIApplication uiApp)
            : base(new FindUntaggedElementsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                JArray categories = parameters["categories"] as JArray;
                _handler.SetParameters(
                    categories?.Select(t => t?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList(),
                    parameters.Value<int?>("viewId"),
                    Math.Max(1, Math.Min(parameters.Value<int?>("limit") ?? 500, 5000)));

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("find_untagged_elements timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to find untagged elements: {ex.Message}", ex);
            }
        }
    }

    public class FindUntaggedElementsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private static readonly List<BuiltInCategory> DefaultCategories = new List<BuiltInCategory>
        {
            BuiltInCategory.OST_Walls,
            BuiltInCategory.OST_Doors,
            BuiltInCategory.OST_Windows,
            BuiltInCategory.OST_Rooms,
            BuiltInCategory.OST_Floors,
            BuiltInCategory.OST_Columns,
            BuiltInCategory.OST_StructuralFraming,
        };

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private List<string> _categories = new List<string>();
        private int? _viewId;
        private int _limit = 500;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(List<string> categories, int? viewId, int limit)
        {
            _categories = categories ?? new List<string>();
            _viewId = viewId;
            _limit = limit;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "find_untagged_elements";

        public void Execute(UIApplication app)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                Result = Run(app, stopwatch);
            }
            catch (Exception ex)
            {
                Result = new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", ex.Message },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }
            finally
            {
                TaskCompleted = true;
                _resetEvent.Set();
            }
        }

        private object Run(UIApplication app, Stopwatch stopwatch)
        {
            Document doc = app.ActiveUIDocument?.Document;
            if (doc == null)
            {
                throw new InvalidOperationException("No active Revit document");
            }

            View targetView = ResolveView(doc, _viewId);
            List<BuiltInCategory> categories = ResolveCategories(_categories, DefaultCategories);

            var taggedIds = new HashSet<long>();
            foreach (IndependentTag tag in new FilteredElementCollector(doc, targetView.Id)
                .OfClass(typeof(IndependentTag))
                .WhereElementIsNotElementType())
            {
#if REVIT2022_OR_GREATER
                foreach (ElementId id in tag.GetTaggedLocalElementIds())
                {
                    if (id != ElementId.InvalidElementId)
                    {
                        taggedIds.Add(id.GetValue());
                    }
                }
#else
                if (tag.TaggedLocalElementId != ElementId.InvalidElementId)
                {
                    taggedIds.Add(tag.TaggedLocalElementId.GetValue());
                }
#endif
            }

            foreach (SpatialElementTag spatialTag in new FilteredElementCollector(doc, targetView.Id)
                .OfClass(typeof(SpatialElementTag))
                .WhereElementIsNotElementType())
            {
                Element tagged = null;
                if (spatialTag is Autodesk.Revit.DB.Architecture.RoomTag roomTag)
                {
                    tagged = roomTag.Room;
                }
                else if (spatialTag is Autodesk.Revit.DB.Mechanical.SpaceTag spaceTag)
                {
                    tagged = spaceTag.Space;
                }
                else if (spatialTag is AreaTag areaTag)
                {
                    tagged = areaTag.Area;
                }

                if (tagged != null)
                {
                    taggedIds.Add(tagged.Id.GetValue());
                }
            }

            var found = new List<object>();
            int totalChecked = 0;
            int untaggedCount = 0;

            foreach (BuiltInCategory category in categories)
            {
                foreach (Element element in new FilteredElementCollector(doc, targetView.Id)
                    .OfCategory(category)
                    .WhereElementIsNotElementType())
                {
                    totalChecked++;
                    if (taggedIds.Contains(element.Id.GetValue()))
                    {
                        continue;
                    }

                    untaggedCount++;
                    if (found.Count < _limit)
                    {
                        found.Add(new Dictionary<string, object>
                        {
                            { "elementId", element.Id.GetValue() },
                            { "name", element.Name ?? "" },
                            { "category", element.Category?.Name ?? "Unknown" },
                        });
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "viewId", targetView.Id.GetValue() },
                { "viewName", targetView.Name },
                { "categories", categories.Select(c => c.ToString()).ToList() },
                { "totalChecked", totalChecked },
                { "untaggedCount", untaggedCount },
                { "returned", found.Count },
                { "truncated", untaggedCount > found.Count },
                { "elements", found },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        internal static View ResolveView(Document doc, int? viewId)
        {
            if (!viewId.HasValue)
            {
                return doc.ActiveView ?? throw new InvalidOperationException("No active view");
            }

            Element element = doc.GetElement(ElementIdExtensions.FromValue(viewId.Value));
            return element as View ?? throw new InvalidOperationException($"Element {viewId.Value} is not a view");
        }

        internal static List<BuiltInCategory> ResolveCategories(List<string> names, List<BuiltInCategory> defaults)
        {
            if (names == null || names.Count == 0)
            {
                return defaults;
            }

            var result = new List<BuiltInCategory>();
            foreach (string name in names)
            {
                string normalized = name.Trim();
                if (!normalized.StartsWith("OST_", StringComparison.OrdinalIgnoreCase))
                {
                    normalized = "OST_" + normalized;
                }

                if (Enum.TryParse(normalized, true, out BuiltInCategory category))
                {
                    result.Add(category);
                }
            }

            return result.Count > 0 ? result : defaults;
        }
    }
}
