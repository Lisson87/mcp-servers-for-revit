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

namespace RevitMCPCommandSet.Commands.Annotation
{
    public class CreateFilledRegionCommand : ExternalEventCommandBase
    {
        private CreateFilledRegionEventHandler _handler => (CreateFilledRegionEventHandler)base.Handler;

        public override string CommandName => "create_filled_region";

        public CreateFilledRegionCommand(UIApplication uiApp)
            : base(new CreateFilledRegionEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters["boundaryPoints"] as JArray,
                    parameters.Value<int?>("viewId"),
                    parameters.Value<string>("filledRegionTypeName"),
                    parameters.Value<string>("ref"));

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("create_filled_region timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to create filled region: {ex.Message}", ex);
            }
        }
    }

    public class CreateFilledRegionEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private JArray _boundaryPoints;
        private int? _viewId;
        private string _typeName;
        private string _refValue;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(JArray boundaryPoints, int? viewId, string typeName, string refValue = null)
        {
            _boundaryPoints = boundaryPoints;
            _viewId = viewId;
            _typeName = typeName;
            _refValue = refValue;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "create_filled_region";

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

            if (_boundaryPoints == null || _boundaryPoints.Count < 3)
            {
                throw new InvalidOperationException("boundaryPoints must contain at least 3 points");
            }

            View view = _viewId.HasValue && _viewId.Value > 0
                ? doc.GetElement(ElementIdExtensions.FromValue(_viewId.Value)) as View
                : doc.ActiveView;

            if (view == null)
            {
                throw new InvalidOperationException("View not found");
            }

            if (!string.IsNullOrWhiteSpace(_refValue))
            {
                var regionRefIndex = ElementRef.Load(new FilteredElementCollector(doc).OfClass(typeof(FilledRegion)).WhereElementIsNotElementType());
                if (regionRefIndex.TryGetValue(_refValue.Trim(), out long existingRegionId))
                {
                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "skipped", 1 },
                        { "filledRegionId", existingRegionId },
                        { "ms", stopwatch.ElapsedMilliseconds },
                    };
                }
            }

            FilledRegionType regionType = ResolveType(doc);
            List<XYZ> points = ReadPoints();
            if (points.Count < 3)
            {
                throw new InvalidOperationException("Boundary has fewer than 3 unique points");
            }

            var loop = new CurveLoop();
            for (int i = 0; i < points.Count; i++)
            {
                XYZ start = points[i];
                XYZ end = points[(i + 1) % points.Count];
                if (start.DistanceTo(end) < 1e-6)
                {
                    throw new InvalidOperationException("Boundary contains a zero-length segment");
                }
                loop.Append(Line.CreateBound(start, end));
            }

            FilledRegion region;
            using (Transaction transaction = new Transaction(doc, "Create filled region"))
            {
                transaction.Start();
                try
                {
                    region = FilledRegion.Create(doc, regionType.Id, view.Id, new List<CurveLoop> { loop });
                    if (!string.IsNullOrWhiteSpace(_refValue))
                    {
                        try { ElementRef.Set(region, "mcp:" + _refValue.Trim()); } catch { /* ignore */ }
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
                { "ok", true },
                { "filledRegionId", region.Id.GetValue() },
                { "typeName", regionType.Name ?? "" },
                { "viewId", view.Id.GetValue() },
                { "viewName", view.Name },
                { "pointCount", points.Count },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private List<XYZ> ReadPoints()
        {
            var points = new List<XYZ>();
            foreach (JToken token in _boundaryPoints)
            {
                var point = new XYZ(
                    (token.Value<double?>("x") ?? 0) / 304.8,
                    (token.Value<double?>("y") ?? 0) / 304.8,
                    0);

                if (points.Count == 0 || points[points.Count - 1].DistanceTo(point) > 1e-6)
                {
                    points.Add(point);
                }
            }

            if (points.Count > 1 && points[0].DistanceTo(points[points.Count - 1]) < 1e-6)
            {
                points.RemoveAt(points.Count - 1);
            }

            return points;
        }

        private FilledRegionType ResolveType(Document doc)
        {
            List<FilledRegionType> types = new FilteredElementCollector(doc)
                .OfClass(typeof(FilledRegionType))
                .Cast<FilledRegionType>()
                .ToList();

            if (types.Count == 0)
            {
                throw new InvalidOperationException("No filled region type found");
            }

            if (!string.IsNullOrWhiteSpace(_typeName))
            {
                FilledRegionType match = types.FirstOrDefault(t =>
                    string.Equals(t.Name, _typeName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    throw new InvalidOperationException($"Filled region type '{_typeName}' not found");
                }
                return match;
            }

            return types[0];
        }
    }
}
