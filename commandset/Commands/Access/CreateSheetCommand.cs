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
    public class CreateSheetCommand : ExternalEventCommandBase
    {
        private CreateSheetEventHandler _handler =>
            (CreateSheetEventHandler)base.Handler;

        public override string CommandName => "create_sheet";

        public CreateSheetCommand(UIApplication uiApp)
            : base(new CreateSheetEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<string>("number"),
                    parameters.Value<string>("name"),
                    parameters.Value<string>("titleBlockName"),
                    parameters["views"] as JArray,
                    parameters.Value<bool?>("dryRun") ?? false);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("create_sheet timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to create sheet: {ex.Message}", ex);
            }
        }
    }

    public class CreateSheetEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private const double MmPerFoot = 304.8;

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private string _number;
        private string _name;
        private string _titleBlockName;
        private JArray _views;
        private bool _dryRun;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(
            string number,
            string name,
            string titleBlockName,
            JArray views,
            bool dryRun)
        {
            _number = number;
            _name = name;
            _titleBlockName = titleBlockName;
            _views = views;
            _dryRun = dryRun;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "create_sheet";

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

            if (string.IsNullOrWhiteSpace(_number))
            {
                throw new ArgumentException("number is required");
            }

            var failures = new List<Dictionary<string, object>>();
            FamilySymbol titleBlock = ResolveTitleBlock(doc, _titleBlockName);

            bool numberExists = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSheet))
                .Cast<ViewSheet>()
                .Any(s => string.Equals(s.SheetNumber, _number, StringComparison.OrdinalIgnoreCase));

            if (numberExists)
            {
                failures.Add(new Dictionary<string, object>
                {
                    { "why", $"sheet number already exists: {_number}" },
                });
            }

            var pendingViews = new List<View>();
            if (_views != null)
            {
                foreach (JToken token in _views)
                {
                    string viewName = (token as JObject)?.Value<string>("name");
                    View view = ResolveView(doc, viewName);
                    if (view == null)
                    {
                        failures.Add(new Dictionary<string, object>
                        {
                            { "view", viewName },
                            { "why", "view not found" },
                        });
                        continue;
                    }

                    pendingViews.Add(view);
                }
            }

            if (_dryRun)
            {
                var placed = new HashSet<long>(
                    new FilteredElementCollector(doc)
                        .OfClass(typeof(Viewport))
                        .Cast<Viewport>()
                        .Select(vp => vp.ViewId.GetValue()));

                foreach (View view in pendingViews)
                {
                    if (placed.Contains(view.Id.GetValue()))
                    {
                        failures.Add(new Dictionary<string, object>
                        {
                            { "view", view.Name },
                            { "why", "view is already placed on a sheet" },
                        });
                    }
                }

                return new Dictionary<string, object>
                {
                    { "ok", failures.Count == 0 },
                    { "dryRun", true },
                    { "number", _number },
                    { "name", _name },
                    { "titleBlock", titleBlock?.Name },
                    { "views", pendingViews.Select(v => v.Name).ToList() },
                    { "fail", failures },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            if (numberExists)
            {
                return new Dictionary<string, object>
                {
                    { "ok", false },
                    { "fail", failures },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            var viewports = new List<object>();
            long sheetId = 0;
            string sheetNumber = _number;
            string sheetName = _name;

            using (var transaction = new Transaction(doc, "create_sheet"))
            {
                var warningCollector = new BatchWarningCollector();
                BatchFailure.Attach(transaction, warningCollector);
                transaction.Start();

                try
                {
                    if (titleBlock != null && !titleBlock.IsActive)
                    {
                        titleBlock.Activate();
                    }

                    ViewSheet sheet = ViewSheet.Create(
                        doc,
                        titleBlock?.Id ?? ElementId.InvalidElementId);

                    if (!string.IsNullOrWhiteSpace(_number))
                    {
                        sheet.SheetNumber = _number;
                    }

                    if (!string.IsNullOrWhiteSpace(_name))
                    {
                        sheet.Name = _name;
                    }

                    sheetId = sheet.Id.GetValue();
                    sheetNumber = sheet.SheetNumber;
                    sheetName = sheet.Name;

                    int index = 0;
                    foreach (View view in pendingViews)
                    {
                        try
                        {
                            if (!Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id))
                            {
                                throw new InvalidOperationException(
                                    "view cannot be added (already placed or not placeable)");
                            }

                            double x = ReadCoordinate(_views, view.Name, "x", 20 + index * 80);
                            double y = ReadCoordinate(_views, view.Name, "y", 20);
                            XYZ point = new XYZ(x / MmPerFoot, y / MmPerFoot, 0);
                            Viewport viewport = Viewport.Create(doc, sheet.Id, view.Id, point);

                            viewports.Add(new Dictionary<string, object>
                            {
                                { "view", view.Name },
                                { "id", viewport.Id.GetValue() },
                            });
                        }
                        catch (Exception ex)
                        {
                            failures.Add(new Dictionary<string, object>
                            {
                                { "view", view.Name },
                                { "why", ex.Message },
                            });
                        }

                        index += 1;
                    }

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
                { "ok", failures.Count == 0 },
                { "sheetId", sheetId },
                { "number", sheetNumber },
                { "name", sheetName },
                { "viewports", viewports },
                { "fail", failures },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private static double ReadCoordinate(JArray views, string viewName, string key, double fallback)
        {
            JObject item = views?
                .OfType<JObject>()
                .FirstOrDefault(v => string.Equals(v.Value<string>("name"), viewName, StringComparison.OrdinalIgnoreCase));

            return item?.Value<double?>(key) ?? fallback;
        }

        private static FamilySymbol ResolveTitleBlock(Document doc, string name)
        {
            List<FamilySymbol> symbols = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .Cast<FamilySymbol>()
                .ToList();

            if (string.IsNullOrWhiteSpace(name))
            {
                return symbols.FirstOrDefault();
            }

            return symbols.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? symbols.FirstOrDefault(s => string.Equals(
                    $"{s.Family.Name}:{s.Name}", name, StringComparison.OrdinalIgnoreCase))
                ?? symbols.FirstOrDefault(s => string.Equals(
                    s.Family.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        private static View ResolveView(Document doc, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            return new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .FirstOrDefault(v =>
                    !v.IsTemplate &&
                    !(v is ViewSheet) &&
                    string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }
}
