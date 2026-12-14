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
    public class SetElementWorksetCommand : ExternalEventCommandBase
    {
        private SetElementWorksetEventHandler _handler => (SetElementWorksetEventHandler)base.Handler;

        public override string CommandName => "set_element_workset";

        public SetElementWorksetCommand(UIApplication uiApp)
            : base(new SetElementWorksetEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(parameters["requests"] as JArray);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("set_element_workset timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to set element workset: {ex.Message}", ex);
            }
        }
    }

    public class SetElementWorksetEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private JArray _requests;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(JArray requests)
        {
            _requests = requests;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "set_element_workset";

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

            if (!doc.IsWorkshared)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "isWorkshared", false },
                    { "error", "Project is not workshared; worksets are not available" },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            if (_requests == null || _requests.Count == 0)
            {
                throw new InvalidOperationException("requests must contain at least one item");
            }

            var lookup = new Dictionary<string, Workset>(StringComparer.OrdinalIgnoreCase);
            foreach (Workset workset in new FilteredWorksetCollector(doc))
            {
                lookup[workset.Name] = workset;
            }

            var results = new List<Dictionary<string, object>>();
            int updated = 0;
            int failed = 0;

            using (Transaction transaction = new Transaction(doc, "Set element workset"))
            {
                transaction.Start();
                try
                {
                    foreach (JToken token in _requests)
                    {
                        int? elementIdValue = token.Value<int?>("elementId");
                        string worksetName = token.Value<string>("worksetName");
                        var result = new Dictionary<string, object>
                        {
                            { "elementId", elementIdValue ?? 0 },
                            { "worksetName", worksetName ?? "" },
                            { "success", false },
                        };

                        try
                        {
                            if (!elementIdValue.HasValue || elementIdValue.Value <= 0)
                            {
                                throw new InvalidOperationException("elementId is required");
                            }
                            if (string.IsNullOrWhiteSpace(worksetName))
                            {
                                throw new InvalidOperationException("worksetName is required");
                            }
                            if (!lookup.TryGetValue(worksetName.Trim(), out Workset workset))
                            {
                                throw new InvalidOperationException($"Workset '{worksetName}' not found");
                            }

                            Element element = doc.GetElement(ElementIdExtensions.FromValue(elementIdValue.Value));
                            if (element == null)
                            {
                                throw new InvalidOperationException($"Element {elementIdValue.Value} not found");
                            }

                            Parameter parameter = element.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
                            if (parameter == null)
                            {
                                throw new InvalidOperationException("Element does not support workset assignment");
                            }
                            if (parameter.IsReadOnly)
                            {
                                throw new InvalidOperationException("Workset parameter is read-only");
                            }

                            parameter.Set(workset.Id.IntegerValue);
                            result["success"] = true;
                            result["worksetId"] = workset.Id.IntegerValue;
                            updated++;
                        }
                        catch (Exception ex)
                        {
                            result["error"] = ex.Message;
                            failed++;
                        }

                        results.Add(result);
                    }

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
            }

            return new Dictionary<string, object>
            {
                { "ok", updated > 0 },
                { "isWorkshared", true },
                { "requested", _requests.Count },
                { "updated", updated },
                { "failed", failed },
                { "results", results },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }
    }
}
