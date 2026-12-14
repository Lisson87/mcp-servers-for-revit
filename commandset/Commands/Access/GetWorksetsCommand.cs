using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Commands.Access
{
    public class GetWorksetsCommand : ExternalEventCommandBase
    {
        private GetWorksetsEventHandler _handler => (GetWorksetsEventHandler)base.Handler;

        public override string CommandName => "get_worksets";

        public GetWorksetsCommand(UIApplication uiApp)
            : base(new GetWorksetsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(parameters.Value<bool?>("includeSystemWorksets") ?? false);

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("get_worksets timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to get worksets: {ex.Message}", ex);
            }
        }
    }

    public class GetWorksetsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private bool _includeSystemWorksets;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(bool includeSystemWorksets)
        {
            _includeSystemWorksets = includeSystemWorksets;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "get_worksets";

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
                    { "ok", true },
                    { "isWorkshared", false },
                    { "count", 0 },
                    { "worksets", new List<object>() },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            var elementCounts = new Dictionary<int, int>();
            foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (element.Category == null || element.ViewSpecific)
                {
                    continue;
                }

                try
                {
                    int id = element.WorksetId.IntegerValue;
                    elementCounts.TryGetValue(id, out int current);
                    elementCounts[id] = current + 1;
                }
                catch
                {
                }
            }

            var worksets = new List<Dictionary<string, object>>();
            foreach (Workset workset in new FilteredWorksetCollector(doc))
            {
                if (!_includeSystemWorksets && workset.Kind != WorksetKind.UserWorkset)
                {
                    continue;
                }

                elementCounts.TryGetValue(workset.Id.IntegerValue, out int count);
                worksets.Add(new Dictionary<string, object>
                {
                    { "id", workset.Id.IntegerValue },
                    { "name", workset.Name ?? "" },
                    { "kind", workset.Kind.ToString() },
                    { "isOpen", workset.IsOpen },
                    { "isEditable", workset.IsEditable },
                    { "owner", workset.Owner ?? "" },
                    { "isDefaultWorkset", workset.IsDefaultWorkset },
                    { "isVisibleByDefault", workset.IsVisibleByDefault },
                    { "elementCount", count },
                });
            }

            worksets = worksets.OrderBy(w => w["name"]).ToList();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "isWorkshared", true },
                { "count", worksets.Count },
                { "worksets", worksets },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }
    }
}
