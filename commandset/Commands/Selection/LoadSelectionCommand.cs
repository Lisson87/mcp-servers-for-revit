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

namespace RevitMCPCommandSet.Commands.Selection
{
    public class LoadSelectionCommand : ExternalEventCommandBase
    {
        private LoadSelectionEventHandler _handler => (LoadSelectionEventHandler)base.Handler;

        public override string CommandName => "load_selection";

        public LoadSelectionCommand(UIApplication uiApp)
            : base(new LoadSelectionEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<string>("name"),
                    parameters.Value<bool?>("selectInView") ?? true);

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("load_selection timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to load selection: {ex.Message}", ex);
            }
        }
    }

    public class LoadSelectionEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private const int MaxIds = 5000;

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private string _name;
        private bool _selectInView = true;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(string name, bool selectInView)
        {
            _name = name;
            _selectInView = selectInView;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "load_selection";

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
            UIDocument uidoc = app.ActiveUIDocument;
            Document doc = uidoc?.Document;
            if (doc == null)
            {
                throw new InvalidOperationException("No active Revit document");
            }

            List<SelectionFilterElement> selections = new FilteredElementCollector(doc)
                .OfClass(typeof(SelectionFilterElement))
                .Cast<SelectionFilterElement>()
                .ToList();

            if (string.IsNullOrWhiteSpace(_name))
            {
                var list = selections
                    .Select(s => new Dictionary<string, object>
                    {
                        { "name", s.Name ?? "" },
                        { "elementCount", s.GetElementIds().Count },
                    })
                    .OrderBy(s => (string)s["name"])
                    .ToList();

                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "count", list.Count },
                    { "selections", list },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            string name = _name.Trim();
            SelectionFilterElement selection = selections
                .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

            if (selection == null)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", $"Selection '{name}' not found" },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            List<ElementId> ids = selection.GetElementIds()
                .Where(id => doc.GetElement(id) != null)
                .ToList();

            bool selectedInView = false;
            if (_selectInView && ids.Count > 0)
            {
                try
                {
                    uidoc.Selection.SetElementIds(ids);
                    selectedInView = true;
                }
                catch
                {
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "name", selection.Name },
                { "elementCount", ids.Count },
                { "returned", Math.Min(ids.Count, MaxIds) },
                { "truncated", ids.Count > MaxIds },
                { "elementIds", ids.Take(MaxIds).Select(id => id.GetValue()).ToList() },
                { "selectedInView", selectedInView },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }
    }
}
