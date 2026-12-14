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
    public class SetElementParametersCommand : ExternalEventCommandBase
    {
        private SetElementParametersEventHandler _handler =>
            (SetElementParametersEventHandler)base.Handler;

        public override string CommandName => "set_element_parameters";

        public SetElementParametersCommand(UIApplication uiApp)
            : base(new SetElementParametersEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                JArray requests = parameters["requests"] as JArray;
                if (requests == null || requests.Count == 0)
                {
                    throw new ArgumentException("requests is required");
                }

                _handler.SetParameters(
                    requests,
                    parameters.Value<bool?>("typeParameters") ?? true,
                    parameters.Value<bool?>("dryRun") ?? false);

                if (!RaiseAndWaitForCompletion(180000))
                {
                    throw new TimeoutException("set_element_parameters timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to set element parameters: {ex.Message}", ex);
            }
        }
    }

    public class SetElementParametersEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private JArray _requests;
        private bool _includeTypeParameters = true;
        private bool _dryRun;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(JArray requests, bool includeTypeParameters, bool dryRun)
        {
            _requests = requests;
            _includeTypeParameters = includeTypeParameters;
            _dryRun = dryRun;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "set_element_parameters";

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

            var failures = new List<Dictionary<string, object>>();
            int updated = 0;

            Action<Document> apply = document =>
            {
                for (int requestIndex = 0; requestIndex < _requests.Count; requestIndex++)
                {
                    if (!(_requests[requestIndex] is JObject request))
                    {
                        AddFailure(failures, requestIndex, 0, "request must be an object");
                        continue;
                    }

                    List<long> ids = request["ids"]?.ToObject<List<long>>();
                    string name = request.Value<string>("name");
                    JToken value = request["value"];

                    if (ids == null || ids.Count == 0)
                    {
                        AddFailure(failures, requestIndex, 0, "ids is required");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(name))
                    {
                        AddFailure(failures, requestIndex, 0, "name is required");
                        continue;
                    }

                    if (value == null || value.Type == JTokenType.Null)
                    {
                        AddFailure(failures, requestIndex, 0, "value is required");
                        continue;
                    }

                    foreach (long id in ids)
                    {
                        try
                        {
                            Element element = document.GetElement(ElementIdExtensions.FromValue(id));
                            if (element == null)
                            {
                                AddFailure(failures, requestIndex, id, "element not found");
                                continue;
                            }

                            Parameter parameter = FindParameter(document, element, name);
                            if (parameter == null)
                            {
                                AddFailure(failures, requestIndex, id, $"parameter not found: {name}");
                                continue;
                            }

                            if (parameter.IsReadOnly)
                            {
                                AddFailure(failures, requestIndex, id, $"parameter is read-only: {name}");
                                continue;
                            }

                            if (_dryRun)
                            {
                                updated += 1;
                                continue;
                            }

                            if (SetValue(parameter, value))
                            {
                                updated += 1;
                            }
                            else
                            {
                                AddFailure(failures, requestIndex, id, "value type mismatch");
                            }
                        }
                        catch (Exception ex)
                        {
                            AddFailure(failures, requestIndex, id, ex.Message);
                        }
                    }
                }
            };

            bool ok;
            int failed = failures.Count;

            if (_dryRun)
            {
                apply(doc);
                failed = failures.Count;
                ok = failed == 0;
            }
            else
            {
                using (var transaction = new Transaction(doc, "set_element_parameters"))
                {
                    var warningCollector = new BatchWarningCollector();
                    BatchFailure.Attach(transaction, warningCollector);
                    transaction.Start();

                    try
                    {
                        apply(doc);
                        doc.Regenerate();
                        transaction.Commit();
                    }
                    catch
                    {
                        if (transaction.GetStatus() == TransactionStatus.Started)
                        {
                            transaction.RollBack();
                        }
                        throw;
                    }

                    failed = failures.Count;
                    ok = failed == 0;
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", ok },
                { "dryRun", _dryRun },
                { _dryRun ? "wouldSet" : "updated", updated },
                { "failed", failed },
                { "fail", failures.Take(100).ToList() },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private Parameter FindParameter(Document doc, Element element, string name)
        {
            Parameter parameter = FindByName(element, name);
            if (parameter != null || !_includeTypeParameters)
            {
                return parameter;
            }

            ElementId typeId = element.GetTypeId();
            if (typeId == ElementId.InvalidElementId)
            {
                return null;
            }

            Element typeElement = doc.GetElement(typeId);
            return typeElement == null ? null : FindByName(typeElement, name);
        }

        private static Parameter FindByName(Element element, string name)
        {
            foreach (Parameter parameter in element.Parameters)
            {
                if (string.Equals(parameter.Definition?.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return parameter;
                }
            }

            return null;
        }

        private static bool SetValue(Parameter parameter, JToken value)
        {
            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        return parameter.Set(
                            value.Type == JTokenType.String ? value.Value<string>() : value.ToString());
                    case StorageType.Integer:
                        return parameter.Set(value.Value<int>());
                    case StorageType.Double:
                        return parameter.Set(value.Value<double>());
                    case StorageType.ElementId:
                        return parameter.Set(ElementIdExtensions.FromValue(value.Value<long>()));
                    default:
                        return false;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void AddFailure(
            List<Dictionary<string, object>> failures,
            int requestIndex,
            long elementId,
            string why)
        {
            if (failures.Count >= 100)
            {
                return;
            }

            var failure = new Dictionary<string, object>
            {
                { "r", requestIndex },
                { "why", why },
            };

            if (elementId != 0)
            {
                failure["id"] = elementId;
            }

            failures.Add(failure);
        }
    }
}
