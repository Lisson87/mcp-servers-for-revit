using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Commands.DataExtraction
{
    public class CheckModelHealthCommand : ExternalEventCommandBase
    {
        private CheckModelHealthEventHandler _handler => (CheckModelHealthEventHandler)base.Handler;

        public override string CommandName => "check_model_health";

        public CheckModelHealthCommand(UIApplication uiApp)
            : base(new CheckModelHealthEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters();

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("check_model_health timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to check model health: {ex.Message}", ex);
            }
        }
    }

    public class CheckModelHealthEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters()
        {
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "check_model_health";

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

            IList<FailureMessage> warnings = doc.GetWarnings();
            var warningGroups = warnings
                .GroupBy(w => w.GetDescriptionText())
                .OrderByDescending(g => g.Count())
                .Take(10)
                .Select(g => new Dictionary<string, object>
                {
                    { "message", g.Key },
                    { "count", g.Count() },
                })
                .ToList();

            int inPlaceFamilies = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>()
                .Count(fi => fi.Symbol?.Family?.IsInPlace == true);

            int importedCad = new FilteredElementCollector(doc)
                .OfClass(typeof(ImportInstance))
                .GetElementCount();

            int unplacedRooms = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType()
                .Cast<Room>()
                .Count(r => r.Area <= 0);

            List<View> printableViews = new FilteredElementCollector(doc)
                .OfClass(typeof(View))
                .Cast<View>()
                .Where(v => !v.IsTemplate && v.CanBePrinted)
                .ToList();

            HashSet<ElementId> viewsOnSheets = new HashSet<ElementId>(
                new FilteredElementCollector(doc)
                    .OfClass(typeof(Viewport))
                    .Cast<Viewport>()
                    .Select(vp => vp.ViewId));

            int unusedViews = printableViews.Count(v => !viewsOnSheets.Contains(v.Id));

            int totalElements = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .GetElementCount();

            int detailLines = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Lines)
                .WhereElementIsNotElementType()
                .GetElementCount();

            int score = 100;
            score -= Math.Min(30, warnings.Count / 10);
            score -= Math.Min(15, inPlaceFamilies * 3);
            score -= Math.Min(10, importedCad * 2);
            score -= Math.Min(10, unplacedRooms * 2);
            score -= Math.Min(10, unusedViews / 5);
            score = Math.Max(0, score);

            string grade = score >= 90 ? "A"
                : score >= 75 ? "B"
                : score >= 60 ? "C"
                : score >= 40 ? "D"
                : "F";

            var recommendations = new List<string>();
            if (warnings.Count > 50)
            {
                recommendations.Add($"resolve {warnings.Count} warnings");
            }
            if (inPlaceFamilies > 0)
            {
                recommendations.Add($"convert {inPlaceFamilies} in-place families");
            }
            if (importedCad > 0)
            {
                recommendations.Add($"remove or link {importedCad} imported CAD instances");
            }
            if (unplacedRooms > 0)
            {
                recommendations.Add($"place or delete {unplacedRooms} unplaced rooms");
            }
            if (unusedViews > 10)
            {
                recommendations.Add($"delete {unusedViews} unused views");
            }
            if (recommendations.Count == 0)
            {
                recommendations.Add("model is in good health");
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "score", score },
                { "grade", grade },
                { "totalElements", totalElements },
                { "warnings", warnings.Count },
                { "topWarnings", warningGroups },
                { "inPlaceFamilies", inPlaceFamilies },
                { "importedCad", importedCad },
                { "unplacedRooms", unplacedRooms },
                { "unusedViews", unusedViews },
                { "detailLines", detailLines },
                { "recommendations", recommendations },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }
    }
}
