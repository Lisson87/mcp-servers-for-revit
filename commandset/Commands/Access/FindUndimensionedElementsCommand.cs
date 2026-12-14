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
    public class FindUndimensionedElementsCommand : ExternalEventCommandBase
    {
        private FindUndimensionedElementsEventHandler _handler => (FindUndimensionedElementsEventHandler)base.Handler;

        public override string CommandName => "find_undimensioned_elements";

        public FindUndimensionedElementsCommand(UIApplication uiApp)
            : base(new FindUndimensionedElementsEventHandler(), uiApp)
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
                    throw new TimeoutException("find_undimensioned_elements timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to find undimensioned elements: {ex.Message}", ex);
            }
        }
    }

    public class FindUndimensionedElementsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private static readonly List<BuiltInCategory> DefaultCategories = new List<BuiltInCategory>
        {
            BuiltInCategory.OST_Walls,
            BuiltInCategory.OST_Doors,
            BuiltInCategory.OST_Windows,
            BuiltInCategory.OST_Columns,
            BuiltInCategory.OST_Grids,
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

        public string GetName() => "find_undimensioned_elements";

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

            View targetView = FindUntaggedElementsEventHandler.ResolveView(doc, _viewId);
            List<BuiltInCategory> categories = FindUntaggedElementsEventHandler.ResolveCategories(_categories, DefaultCategories);

            var dimensionedIds = new HashSet<long>();
            foreach (Dimension dimension in new FilteredElementCollector(doc, targetView.Id)
                .OfClass(typeof(Dimension))
                .WhereElementIsNotElementType())
            {
                ReferenceArray references = dimension.References;
                if (references == null)
                {
                    continue;
                }

                foreach (Reference reference in references)
                {
                    if (reference.ElementId != ElementId.InvalidElementId)
                    {
                        dimensionedIds.Add(reference.ElementId.GetValue());
                    }
                }
            }

            var found = new List<object>();
            int totalChecked = 0;
            int undimensionedCount = 0;

            foreach (BuiltInCategory category in categories)
            {
                foreach (Element element in new FilteredElementCollector(doc, targetView.Id)
                    .OfCategory(category)
                    .WhereElementIsNotElementType())
                {
                    totalChecked++;
                    if (dimensionedIds.Contains(element.Id.GetValue()))
                    {
                        continue;
                    }

                    undimensionedCount++;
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
                { "undimensionedCount", undimensionedCount },
                { "returned", found.Count },
                { "truncated", undimensionedCount > found.Count },
                { "elements", found },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }
    }
}
