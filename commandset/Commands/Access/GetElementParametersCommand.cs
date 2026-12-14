using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using ElementIdExtensions = RevitMCPCommandSet.Utils.ElementIdExtensions;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Commands.Access
{
    public class GetElementParametersCommand : ExternalEventCommandBase
    {
        private GetElementParametersEventHandler _handler =>
            (GetElementParametersEventHandler)base.Handler;

        public override string CommandName => "get_element_parameters";

        public GetElementParametersCommand(UIApplication uiApp)
            : base(new GetElementParametersEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                List<long> ids = parameters["elementIds"]?.ToObject<List<long>>();
                if (ids == null || ids.Count == 0)
                {
                    throw new ArgumentException("elementIds is required");
                }

                _handler.SetParameters(
                    ids,
                    parameters["names"]?.ToObject<List<string>>(),
                    parameters.Value<bool?>("typeParameters") ?? true,
                    parameters.Value<int?>("limit") ?? 100);

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("get_element_parameters timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to get element parameters: {ex.Message}", ex);
            }
        }
    }

    public class GetElementParametersEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private List<long> _ids = new List<long>();
        private List<string> _names;
        private bool _includeTypeParameters = true;
        private int _limit = 100;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(List<long> ids, List<string> names, bool includeTypeParameters, int limit)
        {
            _ids = ids ?? new List<long>();
            _names = names?
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .ToList();
            _includeTypeParameters = includeTypeParameters;
            _limit = Math.Min(Math.Max(limit, 1), 500);
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "get_element_parameters";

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

            var elements = new List<object>();
            int processed = 0;

            foreach (long id in _ids.Take(_limit))
            {
                processed += 1;
                Element element = doc.GetElement(ElementIdExtensions.FromValue(id));
                if (element == null)
                {
                    elements.Add(new Dictionary<string, object>
                    {
                        { "id", id },
                        { "error", "element not found" },
                    });
                    continue;
                }

                var item = new Dictionary<string, object>
                {
                    { "id", id },
                    { "name", element.Name },
                    { "category", element.Category?.Name },
                };

                Dictionary<string, object> parameters = ReadParameters(element, _names);
                if (parameters.Count > 0)
                {
                    item["params"] = parameters;
                }

                if (_includeTypeParameters)
                {
                    ElementId typeId = element.GetTypeId();
                    if (typeId != ElementId.InvalidElementId)
                    {
                        Element typeElement = doc.GetElement(typeId);
                        if (typeElement != null)
                        {
                            item["type"] = typeElement.Name;
                            Dictionary<string, object> typeParameters = ReadParameters(typeElement, _names);
                            if (typeParameters.Count > 0)
                            {
                                item["typeParams"] = typeParameters;
                            }
                        }
                    }
                }

                elements.Add(item);
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "total", _ids.Count },
                { "returned", processed },
                { "truncated", _ids.Count > _limit },
                { "elements", elements },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private static Dictionary<string, object> ReadParameters(Element element, List<string> names)
        {
            var result = new Dictionary<string, object>();

            foreach (Parameter parameter in element.Parameters)
            {
                string name = parameter.Definition?.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (names != null && names.Count > 0 &&
                    !names.Any(filter => name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    continue;
                }

                if (!parameter.HasValue)
                {
                    continue;
                }

                object value = ReadValue(parameter);
                if (value != null)
                {
                    result[name] = value;
                }

                if (result.Count >= 200)
                {
                    break;
                }
            }

            return result;
        }

        private static object ReadValue(Parameter parameter)
        {
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return parameter.AsString();
                case StorageType.Integer:
                    return parameter.AsInteger();
                case StorageType.Double:
                    string formatted = parameter.AsValueString();
                    return string.IsNullOrWhiteSpace(formatted) ? (object)parameter.AsDouble() : formatted;
                case StorageType.ElementId:
                    return parameter.AsElementId().GetValue();
                default:
                    return null;
            }
        }
    }
}
