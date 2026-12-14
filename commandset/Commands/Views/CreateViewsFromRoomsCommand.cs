using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using ElementIdExtensions = RevitMCPCommandSet.Utils.ElementIdExtensions;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Commands.Views
{
    public class CreateViewsFromRoomsCommand : ExternalEventCommandBase
    {
        private CreateViewsFromRoomsEventHandler _handler => (CreateViewsFromRoomsEventHandler)base.Handler;

        public override string CommandName => "create_views_from_rooms";

        public CreateViewsFromRoomsCommand(UIApplication uiApp)
            : base(new CreateViewsFromRoomsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                JArray roomIds = parameters["roomIds"] as JArray;
                _handler.SetParameters(
                    roomIds?.Select(t => t.Value<int>()).Where(id => id > 0).ToList(),
                    parameters.Value<bool?>("allRooms") ?? false,
                    parameters.Value<string>("viewType") ?? "callout",
                    parameters.Value<double?>("offsetMm") ?? 500,
                    parameters.Value<int?>("scale") ?? 50,
                    parameters.Value<string>("detailLevel") ?? "Medium",
                    parameters.Value<string>("viewTemplateName"),
                    parameters.Value<string>("namingPattern") ?? "{RoomNumber} - {RoomName}",
                    Math.Max(1, Math.Min(parameters.Value<int?>("maxRooms") ?? 200, 1000)));

                if (!RaiseAndWaitForCompletion(300000))
                {
                    throw new TimeoutException("create_views_from_rooms timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to create views from rooms: {ex.Message}", ex);
            }
        }
    }

    public class CreateViewsFromRoomsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private static readonly char[] InvalidNameChars = { '\\', '/', ':', '*', '?', '"', '<', '>', '|', '{', '}', '[', ']', ';' };

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private List<int> _roomIds = new List<int>();
        private bool _allRooms;
        private string _viewType = "callout";
        private double _offsetMm = 500;
        private int _scale = 50;
        private string _detailLevel = "Medium";
        private string _templateName;
        private string _namingPattern = "{RoomNumber} - {RoomName}";
        private int _maxRooms = 200;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(
            List<int> roomIds,
            bool allRooms,
            string viewType,
            double offsetMm,
            int scale,
            string detailLevel,
            string templateName,
            string namingPattern,
            int maxRooms)
        {
            _roomIds = roomIds ?? new List<int>();
            _allRooms = allRooms;
            _viewType = (viewType ?? "callout").Trim().ToLowerInvariant();
            _offsetMm = offsetMm;
            _scale = scale;
            _detailLevel = detailLevel ?? "Medium";
            _templateName = templateName;
            _namingPattern = string.IsNullOrWhiteSpace(namingPattern) ? "{RoomNumber} - {RoomName}" : namingPattern;
            _maxRooms = maxRooms;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "create_views_from_rooms";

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

            if (_viewType != "callout" && _viewType != "section" && _viewType != "elevation")
            {
                throw new InvalidOperationException("viewType must be callout, section or elevation");
            }

            List<Room> rooms = ResolveRooms(doc, out bool roomsTruncated);
            if (rooms.Count == 0)
            {
                throw new InvalidOperationException("No placed rooms found");
            }

            View template = null;
            if (!string.IsNullOrWhiteSpace(_templateName))
            {
                template = new FilteredElementCollector(doc)
                    .OfClass(typeof(View))
                    .Cast<View>()
                    .FirstOrDefault(v => v.IsTemplate
                        && string.Equals(v.Name, _templateName.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            double offsetFt = _offsetMm / 304.8;
            var views = new List<Dictionary<string, object>>();
            var warnings = new List<string>();
            int created = 0;

            foreach (Room room in rooms)
            {
                BoundingBoxXYZ bb = room.get_BoundingBox(null);
                if (bb == null)
                {
                    views.Add(ErrorEntry(room, "room has no bounding box"));
                    continue;
                }

                Level level = room.Level;
                string desiredName = BuildName(room);

                using (Transaction transaction = new Transaction(doc, $"Create views for room {room.Number}"))
                {
                    transaction.Start();
                    try
                    {
                        List<View> roomViews = new List<View>();
                        var roomWarnings = new List<string>();

                        switch (_viewType)
                        {
                            case "callout":
                                roomViews.Add(CreateCallout(doc, room, bb, level, offsetFt, roomWarnings));
                                break;
                            case "section":
                                roomViews.Add(CreateSection(doc, room, bb, offsetFt));
                                break;
                            case "elevation":
                                roomViews.AddRange(CreateElevations(doc, room, bb, level, offsetFt, roomWarnings));
                                break;
                        }

                        List<View> createdViews = roomViews.Where(v => v != null).ToList();
                        foreach (View view in createdViews)
                        {
                            string viewName = roomViews.Count > 1
                                ? desiredName + " - " + DirectionLabel(view)
                                : desiredName;
                            ApplyViewSettings(doc, view, template, viewName, roomWarnings);
                        }

                        warnings.AddRange(roomWarnings);

                        if (createdViews.Count > 0)
                        {
                            transaction.Commit();
                            foreach (View view in createdViews)
                            {
                                views.Add(ViewEntry(room, view));
                                created++;
                            }
                        }
                        else
                        {
                            transaction.RollBack();
                            views.Add(ErrorEntry(room, "no view could be created"));
                        }
                    }
                    catch (Exception ex)
                    {
                        if (transaction.GetStatus() == TransactionStatus.Started)
                        {
                            transaction.RollBack();
                        }
                        views.Add(ErrorEntry(room, ex.Message));
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", created > 0 },
                { "viewType", _viewType },
                { "roomCount", rooms.Count },
                { "roomsTruncated", roomsTruncated },
                { "created", created },
                { "views", views },
                { "warnings", warnings },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private List<Room> ResolveRooms(Document doc, out bool truncated)
        {
            var rooms = new List<Room>();
            truncated = false;

            if (_allRooms || _roomIds.Count == 0)
            {
                foreach (Room room in new FilteredElementCollector(doc)
                    .OfCategory(BuiltInCategory.OST_Rooms)
                    .WhereElementIsNotElementType()
                    .Cast<Room>()
                    .Where(r => r.Area > 0)
                    .OrderBy(r => r.Number))
                {
                    if (rooms.Count >= _maxRooms)
                    {
                        truncated = true;
                        break;
                    }
                    rooms.Add(room);
                }
                return rooms;
            }

            foreach (int id in _roomIds)
            {
                if (rooms.Count >= _maxRooms)
                {
                    truncated = true;
                    break;
                }

                Room room = doc.GetElement(ElementIdExtensions.FromValue(id)) as Room;
                if (room != null && room.Area > 0)
                {
                    rooms.Add(room);
                }
            }

            return rooms;
        }

        private View CreateCallout(
            Document doc,
            Room room,
            BoundingBoxXYZ bb,
            Level level,
            double offsetFt,
            List<string> warnings)
        {
            if (level == null)
            {
                throw new InvalidOperationException("Room has no level");
            }

            ViewPlan parentPlan = FindParentPlan(doc, level);
            if (parentPlan != null)
            {
                ViewFamilyType calloutType = FindViewFamilyType(doc, ViewFamily.Detail)
                    ?? FindViewFamilyType(doc, ViewFamily.Section);

                if (calloutType != null)
                {
                    try
                    {
                        XYZ min = new XYZ(bb.Min.X - offsetFt, bb.Min.Y - offsetFt, 0);
                        XYZ max = new XYZ(bb.Max.X + offsetFt, bb.Max.Y + offsetFt, 0);
                        View callout = ViewSection.CreateCallout(doc, parentPlan.Id, calloutType.Id, min, max);
                        if (callout != null)
                        {
                            return callout;
                        }
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"callout for room {room.Number} fell back to plan view: {ex.Message}");
                    }
                }
            }

            ViewFamilyType planType = FindViewFamilyType(doc, ViewFamily.FloorPlan);
            if (planType == null)
            {
                throw new InvalidOperationException("No floor plan view family type found");
            }

            ViewPlan plan = ViewPlan.Create(doc, planType.Id, level.Id);
            SetCropToRoom(plan, bb, offsetFt);
            plan.CropBoxActive = true;
            warnings.Add($"room {room.Number}: created cropped plan view instead of callout");
            return plan;
        }

        private View CreateSection(Document doc, Room room, BoundingBoxXYZ bb, double offsetFt)
        {
            ViewFamilyType sectionType = FindViewFamilyType(doc, ViewFamily.Section);
            if (sectionType == null)
            {
                throw new InvalidOperationException("No section view family type found");
            }

            double width = bb.Max.X - bb.Min.X;
            double depth = bb.Max.Y - bb.Min.Y;
            double height = bb.Max.Z - bb.Min.Z;
            double centerX = (bb.Min.X + bb.Max.X) / 2;
            double centerY = (bb.Min.Y + bb.Max.Y) / 2;
            double centerZ = (bb.Min.Z + bb.Max.Z) / 2;

            XYZ direction;
            XYZ origin;
            double halfWidth;
            double halfHeight;
            double length;
            XYZ up = XYZ.BasisZ;

            if (width >= depth)
            {
                direction = -XYZ.BasisY;
                origin = new XYZ(centerX, bb.Min.Y - offsetFt, centerZ);
                halfWidth = width / 2 + offsetFt;
                halfHeight = height / 2 + offsetFt;
                length = depth + 2 * offsetFt;
            }
            else
            {
                direction = XYZ.BasisX;
                origin = new XYZ(bb.Min.X - offsetFt, centerY, centerZ);
                halfWidth = depth / 2 + offsetFt;
                halfHeight = height / 2 + offsetFt;
                length = width + 2 * offsetFt;
            }

            XYZ right = up.CrossProduct(direction).Normalize();
            if (right.IsZeroLength())
            {
                right = XYZ.BasisX;
            }
            XYZ sectionUp = direction.CrossProduct(right).Normalize();

            Transform transform = Transform.Identity;
            transform.Origin = origin;
            transform.BasisX = right;
            transform.BasisY = sectionUp;
            transform.BasisZ = direction;

            var box = new BoundingBoxXYZ
            {
                Transform = transform,
                Min = new XYZ(-halfWidth, -halfHeight, 0),
                Max = new XYZ(halfWidth, halfHeight, length),
            };

            ViewSection section = ViewSection.CreateSection(doc, sectionType.Id, box);
            section.CropBoxActive = true;
            return section;
        }

        private List<View> CreateElevations(
            Document doc,
            Room room,
            BoundingBoxXYZ bb,
            Level level,
            double offsetFt,
            List<string> warnings)
        {
            if (level == null)
            {
                throw new InvalidOperationException("Room has no level");
            }

            ViewFamilyType elevationType = FindViewFamilyType(doc, ViewFamily.Elevation);
            if (elevationType == null)
            {
                throw new InvalidOperationException("No elevation view family type found");
            }

            ViewPlan parentPlan = FindParentPlan(doc, level);
            if (parentPlan == null)
            {
                ViewFamilyType planType = FindViewFamilyType(doc, ViewFamily.FloorPlan);
                if (planType == null)
                {
                    throw new InvalidOperationException("No floor plan view family type for elevation marker");
                }

                parentPlan = ViewPlan.Create(doc, planType.Id, level.Id);
                warnings.Add($"room {room.Number}: created host plan view for elevations");
            }

            XYZ center = new XYZ(
                (bb.Min.X + bb.Max.X) / 2,
                (bb.Min.Y + bb.Max.Y) / 2,
                bb.Min.Z);

            ElevationMarker marker = ElevationMarker.CreateElevationMarker(
                doc,
                elevationType.Id,
                center,
                _scale > 0 ? _scale : 50);

            var views = new List<View>();
            for (int index = 0; index < 4; index++)
            {
                try
                {
                    ViewSection elevation = marker.CreateElevation(doc, parentPlan.Id, index);
                    if (elevation == null)
                    {
                        continue;
                    }

                    SetCropToRoom(elevation, bb, offsetFt);
                    elevation.CropBoxActive = true;
                    views.Add(elevation);
                }
                catch (Exception ex)
                {
                    warnings.Add($"room {room.Number}, elevation {index}: {ex.Message}");
                }
            }

            return views;
        }

        private void ApplyViewSettings(Document doc, View view, View template, string desiredName, List<string> warnings)
        {
            if (template != null && !view.ViewTemplateId.Equals(template.Id))
            {
                try
                {
                    view.ViewTemplateId = template.Id;
                }
                catch (Exception ex)
                {
                    warnings.Add($"template not applied to '{view.Name}': {ex.Message}");
                }
            }

            if (_scale > 0)
            {
                try
                {
                    view.Scale = _scale;
                }
                catch (Exception ex)
                {
                    warnings.Add($"scale not applied to '{view.Name}': {ex.Message}");
                }
            }

            switch (_detailLevel.Trim().ToLowerInvariant())
            {
                case "coarse":
                    TrySetDetail(view, ViewDetailLevel.Coarse, warnings);
                    break;
                case "fine":
                    TrySetDetail(view, ViewDetailLevel.Fine, warnings);
                    break;
                case "medium":
                    TrySetDetail(view, ViewDetailLevel.Medium, warnings);
                    break;
            }

            SetViewName(view, desiredName, warnings);
        }

        private static void TrySetDetail(View view, ViewDetailLevel level, List<string> warnings)
        {
            try
            {
                view.DetailLevel = level;
            }
            catch (Exception ex)
            {
                warnings.Add($"detail level not applied to '{view.Name}': {ex.Message}");
            }
        }

        private static void SetViewName(View view, string desiredName, List<string> warnings)
        {
            string name = SanitizeName(desiredName);
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            try
            {
                view.Name = name;
                return;
            }
            catch
            {
            }

            for (int i = 2; i <= 99; i++)
            {
                try
                {
                    view.Name = $"{name} ({i})";
                    return;
                }
                catch
                {
                }
            }

            warnings.Add($"could not set name '{name}' for view {view.Id.GetValue()}");
        }

        private string BuildName(Room room)
        {
            string roomName = room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? room.Name ?? "";
            return _namingPattern
                .Replace("{RoomNumber}", room.Number ?? "")
                .Replace("{RoomName}", roomName)
                .Replace("{Level}", room.Level?.Name ?? "");
        }

        private static string SanitizeName(string name)
        {
            string result = new string((name ?? "").Select(c => InvalidNameChars.Contains(c) ? '_' : c).ToArray());
            return result.Trim();
        }

        private static string DirectionLabel(View view)
        {
            try
            {
                XYZ direction = view.ViewDirection;
                if (Math.Abs(direction.X) >= Math.Abs(direction.Y))
                {
                    return direction.X >= 0 ? "East" : "West";
                }
                return direction.Y >= 0 ? "North" : "South";
            }
            catch
            {
                return "Elevation";
            }
        }

        private static ViewPlan FindParentPlan(Document doc, Level level)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .FirstOrDefault(v => !v.IsTemplate
                    && v.ViewType == ViewType.FloorPlan
                    && v.GenLevel != null
                    && v.GenLevel.Id.Equals(level.Id));
        }

        private static ViewFamilyType FindViewFamilyType(Document doc, ViewFamily family)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(ViewFamilyType))
                .Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == family);
        }

        private static void SetCropToRoom(View view, BoundingBoxXYZ roomBox, double offsetFt)
        {
            BoundingBoxXYZ crop = view.CropBox;
            if (crop == null)
            {
                crop = new BoundingBoxXYZ
                {
                    Transform = Transform.Identity,
                    Min = new XYZ(roomBox.Min.X - offsetFt, roomBox.Min.Y - offsetFt, roomBox.Min.Z - offsetFt),
                    Max = new XYZ(roomBox.Max.X + offsetFt, roomBox.Max.Y + offsetFt, roomBox.Max.Z + offsetFt),
                };
                view.CropBox = crop;
                return;
            }

            Transform toCrop = (crop.Transform ?? Transform.Identity).Inverse;
            XYZ min = new XYZ(double.MaxValue, double.MaxValue, double.MaxValue);
            XYZ max = new XYZ(double.MinValue, double.MinValue, double.MinValue);

            foreach (XYZ corner in GetCorners(roomBox))
            {
                XYZ point = toCrop.OfPoint(corner);
                min = new XYZ(Math.Min(min.X, point.X), Math.Min(min.Y, point.Y), Math.Min(min.Z, point.Z));
                max = new XYZ(Math.Max(max.X, point.X), Math.Max(max.Y, point.Y), Math.Max(max.Z, point.Z));
            }

            crop.Min = new XYZ(min.X - offsetFt, min.Y - offsetFt, crop.Min.Z);
            crop.Max = new XYZ(max.X + offsetFt, max.Y + offsetFt, crop.Max.Z);
            view.CropBox = crop;
        }

        private static IEnumerable<XYZ> GetCorners(BoundingBoxXYZ box)
        {
            Transform transform = box.Transform ?? Transform.Identity;
            for (int i = 0; i < 8; i++)
            {
                yield return transform.OfPoint(new XYZ(
                    (i & 1) == 0 ? box.Min.X : box.Max.X,
                    (i & 2) == 0 ? box.Min.Y : box.Max.Y,
                    (i & 4) == 0 ? box.Min.Z : box.Max.Z));
            }
        }

        private static Dictionary<string, object> ViewEntry(Room room, View view)
        {
            return new Dictionary<string, object>
            {
                { "roomId", room.Id.GetValue() },
                { "roomNumber", room.Number ?? "" },
                { "roomName", room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? "" },
                { "viewId", view.Id.GetValue() },
                { "viewName", view.Name ?? "" },
                { "viewType", view.ViewType.ToString() },
            };
        }

        private static Dictionary<string, object> ErrorEntry(Room room, string message)
        {
            return new Dictionary<string, object>
            {
                { "roomId", room.Id.GetValue() },
                { "roomNumber", room.Number ?? "" },
                { "roomName", room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() ?? "" },
                { "error", message ?? "" },
            };
        }
    }
}
