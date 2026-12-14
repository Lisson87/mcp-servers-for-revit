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
    public class GetLinkedElementsCommand : ExternalEventCommandBase
    {
        private GetLinkedElementsEventHandler _handler => (GetLinkedElementsEventHandler)base.Handler;

        public override string CommandName => "get_linked_elements";

        public GetLinkedElementsCommand(UIApplication uiApp)
            : base(new GetLinkedElementsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                JArray categories = parameters["categories"] as JArray;
                JArray parameterNames = parameters["parameterNames"] as JArray;

                _handler.SetParameters(
                    parameters.Value<string>("linkName"),
                    categories?.Select(t => t?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList(),
                    parameterNames?.Select(t => t?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).ToList(),
                    Math.Max(1, Math.Min(parameters.Value<int?>("maxElements") ?? 5000, 20000)));

                if (!RaiseAndWaitForCompletion(180000))
                {
                    throw new TimeoutException("get_linked_elements timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to get linked elements: {ex.Message}", ex);
            }
        }
    }

    public class GetLinkedElementsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private string _linkName;
        private List<string> _categories = new List<string>();
        private List<string> _parameterNames = new List<string>();
        private int _maxElements = 5000;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(string linkName, List<string> categories, List<string> parameterNames, int maxElements)
        {
            _linkName = linkName;
            _categories = categories ?? new List<string>();
            _parameterNames = parameterNames ?? new List<string>();
            _maxElements = maxElements;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "get_linked_elements";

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

            List<RevitLinkInstance> instances = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .Where(i => string.IsNullOrWhiteSpace(_linkName)
                    || (i.Name ?? "").IndexOf(_linkName.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();

            var links = new List<Dictionary<string, object>>();
            int totalElements = 0;

            foreach (RevitLinkInstance instance in instances)
            {
                Document linkDoc = instance.GetLinkDocument();
                if (linkDoc == null)
                {
                    links.Add(new Dictionary<string, object>
                    {
                        { "linkId", instance.Id.GetValue() },
                        { "linkTypeId", instance.GetTypeId().GetValue() },
                        { "linkName", instance.Name ?? "" },
                        { "isLoaded", false },
                        { "elementCount", 0 },
                        { "elements", new List<object>() },
                    });
                    continue;
                }

                var seen = new HashSet<long>();
                var elements = new List<Element>();
                var unknownCategories = new List<string>();
                bool truncated = false;

                if (_categories.Count > 0)
                {
                    foreach (string categoryName in _categories)
                    {
                        Category category = ResolveCategory(linkDoc, categoryName);
                        if (category == null)
                        {
                            unknownCategories.Add(categoryName);
                            continue;
                        }

                        foreach (Element element in new FilteredElementCollector(linkDoc)
                            .OfCategoryId(category.Id)
                            .WhereElementIsNotElementType())
                        {
                            if (seen.Add(element.Id.GetValue()))
                            {
                                elements.Add(element);
                                if (elements.Count >= _maxElements)
                                {
                                    truncated = true;
                                    break;
                                }
                            }
                        }

                        if (truncated)
                        {
                            break;
                        }
                    }
                }
                else
                {
                    foreach (Element element in new FilteredElementCollector(linkDoc)
                        .WhereElementIsNotElementType()
                        .Where(e => e.Category != null && !e.ViewSpecific && !(e is View)))
                    {
                        elements.Add(element);
                        if (elements.Count >= _maxElements)
                        {
                            truncated = true;
                            break;
                        }
                    }
                }

                var elementData = elements.Select(e => BuildElementData(e)).ToList();
                totalElements += elementData.Count;

                var entry = new Dictionary<string, object>
                {
                    { "linkId", instance.Id.GetValue() },
                    { "linkTypeId", instance.GetTypeId().GetValue() },
                    { "linkName", instance.Name ?? "" },
                    { "documentTitle", linkDoc.Title ?? "" },
                    { "isLoaded", true },
                    { "elementCount", elementData.Count },
                    { "truncated", truncated },
                    { "elements", elementData },
                };

                if (unknownCategories.Count > 0)
                {
                    entry["unknownCategories"] = unknownCategories;
                }

                links.Add(entry);
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "linkCount", links.Count },
                { "totalElements", totalElements },
                { "links", links },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private Dictionary<string, object> BuildElementData(Element element)
        {
            var data = new Dictionary<string, object>
            {
                { "elementId", element.Id.GetValue() },
                { "category", element.Category?.Name ?? "" },
                { "name", element.Name ?? "" },
            };

            if (_parameterNames.Count > 0)
            {
                var parameters = new Dictionary<string, object>();
                foreach (string name in _parameterNames)
                {
                    parameters[name] = ReadParameter(element, name);
                }
                data["parameters"] = parameters;
            }

            return data;
        }

        private static string ReadParameter(Element element, string name)
        {
            try
            {
                Parameter parameter = element.LookupParameter(name);
                if (parameter == null || !parameter.HasValue)
                {
                    return "";
                }

                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        return parameter.AsString() ?? "";
                    case StorageType.Integer:
                        return parameter.AsValueString() ?? parameter.AsInteger().ToString();
                    case StorageType.Double:
                        return parameter.AsValueString() ?? parameter.AsDouble().ToString("0.###");
                    case StorageType.ElementId:
                        return parameter.AsValueString()
                            ?? parameter.AsElementId()?.GetValue().ToString()
                            ?? "";
                    default:
                        return "";
                }
            }
            catch
            {
                return "";
            }
        }

        private static Category ResolveCategory(Document doc, string name)
        {
            string normalized = (name ?? "").Trim();
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return null;
            }

            string enumName = normalized.StartsWith("OST_", StringComparison.OrdinalIgnoreCase)
                ? normalized
                : "OST_" + normalized;

            if (Enum.TryParse(enumName, true, out BuiltInCategory builtIn))
            {
                try
                {
                    Category byBuiltIn = Category.GetCategory(doc, builtIn);
                    if (byBuiltIn != null)
                    {
                        return byBuiltIn;
                    }
                }
                catch
                {
                }
            }

            return doc.Settings.Categories
                .Cast<Category>()
                .FirstOrDefault(c => string.Equals(c.Name, normalized, StringComparison.OrdinalIgnoreCase));
        }
    }
}
