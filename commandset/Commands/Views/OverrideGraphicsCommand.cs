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
    public class OverrideGraphicsCommand : ExternalEventCommandBase
    {
        private OverrideGraphicsEventHandler _handler => (OverrideGraphicsEventHandler)base.Handler;

        public override string CommandName => "override_graphics";

        public OverrideGraphicsCommand(UIApplication uiApp)
            : base(new OverrideGraphicsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                JArray ids = parameters["elementIds"] as JArray;
                _handler.SetParameters(
                    ids?.Select(t => t.Value<int>()).Where(id => id > 0).ToList(),
                    parameters.Value<int?>("viewId"),
                    parameters.Value<string>("action") ?? "set",
                    parameters["projectionLineColor"] as JObject,
                    parameters["surfaceForegroundColor"] as JObject,
                    parameters.Value<int?>("transparency"),
                    parameters.Value<bool?>("halftone"),
                    parameters.Value<int?>("projectionLineWeight"));

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("override_graphics timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to override graphics: {ex.Message}", ex);
            }
        }
    }

    public class OverrideGraphicsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private List<int> _elementIds = new List<int>();
        private int? _viewId;
        private string _action = "set";
        private JObject _projectionColor;
        private JObject _surfaceColor;
        private int? _transparency;
        private bool? _halftone;
        private int? _lineWeight;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(
            List<int> elementIds,
            int? viewId,
            string action,
            JObject projectionColor,
            JObject surfaceColor,
            int? transparency,
            bool? halftone,
            int? lineWeight)
        {
            _elementIds = elementIds ?? new List<int>();
            _viewId = viewId;
            _action = (action ?? "set").Trim().ToLowerInvariant();
            _projectionColor = projectionColor;
            _surfaceColor = surfaceColor;
            _transparency = transparency;
            _halftone = halftone;
            _lineWeight = lineWeight;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "override_graphics";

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
            Document doc = app.ActiveUIDocument?.Document;
            if (doc == null)
            {
                throw new InvalidOperationException("No active Revit document");
            }

            if (_elementIds.Count == 0)
            {
                throw new InvalidOperationException("elementIds must contain at least one element");
            }
            if (_action != "set" && _action != "reset")
            {
                throw new InvalidOperationException("action must be set or reset");
            }

            View view = _viewId.HasValue && _viewId.Value > 0
                ? doc.GetElement(ElementIdExtensions.FromValue(_viewId.Value)) as View
                : doc.ActiveView;

            if (view == null)
            {
                throw new InvalidOperationException("View not found");
            }

            Color projectionColor = ReadColor(_projectionColor, "projectionLineColor");
            Color surfaceColor = ReadColor(_surfaceColor, "surfaceForegroundColor");
            int? transparency = ValidateRange(_transparency, 0, 100, "transparency");
            int? lineWeight = ValidateRange(_lineWeight, 1, 16, "projectionLineWeight");

            OverrideGraphicSettings settings = _action == "reset"
                ? new OverrideGraphicSettings()
                : BuildSettings(doc, projectionColor, surfaceColor, transparency, lineWeight);

            int success = 0;
            int skipped = 0;
            var warnings = new List<string>();

            using (Transaction transaction = new Transaction(doc, "Override graphics"))
            {
                transaction.Start();
                try
                {
                    foreach (int id in _elementIds.Distinct())
                    {
                        ElementId elementId = ElementIdExtensions.FromValue(id);
                        if (doc.GetElement(elementId) == null)
                        {
                            skipped++;
                            continue;
                        }

                        try
                        {
                            view.SetElementOverrides(elementId, settings);
                            success++;
                        }
                        catch (Exception ex)
                        {
                            skipped++;
                            warnings.Add($"element {id}: {ex.Message}");
                        }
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
                { "ok", success > 0 },
                { "action", _action },
                { "viewId", view.Id.GetValue() },
                { "viewName", view.Name },
                { "successCount", success },
                { "skipped", skipped },
                { "warnings", warnings },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private OverrideGraphicSettings BuildSettings(
            Document doc,
            Color projectionColor,
            Color surfaceColor,
            int? transparency,
            int? lineWeight)
        {
            var settings = new OverrideGraphicSettings();

            if (projectionColor != null)
            {
                settings.SetProjectionLineColor(projectionColor);
            }

            if (surfaceColor != null)
            {
                settings.SetSurfaceForegroundPatternColor(surfaceColor);
                FillPatternElement solidFill = new FilteredElementCollector(doc)
                    .OfClass(typeof(FillPatternElement))
                    .Cast<FillPatternElement>()
                    .FirstOrDefault(fp => fp.GetFillPattern().IsSolidFill);
                if (solidFill != null)
                {
                    settings.SetSurfaceForegroundPatternId(solidFill.Id);
                }
            }

            if (transparency.HasValue)
            {
                settings.SetSurfaceTransparency(transparency.Value);
            }
            if (_halftone.HasValue)
            {
                settings.SetHalftone(_halftone.Value);
            }
            if (lineWeight.HasValue)
            {
                settings.SetProjectionLineWeight(lineWeight.Value);
            }

            return settings;
        }

        private static Color ReadColor(JObject token, string label)
        {
            if (token == null)
            {
                return null;
            }

            int r = token.Value<int?>("r") ?? -1;
            int g = token.Value<int?>("g") ?? -1;
            int b = token.Value<int?>("b") ?? -1;
            if (r < 0 || g < 0 || b < 0 || r > 255 || g > 255 || b > 255)
            {
                throw new InvalidOperationException($"{label} must have r, g, b in 0-255");
            }

            return new Color((byte)r, (byte)g, (byte)b);
        }

        private static int? ValidateRange(int? value, int min, int max, string label)
        {
            if (!value.HasValue)
            {
                return null;
            }
            if (value.Value < min || value.Value > max)
            {
                throw new InvalidOperationException($"{label} must be between {min} and {max}");
            }
            return value;
        }
    }
}
