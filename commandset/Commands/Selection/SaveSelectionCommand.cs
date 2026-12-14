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

namespace RevitMCPCommandSet.Commands.Selection
{
    public class SaveSelectionCommand : ExternalEventCommandBase
    {
        private SaveSelectionEventHandler _handler => (SaveSelectionEventHandler)base.Handler;

        public override string CommandName => "save_selection";

        public SaveSelectionCommand(UIApplication uiApp)
            : base(new SaveSelectionEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                JArray ids = parameters["elementIds"] as JArray;
                _handler.SetParameters(
                    parameters.Value<string>("name"),
                    ids?.Select(t => t.Value<int>()).Where(id => id > 0).ToList(),
                    parameters.Value<bool?>("overwrite") ?? false);

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("save_selection timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to save selection: {ex.Message}", ex);
            }
        }
    }

    public class SaveSelectionEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private string _name;
        private List<int> _elementIds = new List<int>();
        private bool _overwrite;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(string name, List<int> elementIds, bool overwrite)
        {
            _name = name;
            _elementIds = elementIds ?? new List<int>();
            _overwrite = overwrite;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "save_selection";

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

            string name = (_name ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new InvalidOperationException("name is required");
            }

            List<ElementId> ids;
            if (_elementIds.Count > 0)
            {
                ids = _elementIds
                    .Select(id => ElementIdExtensions.FromValue(id))
                    .Where(id => doc.GetElement(id) != null)
                    .ToList();
            }
            else
            {
                ids = uidoc.Selection.GetElementIds().ToList();
            }

            if (ids.Count == 0)
            {
                throw new InvalidOperationException("No elements selected and no elementIds provided");
            }

            SelectionFilterElement existing = new FilteredElementCollector(doc)
                .OfClass(typeof(SelectionFilterElement))
                .Cast<SelectionFilterElement>()
                .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

            if (existing != null && !_overwrite)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "error", $"Selection '{name}' already exists; pass overwrite=true to replace it" },
                    { "name", name },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            SelectionFilterElement saved;
            using (Transaction transaction = new Transaction(doc, "Save selection"))
            {
                transaction.Start();
                try
                {
                    if (existing != null)
                    {
                        doc.Delete(existing.Id);
                    }

                    saved = SelectionFilterElement.Create(doc, name);
                    saved.SetElementIds(ids);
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
                { "ok", true },
                { "selectionId", saved.Id.GetValue() },
                { "name", saved.Name },
                { "elementCount", ids.Count },
                { "overwritten", existing != null },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }
    }
}
