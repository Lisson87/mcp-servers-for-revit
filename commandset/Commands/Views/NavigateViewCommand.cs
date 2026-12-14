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

namespace RevitMCPCommandSet.Commands.Views
{
    public class NavigateViewCommand : ExternalEventCommandBase
    {
        private NavigateViewEventHandler _handler => (NavigateViewEventHandler)base.Handler;

        public override string CommandName => "navigate_view";

        public NavigateViewCommand(UIApplication uiApp)
            : base(new NavigateViewEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                JArray ids = parameters["elementIds"] as JArray;
                _handler.SetParameters(
                    parameters.Value<string>("action") ?? "activate",
                    parameters.Value<int?>("viewId"),
                    parameters.Value<string>("viewName"),
                    ids?.Select(t => t.Value<int>()).Where(id => id > 0).ToList(),
                    parameters.Value<double?>("zoomFactor"));

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("navigate_view timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to navigate view: {ex.Message}", ex);
            }
        }
    }

    public class NavigateViewEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private string _action = "activate";
        private int? _viewId;
        private string _viewName;
        private List<int> _elementIds = new List<int>();
        private double? _zoomFactor;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(string action, int? viewId, string viewName, List<int> elementIds, double? zoomFactor)
        {
            _action = (action ?? "activate").Trim().ToLowerInvariant();
            _viewId = viewId;
            _viewName = viewName;
            _elementIds = elementIds ?? new List<int>();
            _zoomFactor = zoomFactor;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "navigate_view";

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
                    { "action", _action },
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

            switch (_action)
            {
                case "activate":
                    return Activate(uidoc, doc, stopwatch);
                case "zoom_to_fit":
                    return ZoomToFit(uidoc, doc, stopwatch);
                case "zoom_to_elements":
                    return ZoomToElements(uidoc, stopwatch);
                case "zoom":
                    return Zoom(uidoc, doc, stopwatch);
                case "close":
                    return Close(uidoc, doc, stopwatch);
                default:
                    throw new InvalidOperationException($"Unknown action '{_action}'");
            }
        }

        private object Activate(UIDocument uidoc, Document doc, Stopwatch stopwatch)
        {
            View view = ResolveView(doc) ?? uidoc.ActiveView;
            if (view == null)
            {
                throw new InvalidOperationException("No view to activate");
            }

            if (uidoc.ActiveView == null || !uidoc.ActiveView.Id.Equals(view.Id))
            {
                uidoc.ActiveView = view;
            }

            return Response("activate", uidoc.ActiveView, stopwatch);
        }

        private object ZoomToFit(UIDocument uidoc, Document doc, Stopwatch stopwatch)
        {
            View view = ResolveView(doc) ?? uidoc.ActiveView;
            if (view == null)
            {
                throw new InvalidOperationException("No view to zoom");
            }

            GetUIView(uidoc, view).ZoomToFit();
            return Response("zoom_to_fit", view, stopwatch);
        }

        private object ZoomToElements(UIDocument uidoc, Stopwatch stopwatch)
        {
            if (_elementIds.Count == 0)
            {
                throw new InvalidOperationException("elementIds is required for zoom_to_elements");
            }

            List<ElementId> ids = _elementIds.Select(id => ElementIdExtensions.FromValue(id)).ToList();
            uidoc.ShowElements(ids);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "action", "zoom_to_elements" },
                { "viewId", uidoc.ActiveView.Id.GetValue() },
                { "viewName", uidoc.ActiveView.Name },
                { "viewType", uidoc.ActiveView.ViewType.ToString() },
                { "elementCount", ids.Count },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private object Zoom(UIDocument uidoc, Document doc, Stopwatch stopwatch)
        {
            if (!_zoomFactor.HasValue || _zoomFactor.Value <= 0)
            {
                throw new InvalidOperationException("zoomFactor must be greater than zero");
            }

            View view = ResolveView(doc) ?? uidoc.ActiveView;
            if (view == null)
            {
                throw new InvalidOperationException("No view to zoom");
            }

            GetUIView(uidoc, view).Zoom(_zoomFactor.Value);

            var response = Response("zoom", view, stopwatch);
            ((Dictionary<string, object>)response)["zoomFactor"] = _zoomFactor.Value;
            return response;
        }

        private object Close(UIDocument uidoc, Document doc, Stopwatch stopwatch)
        {
            View view = ResolveView(doc);
            if (view == null)
            {
                throw new InvalidOperationException("viewId or viewName is required for close");
            }

            UIView uiView = uidoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view.Id);
            if (uiView == null)
            {
                throw new InvalidOperationException($"View '{view.Name}' is not open");
            }

            uiView.Close();
            return Response("close", view, stopwatch);
        }

        private View ResolveView(Document doc)
        {
            if (_viewId.HasValue && _viewId.Value > 0)
            {
                View byId = doc.GetElement(ElementIdExtensions.FromValue(_viewId.Value)) as View;
                return byId;
            }

            if (!string.IsNullOrWhiteSpace(_viewName))
            {
                string name = _viewName.Trim();
                return new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .FirstOrDefault(v => !v.IsTemplate
                        && (v.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            return null;
        }

        private static UIView GetUIView(UIDocument uidoc, View view)
        {
            UIView uiView = uidoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view.Id);
            if (uiView != null)
            {
                return uiView;
            }

            uidoc.ActiveView = view;
            uiView = uidoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view.Id);
            if (uiView == null)
            {
                throw new InvalidOperationException($"View '{view.Name}' could not be opened");
            }

            return uiView;
        }

        private static object Response(string action, View view, Stopwatch stopwatch)
        {
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "action", action },
                { "viewId", view.Id.GetValue() },
                { "viewName", view.Name },
                { "viewType", view.ViewType.ToString() },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }
    }
}
