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
    public class CreateViewCommand : ExternalEventCommandBase
    {
        private CreateViewEventHandler _handler => (CreateViewEventHandler)base.Handler;

        public override string CommandName => "create_view";

        public CreateViewCommand(UIApplication uiApp)
            : base(new CreateViewEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(parameters);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("create_view timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to create view: {ex.Message}", ex);
            }
        }
    }

    public class CreateViewEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);
        private JObject _parameters;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(JObject parameters)
        {
            _parameters = parameters;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "create_view";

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

            string viewType = (_parameters.Value<string>("viewType") ?? "floorplan").Trim().ToLowerInvariant();
            string name = _parameters.Value<string>("name");
            var warnings = new List<string>();

            using (Transaction transaction = new Transaction(doc, $"Create {viewType} view"))
            {
                transaction.Start();
                try
                {
                    View view;
                    string resultType;

                    switch (viewType)
                    {
                        case "floorplan":
                        case "plan":
                            view = CreatePlanView(doc, ViewFamily.FloorPlan, warnings);
                            resultType = "FloorPlan";
                            break;
                        case "ceilingplan":
                        case "ceiling":
                            view = CreatePlanView(doc, ViewFamily.CeilingPlan, warnings);
                            resultType = "CeilingPlan";
                            break;
                        case "3d":
                        case "threed":
                            view = Create3DView(doc, warnings);
                            resultType = "3D";
                            break;
                        case "section":
                            view = CreateSectionView(doc, warnings);
                            resultType = "Section";
                            break;
                        case "elevation":
                            view = CreateElevationView(doc, warnings);
                            resultType = "Elevation";
                            break;
                        default:
                            throw new ArgumentException($"Unsupported view type '{viewType}'. Use floorplan, ceilingplan, 3d, section or elevation.");
                    }

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        TrySetName(view, name.Trim(), warnings);
                    }

                    int? scale = _parameters.Value<int?>("scale");
                    if (scale.HasValue && scale.Value > 0)
                    {
                        TrySet(() => view.Scale = scale.Value, warnings, "scale");
                    }

                    string detailLevel = _parameters.Value<string>("detailLevel");
                    if (!string.IsNullOrWhiteSpace(detailLevel))
                    {
                        ApplyDetailLevel(view, detailLevel, warnings);
                    }

                    transaction.Commit();

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "viewId", view.Id.GetValue() },
                        { "name", view.Name },
                        { "viewType", resultType },
                        { "scale", view.Scale },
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

        private View CreatePlanView(Document doc, ViewFamily family, List<string> warnings)
        {
            ViewFamilyType familyType = FindViewFamilyType(doc, family)
                ?? throw new InvalidOperationException($"No {family} view family type found");
            Level level = ResolveLevel(doc);

            ViewPlan view = ViewPlan.Create(doc, familyType.Id, level.Id);
            return view;
        }

        private View Create3DView(Document doc, List<string> warnings)
        {
            ViewFamilyType familyType = FindViewFamilyType(doc, ViewFamily.ThreeDimensional)
                ?? throw new InvalidOperationException("No 3D view family type found");
            return View3D.CreateIsometric(doc, familyType.Id);
        }

        private View CreateSectionView(Document doc, List<string> warnings)
        {
            ViewFamilyType familyType = FindViewFamilyType(doc, ViewFamily.Section)
                ?? throw new InvalidOperationException("No Section view family type found");

            XYZ direction = ReadVector("direction", new XYZ(0, 1, 0)).Normalize();
            XYZ up = XYZ.BasisZ;
            XYZ right = up.CrossProduct(direction).Normalize();
            if (right.IsZeroLength())
            {
                right = XYZ.BasisX;
            }
            up = direction.CrossProduct(right).Normalize();

            Transform transform = Transform.Identity;
            transform.Origin = new XYZ(
                ReadDouble("xMm", 0) / 304.8,
                ReadDouble("yMm", 0) / 304.8,
                ReadDouble("zMm", 0) / 304.8);
            transform.BasisX = right;
            transform.BasisY = up;
            transform.BasisZ = direction;

            double width = ReadDouble("widthMm", 10000) / 304.8;
            double height = ReadDouble("heightMm", 5000) / 304.8;
            double depth = ReadDouble("depthMm", 20000) / 304.8;

            var box = new BoundingBoxXYZ
            {
                Transform = transform,
                Min = new XYZ(-width / 2, -height / 2, 0),
                Max = new XYZ(width / 2, height / 2, depth),
            };

            return ViewSection.CreateSection(doc, familyType.Id, box);
        }

        private View CreateElevationView(Document doc, List<string> warnings)
        {
            ViewFamilyType familyType = FindViewFamilyType(doc, ViewFamily.Elevation)
                ?? throw new InvalidOperationException("No Elevation view family type found");

            View activeView = doc.ActiveView;
            if (!(activeView is ViewPlan))
            {
                throw new InvalidOperationException("Elevation views must be created from an active plan view");
            }

            XYZ location = new XYZ(
                ReadDouble("xMm", 0) / 304.8,
                ReadDouble("yMm", 0) / 304.8,
                ReadDouble("zMm", 0) / 304.8);

            int scale = Math.Max(1, _parameters.Value<int?>("scale") ?? 100);
            int index = Math.Max(0, Math.Min(3, _parameters.Value<int?>("index") ?? 0));

            ElevationMarker marker = ElevationMarker.CreateElevationMarker(doc, familyType.Id, location, scale);
            ViewSection view = marker.CreateElevation(doc, activeView.Id, index);
            if (view == null)
            {
                warnings.Add("elevation marker created but view creation returned null");
                throw new InvalidOperationException("Failed to create elevation view");
            }

            return view;
        }

        private ViewFamilyType FindViewFamilyType(Document doc, ViewFamily family)
        {
            List<ViewFamilyType> types = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .Where(t => t.ViewFamily == family)
                .ToList();

            int? familyTypeId = _parameters.Value<int?>("viewFamilyTypeId");
            if (familyTypeId.HasValue && familyTypeId.Value > 0)
            {
                ViewFamilyType byId = types.FirstOrDefault(t => t.Id.GetValue() == familyTypeId.Value);
                if (byId != null)
                {
                    return byId;
                }
            }

            string typeName = _parameters.Value<string>("viewFamilyTypeName");
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                ViewFamilyType byName = types.FirstOrDefault(t =>
                    string.Equals(t.Name, typeName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (byName != null)
                {
                    return byName;
                }
            }

            return types.FirstOrDefault();
        }

        private Level ResolveLevel(Document doc)
        {
            List<Level> levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            if (levels.Count == 0)
            {
                throw new InvalidOperationException("Project has no levels");
            }

            int? levelId = _parameters.Value<int?>("levelId");
            if (levelId.HasValue && levelId.Value > 0)
            {
                Level byId = levels.FirstOrDefault(l => l.Id.GetValue() == levelId.Value);
                if (byId != null)
                {
                    return byId;
                }
                throw new InvalidOperationException($"Level {levelId.Value} not found");
            }

            string levelName = _parameters.Value<string>("levelName");
            if (!string.IsNullOrWhiteSpace(levelName))
            {
                Level byName = levels.FirstOrDefault(l =>
                    string.Equals(l.Name, levelName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (byName != null)
                {
                    return byName;
                }
                throw new InvalidOperationException($"Level '{levelName}' not found");
            }

            double? elevationMm = _parameters.Value<double?>("levelElevation");
            if (elevationMm.HasValue)
            {
                double elevationFt = elevationMm.Value / 304.8;
                Level nearest = levels.OrderBy(l => Math.Abs(l.Elevation - elevationFt)).First();
                if (Math.Abs(nearest.Elevation - elevationFt) <= 0.01)
                {
                    return nearest;
                }
                throw new InvalidOperationException($"No level at elevation {elevationMm.Value} mm");
            }

            return levels[0];
        }

        private XYZ ReadVector(string property, XYZ fallback)
        {
            JToken token = _parameters[property];
            if (token == null || token.Type != JTokenType.Object)
            {
                return fallback;
            }

            var vector = new XYZ(
                token.Value<double?>("x") ?? fallback.X,
                token.Value<double?>("y") ?? fallback.Y,
                token.Value<double?>("z") ?? fallback.Z);

            return vector.IsZeroLength() ? fallback : vector;
        }

        private double ReadDouble(string property, double fallback)
        {
            return _parameters.Value<double?>(property) ?? fallback;
        }

        private static void ApplyDetailLevel(View view, string detailLevel, List<string> warnings)
        {
            switch (detailLevel.Trim().ToLowerInvariant())
            {
                case "coarse":
                    TrySet(() => view.DetailLevel = ViewDetailLevel.Coarse, warnings, "detailLevel");
                    break;
                case "medium":
                    TrySet(() => view.DetailLevel = ViewDetailLevel.Medium, warnings, "detailLevel");
                    break;
                case "fine":
                    TrySet(() => view.DetailLevel = ViewDetailLevel.Fine, warnings, "detailLevel");
                    break;
                default:
                    warnings.Add($"unknown detailLevel '{detailLevel}'");
                    break;
            }
        }

        private static void TrySetName(View view, string name, List<string> warnings)
        {
            try
            {
                view.Name = name;
            }
            catch
            {
                for (int i = 2; i <= 99; i++)
                {
                    try
                    {
                        view.Name = $"{name} ({i})";
                        warnings.Add($"name '{name}' was taken, used '{view.Name}'");
                        return;
                    }
                    catch
                    {
                    }
                }
                warnings.Add($"could not set view name '{name}'");
            }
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
