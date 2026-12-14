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
    public class PlaceViewportCommand : ExternalEventCommandBase
    {
        private PlaceViewportEventHandler _handler =>
            (PlaceViewportEventHandler)base.Handler;

        public override string CommandName => "place_viewport";

        public PlaceViewportCommand(UIApplication uiApp)
            : base(new PlaceViewportEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<long?>("sheetId"),
                    parameters.Value<string>("sheetNumber"),
                    parameters.Value<long?>("viewId"),
                    parameters.Value<string>("viewName"),
                    parameters.Value<double?>("x") ?? 20,
                    parameters.Value<double?>("y") ?? 20,
                    parameters.Value<bool?>("dryRun") ?? false);

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("place_viewport timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to place viewport: {ex.Message}", ex);
            }
        }
    }

    public class PlaceViewportEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private const double MmPerFoot = 304.8;

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private long? _sheetId;
        private string _sheetNumber;
        private long? _viewId;
        private string _viewName;
        private double _x = 20;
        private double _y = 20;
        private bool _dryRun;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(
            long? sheetId,
            string sheetNumber,
            long? viewId,
            string viewName,
            double x,
            double y,
            bool dryRun)
        {
            _sheetId = sheetId;
            _sheetNumber = sheetNumber;
            _viewId = viewId;
            _viewName = viewName;
            _x = x;
            _y = y;
            _dryRun = dryRun;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "place_viewport";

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

            ViewSheet sheet = ResolveSheet(doc);
            if (sheet == null)
            {
                throw new ArgumentException("sheet not found");
            }

            View view = ResolveView(doc);
            if (view == null)
            {
                throw new ArgumentException("view not found");
            }

            if (!Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id))
            {
                throw new InvalidOperationException(
                    "view cannot be added (already placed or not placeable)");
            }

            if (_dryRun)
            {
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "dryRun", true },
                    { "sheetId", sheet.Id.GetValue() },
                    { "viewId", view.Id.GetValue() },
                    { "x", _x },
                    { "y", _y },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            long viewportId;

            using (var transaction = new Transaction(doc, "place_viewport"))
            {
                var warningCollector = new BatchWarningCollector();
                BatchFailure.Attach(transaction, warningCollector);
                transaction.Start();

                try
                {
                    XYZ point = new XYZ(_x / MmPerFoot, _y / MmPerFoot, 0);
                    Viewport viewport = Viewport.Create(doc, sheet.Id, view.Id, point);
                    viewportId = viewport.Id.GetValue();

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
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "viewportId", viewportId },
                { "sheetId", sheet.Id.GetValue() },
                { "viewId", view.Id.GetValue() },
                { "x", _x },
                { "y", _y },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private ViewSheet ResolveSheet(Document doc)
        {
            if (_sheetId.HasValue)
            {
                return doc.GetElement(ElementIdExtensions.FromValue(_sheetId.Value)) as ViewSheet;
            }

            if (string.IsNullOrWhiteSpace(_sheetNumber))
            {
                throw new ArgumentException("sheetId or sheetNumber is required");
            }

            return new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSheet))
                .Cast<ViewSheet>()
                .FirstOrDefault(s => string.Equals(
                    s.SheetNumber, _sheetNumber, StringComparison.OrdinalIgnoreCase));
        }

        private View ResolveView(Document doc)
        {
            if (_viewId.HasValue)
            {
                return doc.GetElement(ElementIdExtensions.FromValue(_viewId.Value)) as View;
            }

            if (string.IsNullOrWhiteSpace(_viewName))
            {
                throw new ArgumentException("viewId or viewName is required");
            }

            return new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .FirstOrDefault(v =>
                    !v.IsTemplate &&
                    !(v is ViewSheet) &&
                    string.Equals(v.Name, _viewName, StringComparison.OrdinalIgnoreCase));
        }
    }
}
