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
using ElementIdExtensions = RevitMCPCommandSet.Utils.ElementIdExtensions;

namespace RevitMCPCommandSet.Commands.Views
{
    public class SetViewCropCommand : ExternalEventCommandBase
    {
        private SetViewCropEventHandler _handler => (SetViewCropEventHandler)base.Handler;

        public override string CommandName => "set_view_crop";

        public SetViewCropCommand(UIApplication uiApp)
            : base(new SetViewCropEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                JArray elementIds = parameters["elementIds"] as JArray;
                _handler.SetParameters(
                    parameters.Value<int?>("viewId"),
                    parameters.Value<bool?>("cropActive"),
                    parameters.Value<bool?>("cropVisible"),
                    elementIds?.Select(t => t.Value<int>()).Where(id => id > 0).ToList(),
                    parameters.Value<double?>("offsetMm") ?? 300,
                    parameters.Value<double?>("minXMm"),
                    parameters.Value<double?>("minYMm"),
                    parameters.Value<double?>("maxXMm"),
                    parameters.Value<double?>("maxYMm"),
                    parameters.Value<bool?>("reset") ?? false);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("set_view_crop timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to set view crop: {ex.Message}", ex);
            }
        }
    }

    public class SetViewCropEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private int? _viewId;
        private bool? _cropActive;
        private bool? _cropVisible;
        private List<int> _elementIds = new List<int>();
        private double _offsetMm = 300;
        private double? _minXMm;
        private double? _minYMm;
        private double? _maxXMm;
        private double? _maxYMm;
        private bool _reset;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(
            int? viewId,
            bool? cropActive,
            bool? cropVisible,
            List<int> elementIds,
            double offsetMm,
            double? minXMm,
            double? minYMm,
            double? maxXMm,
            double? maxYMm,
            bool reset)
        {
            _viewId = viewId;
            _cropActive = cropActive;
            _cropVisible = cropVisible;
            _elementIds = elementIds ?? new List<int>();
            _offsetMm = offsetMm;
            _minXMm = minXMm;
            _minYMm = minYMm;
            _maxXMm = maxXMm;
            _maxYMm = maxYMm;
            _reset = reset;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "set_view_crop";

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

            View view = ResolveView(doc, uidoc, _viewId);
            var warnings = new List<string>();
            int skipped = 0;
            string mode;

            using (Transaction transaction = new Transaction(doc, "Set view crop"))
            {
                transaction.Start();
                try
                {
                    if (_reset)
                    {
                        view.CropBoxActive = false;
                        mode = "reset";
                    }
                    else if (_elementIds.Count > 0)
                    {
                        FitToElements(doc, view, warnings, ref skipped);
                        view.CropBoxActive = true;
                        mode = "elements";
                    }
                    else if (_minXMm.HasValue && _minYMm.HasValue && _maxXMm.HasValue && _maxYMm.HasValue)
                    {
                        SetExplicitBounds(view);
                        view.CropBoxActive = true;
                        mode = "bounds";
                    }
                    else
                    {
                        mode = "toggle";
                    }

                    if (_cropActive.HasValue && !_reset)
                    {
                        TrySet(() => view.CropBoxActive = _cropActive.Value, warnings, "cropActive");
                    }

                    if (_cropVisible.HasValue)
                    {
                        TrySet(() => view.CropBoxVisible = _cropVisible.Value, warnings, "cropVisible");
                    }

                    transaction.Commit();

                    BoundingBoxXYZ box = null;
                    try
                    {
                        box = view.CropBox;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"crop box not readable: {ex.Message}");
                    }

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "viewId", view.Id.GetValue() },
                        { "viewName", view.Name },
                        { "mode", mode },
                        { "cropBoxActive", view.CropBoxActive },
                        { "cropBoxVisible", view.CropBoxVisible },
                        { "cropBox", box == null ? null : ToCropBoxInfo(box) },
                        { "skippedElements", skipped },
                        { "warnings", warnings },
                        { "ms", stopwatch.ElapsedMilliseconds },
                    };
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
        }

        private static View ResolveView(Document doc, UIDocument uidoc, int? viewId)
        {
            if (!viewId.HasValue)
            {
                return uidoc.ActiveView ?? throw new InvalidOperationException("No active view");
            }

            View view = doc.GetElement(ElementIdExtensions.FromValue(viewId.Value)) as View;
            return view ?? throw new InvalidOperationException($"View {viewId.Value} not found");
        }

        private void FitToElements(Document doc, View view, List<string> warnings, ref int skipped)
        {
            BoundingBoxXYZ crop = view.CropBox
                ?? throw new InvalidOperationException("View has no crop box");
            Transform toCrop = (crop.Transform ?? Transform.Identity).Inverse;

            bool any = false;
            XYZ min = XYZ.Zero;
            XYZ max = XYZ.Zero;

            foreach (int elementId in _elementIds)
            {
                Element element = doc.GetElement(ElementIdExtensions.FromValue(elementId));
                if (element == null)
                {
                    skipped++;
                    continue;
                }

                BoundingBoxXYZ bbox = element.get_BoundingBox(view) ?? element.get_BoundingBox(null);
                if (bbox == null)
                {
                    skipped++;
                    continue;
                }

                foreach (XYZ corner in GetCorners(bbox))
                {
                    XYZ p = toCrop.OfPoint(corner);
                    if (!any)
                    {
                        min = p;
                        max = p;
                        any = true;
                    }
                    else
                    {
                        min = new XYZ(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
                        max = new XYZ(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
                    }
                }
            }

            if (!any)
            {
                throw new InvalidOperationException("Could not compute a bounding box for the specified elements");
            }

            double offset = _offsetMm / 304.8;
            crop.Min = new XYZ(min.X - offset, min.Y - offset, crop.Min.Z);
            crop.Max = new XYZ(max.X + offset, max.Y + offset, crop.Max.Z);

            if (crop.Min.X >= crop.Max.X || crop.Min.Y >= crop.Max.Y)
            {
                throw new InvalidOperationException("Computed crop box is empty");
            }

            view.CropBox = crop;
        }

        private void SetExplicitBounds(View view)
        {
            BoundingBoxXYZ crop = view.CropBox
                ?? throw new InvalidOperationException("View has no crop box");

            double minX = _minXMm.Value / 304.8;
            double minY = _minYMm.Value / 304.8;
            double maxX = _maxXMm.Value / 304.8;
            double maxY = _maxYMm.Value / 304.8;

            if (minX >= maxX || minY >= maxY)
            {
                throw new InvalidOperationException("min bounds must be less than max bounds");
            }

            crop.Min = new XYZ(minX, minY, crop.Min.Z);
            crop.Max = new XYZ(maxX, maxY, crop.Max.Z);
            view.CropBox = crop;
        }

        private static IEnumerable<XYZ> GetCorners(BoundingBoxXYZ bbox)
        {
            Transform transform = bbox.Transform ?? Transform.Identity;
            for (int i = 0; i < 8; i++)
            {
                var local = new XYZ(
                    (i & 1) == 0 ? bbox.Min.X : bbox.Max.X,
                    (i & 2) == 0 ? bbox.Min.Y : bbox.Max.Y,
                    (i & 4) == 0 ? bbox.Min.Z : bbox.Max.Z);
                yield return transform.OfPoint(local);
            }
        }

        private static object ToCropBoxInfo(BoundingBoxXYZ box)
        {
            return new Dictionary<string, object>
            {
                { "minMm", new Dictionary<string, object>
                    {
                        { "x", Math.Round(box.Min.X * 304.8, 2) },
                        { "y", Math.Round(box.Min.Y * 304.8, 2) },
                        { "z", Math.Round(box.Min.Z * 304.8, 2) },
                    }
                },
                { "maxMm", new Dictionary<string, object>
                    {
                        { "x", Math.Round(box.Max.X * 304.8, 2) },
                        { "y", Math.Round(box.Max.Y * 304.8, 2) },
                        { "z", Math.Round(box.Max.Z * 304.8, 2) },
                    }
                },
            };
        }

        private static void TrySet(Action action, List<string> warnings, string label)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                warnings.Add($"{label} not applied: {ex.Message}");
            }
        }
    }
}
