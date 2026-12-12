using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Services.Architecture
{
    /// <summary>
    /// One call per floor: levels, walls, openings, floors and rooms inside a
    /// single transaction group (one undo step), with a dry run mode.
    /// </summary>
    public class DrawLevelEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private const double MmPerFoot = 304.8;

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);
        private readonly List<string> _warnings = new List<string>();

        private JObject _parameters;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(JObject parameters)
        {
            _parameters = parameters;
            _warnings.Clear();
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName()
        {
            return "draw_level";
        }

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

            bool dryRun = _parameters.Value<bool?>("dryRun") ?? false;
            string levelName = _parameters.Value<string>("levelName") ?? _parameters.Value<string>("level");
            if (string.IsNullOrWhiteSpace(levelName))
            {
                throw new ArgumentException("levelName is required");
            }

            JArray levelsJson = _parameters["levels"] as JArray;
            JArray wallsJson = _parameters["walls"] as JArray;
            JArray openingsJson = _parameters["openings"] as JArray;
            JArray floorsJson = _parameters["floors"] as JArray;
            JArray roomsJson = _parameters["rooms"] as JArray;

            if (Empty(wallsJson) && Empty(openingsJson) && Empty(floorsJson) && Empty(roomsJson) && Empty(levelsJson))
            {
                throw new ArgumentException("nothing to draw: pass walls, openings, floors, rooms or levels");
            }

            if (dryRun)
            {
                return DryRun(doc, levelName, levelsJson, wallsJson, openingsJson, floorsJson, roomsJson, stopwatch);
            }

            CheckDuplicateRefs(wallsJson, openingsJson, floorsJson, roomsJson);


            var summary = new Dictionary<string, object>();
            var failures = new List<Dictionary<string, object>>();

            TransactionUtils.ExecuteInTransactionGroup(doc, "draw_level", () =>
            {
                Level level = EnsureLevel(doc, levelName, levelsJson);

                if (!Empty(wallsJson))
                {
                    var wallHandler = new CreateWallsBatchEventHandler();
                    wallHandler.SetParameters(_parameters);
                    wallHandler.Execute(app);

                    if (wallHandler.Result is Dictionary<string, object> wallResult)
                    {
                        summary["walls"] = wallResult.TryGetValue("created", out object created) ? created : 0;
                        summary["wallsSkipped"] = wallResult.TryGetValue("skipped", out object skipped) ? skipped : 0;
                        MergeFailures(failures, wallResult, "walls");
                        MergeWarnings(wallResult);

                        if (wallResult.TryGetValue("ids", out object idsValue) && idsValue is List<long> wallIds && !Empty(openingsJson))
                        {
                            var openingParams = (JObject)_parameters.DeepClone();
                            openingParams["wallIds"] = new JArray(wallIds);
                            openingParams["dryRun"] = false;

                            var openingHandler = new PlaceOpeningsBatchEventHandler();
                            openingHandler.SetParameters(openingParams);
                            openingHandler.Execute(app);

                            if (openingHandler.Result is Dictionary<string, object> openingResult)
                            {
                                summary["openings"] = openingResult.TryGetValue("created", out object createdOpenings) ? createdOpenings : 0;
                                summary["openingsSkipped"] = openingResult.TryGetValue("skipped", out object skippedOpenings) ? skippedOpenings : 0;
                                MergeFailures(failures, openingResult, "openings");
                                MergeWarnings(openingResult);
                            }
                        }
                        else if (!Empty(openingsJson))
                        {
                            failures.Add(Failure("openings", -1, "walls were not created, openings skipped"));
                        }
                    }
                    else
                    {
                        failures.Add(Failure("walls", -1, "wall handler returned no result"));
                    }
                }
                else if (!Empty(openingsJson))
                {
                    failures.Add(Failure("openings", -1, "openings require walls in the same call"));
                }

                if (!Empty(floorsJson))
                {
                    CreateFloors(doc, level, floorsJson, failures, summary);
                }

                if (!Empty(roomsJson))
                {
                    CreateRooms(doc, level, roomsJson, failures, summary);
                }
            });

            return new Dictionary<string, object>
            {
                { "ok", failures.Count == 0 },
                { "walls", summary.TryGetValue("walls", out object w) ? w : 0 },
                { "openings", summary.TryGetValue("openings", out object o) ? o : 0 },
                { "floors", summary.TryGetValue("floors", out object f) ? f : 0 },
                { "rooms", summary.TryGetValue("rooms", out object r) ? r : 0 },
                { "skipped", TotalSkipped(summary) },
                { "fail", failures },
                { "warn", _warnings },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private Level EnsureLevel(Document doc, string levelName, JArray levelsJson)
        {
            List<Level> levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            Level level = levels.FirstOrDefault(
                l => string.Equals(l.Name, levelName, StringComparison.OrdinalIgnoreCase));
            if (level != null)
            {
                return level;
            }

            JObject declared = levelsJson?
                .OfType<JObject>()
                .FirstOrDefault(l => string.Equals(l.Value<string>("name"), levelName, StringComparison.OrdinalIgnoreCase));

            if (declared == null)
            {
                string available = string.Join(", ", levels.Select(l => l.Name));
                throw new ArgumentException($"level not found: {levelName}. Available: {available}");
            }

            double elevationMm = declared.Value<double?>("elevation") ?? 0;
            Level created;

            using (var transaction = new Transaction(doc, "draw_level: level"))
            {
                var warningCollector = new BatchWarningCollector();
                BatchFailure.Attach(transaction, warningCollector);
                transaction.Start();
                created = Level.Create(doc, elevationMm / MmPerFoot);
                created.Name = levelName;
                transaction.Commit();
                _warnings.AddRange(warningCollector.Warnings);
            }

            return created;
        }

        private object DryRun(
            Document doc,
            string levelName,
            JArray levelsJson,
            JArray wallsJson,
            JArray openingsJson,
            JArray floorsJson,
            JArray roomsJson,
            Stopwatch stopwatch)
        {
            var failures = new List<Dictionary<string, object>>();
            var seenRefs = new HashSet<string>(StringComparer.Ordinal);

            try
            {
                CheckDuplicateRefs(wallsJson, openingsJson, floorsJson, roomsJson);
            }
            catch (Exception ex)
            {
                failures.Add(Failure("refs", -1, ex.Message));
            }

            List<Level> levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .ToList();

            Level level = levels.FirstOrDefault(
                l => string.Equals(l.Name, levelName, StringComparison.OrdinalIgnoreCase));

            bool declared = levelsJson?
                .OfType<JObject>()
                .Any(l => string.Equals(l.Value<string>("name"), levelName, StringComparison.OrdinalIgnoreCase)) ?? false;

            if (level == null && !declared)
            {
                failures.Add(Failure("levels", -1, $"level not found: {levelName}"));
            }

            int wallsOk = 0;
            if (wallsJson != null)
            {
                for (int i = 0; i < wallsJson.Count; i++)
                {
                    if (ValidateWallItem(doc, wallsJson[i] as JObject, seenRefs, failures, i))
                    {
                        wallsOk += 1;
                    }
                }
            }

            int openingsOk = 0;
            if (openingsJson != null)
            {
                for (int i = 0; i < openingsJson.Count; i++)
                {
                    if (ValidateOpeningItem(doc, openingsJson[i] as JObject, wallsJson, seenRefs, failures, i))
                    {
                        openingsOk += 1;
                    }
                }
            }

            int floorsOk = 0;
            if (floorsJson != null)
            {
                for (int i = 0; i < floorsJson.Count; i++)
                {
                    if (ValidateFloorItem(doc, floorsJson[i] as JObject, seenRefs, failures, i))
                    {
                        floorsOk += 1;
                    }
                }
            }

            int roomsOk = 0;
            if (roomsJson != null)
            {
                for (int i = 0; i < roomsJson.Count; i++)
                {
                    if (ValidateRoomItem(doc, level, roomsJson[i] as JObject, wallsJson, seenRefs, failures, i))
                    {
                        roomsOk += 1;
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "ok", failures.Count == 0 },
                { "dryRun", true },
                { "walls", wallsOk },
                { "openings", openingsOk },
                { "floors", floorsOk },
                { "rooms", roomsOk },
                { "fail", failures },
                { "warn", _warnings },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private bool ValidateWallItem(
            Document doc,
            JObject item,
            HashSet<string> seenRefs,
            List<Dictionary<string, object>> failures,
            int index)
        {
            try
            {
                if (item == null)
                {
                    throw new ArgumentException("wall entry must be an object");
                }

                RegisterRef(item, seenRefs);

                double[] points = ReadPoints(item);
                double height = item.Value<double?>("h") ?? _parameters.Value<double?>("height") ?? 3000;
                double thickness = item.Value<double?>("t") ?? _parameters.Value<double?>("thickness") ?? 200;
                string typeName = item.Value<string>("wallTypeName")
                    ?? item.Value<string>("type")
                    ?? _parameters.Value<string>("wallTypeName")
                    ?? _parameters.Value<string>("type");

                if (height <= 0)
                {
                    throw new ArgumentException("height must be positive");
                }

                double length = Math.Sqrt(
                    Math.Pow(points[2] - points[0], 2) + Math.Pow(points[3] - points[1], 2));
                if (length < 1)
                {
                    throw new ArgumentException("wall length is less than 1 mm");
                }

                if (!string.IsNullOrWhiteSpace(typeName))
                {
                    bool exists = new FilteredElementCollector(doc)
                        .OfClass(typeof(WallType))
                        .Cast<WallType>()
                        .Any(t => string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase));
                    if (!exists)
                    {
                        throw new ArgumentException($"wall type not found: {typeName}");
                    }
                }
                else if (!new FilteredElementCollector(doc)
                    .OfClass(typeof(WallType))
                    .Cast<WallType>()
                    .Any(t => t.Kind == WallKind.Basic && Math.Abs(t.Width * MmPerFoot - thickness) <= 1.0))
                {
                    _warnings.Add($"wall type {Math.Round(thickness)}mm will be created");
                }

                return true;
            }
            catch (Exception ex)
            {
                failures.Add(Failure("walls", index, ex.Message));
                return false;
            }
        }

        private bool ValidateOpeningItem(
            Document doc,
            JObject item,
            JArray wallsJson,
            HashSet<string> seenRefs,
            List<Dictionary<string, object>> failures,
            int index)
        {
            try
            {
                if (item == null)
                {
                    throw new ArgumentException("opening entry must be an object");
                }

                RegisterRef(item, seenRefs);

                string kind = item.Value<string>("k");
                if (kind != "door" && kind != "window")
                {
                    throw new ArgumentException("k must be door or window");
                }

                double width = item.Value<double?>("w") ?? 0;
                double height = item.Value<double?>("h") ?? 0;
                if (width <= 0 || height <= 0)
                {
                    throw new ArgumentException("w and h must be positive");
                }

                if (wallsJson == null || item["wall"] == null)
                {
                    throw new ArgumentException("wall index is required");
                }

                int wallIndex = item["wall"].Value<int>();
                if (wallIndex < 0 || wallIndex >= wallsJson.Count)
                {
                    throw new ArgumentException($"wall index {wallIndex} is outside walls");
                }

                double[] points = ReadPoints(wallsJson[wallIndex] as JObject);
                double length = Math.Sqrt(
                    Math.Pow(points[2] - points[0], 2) + Math.Pow(points[3] - points[1], 2));

                if (width > length)
                {
                    throw new ArgumentException(
                        $"opening width {width:0} mm exceeds wall length {length:0} mm");
                }

                double at = item.Value<double?>("at") ?? width / 2.0;
                double clamped = Math.Min(Math.Max(at, width / 2.0), length - width / 2.0);
                if (Math.Abs(clamped - at) > 0.5)
                {
                    _warnings.Add($"opening {index} will be clamped to {clamped:0} mm");
                }

                BuiltInCategory category = kind == "window" ? BuiltInCategory.OST_Windows : BuiltInCategory.OST_Doors;
                List<FamilySymbol> symbols = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(category)
                    .Cast<FamilySymbol>()
                    .ToList();

                if (symbols.Count == 0)
                {
                    throw new ArgumentException($"no {kind} family symbols in the project");
                }

                string symbolName = item.Value<string>("symbolName") ?? item.Value<string>("symbol");
                if (!string.IsNullOrWhiteSpace(symbolName) && !symbols.Any(s => string.Equals(s.Name, symbolName, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException($"symbol not found: {symbolName}");
                }

                return true;
            }
            catch (Exception ex)
            {
                failures.Add(Failure("openings", index, ex.Message));
                return false;
            }
        }

        private bool ValidateFloorItem(
            Document doc,
            JObject item,
            HashSet<string> seenRefs,
            List<Dictionary<string, object>> failures,
            int index)
        {
            try
            {
                if (item == null)
                {
                    throw new ArgumentException("floor entry must be an object");
                }

                RegisterRef(item, seenRefs);

                List<XYZ> points = ReadBoundary(item);
                double area = PolygonArea(points);
                if (area <= 0)
                {
                    throw new ArgumentException("floor boundary has zero area");
                }

                string typeName = item.Value<string>("typeName");
                List<FloorType> types = new FilteredElementCollector(doc)
                    .OfClass(typeof(FloorType))
                    .Cast<FloorType>()
                    .ToList();

                if (types.Count == 0)
                {
                    throw new ArgumentException("no floor types in the project");
                }

                if (!string.IsNullOrWhiteSpace(typeName) && !types.Any(t => string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException($"floor type not found: {typeName}");
                }

                return true;
            }
            catch (Exception ex)
            {
                failures.Add(Failure("floors", index, ex.Message));
                return false;
            }
        }

        private bool ValidateRoomItem(
            Document doc,
            Level level,
            JObject item,
            JArray wallsJson,
            HashSet<string> seenRefs,
            List<Dictionary<string, object>> failures,
            int index)
        {
            try
            {
                if (item == null)
                {
                    throw new ArgumentException("room entry must be an object");
                }

                RegisterRef(item, seenRefs);

                double[] point = ReadPoint(item);
                XYZ xyz = new XYZ(point[0] / MmPerFoot, point[1] / MmPerFoot, level?.Elevation ?? 0);

                if (!IsInsideWalls(doc, level, xyz, wallsJson))
                {
                    throw new ArgumentException("room point is outside wall contours");
                }

                return true;
            }
            catch (Exception ex)
            {
                failures.Add(Failure("rooms", index, ex.Message));
                return false;
            }
        }

        private void CreateFloors(
            Document doc,
            Level level,
            JArray floorsJson,
            List<Dictionary<string, object>> failures,
            Dictionary<string, object> summary)
        {
            int created = 0;
            int skipped = 0;
            Dictionary<string, long> refs = LoadRefs(doc, BuiltInCategory.OST_Floors);

            using (var transaction = new Transaction(doc, "draw_level: floors"))
            {
                var warningCollector = new BatchWarningCollector();
                BatchFailure.Attach(transaction, warningCollector);
                transaction.Start();

                for (int i = 0; i < floorsJson.Count; i++)
                {
                    JObject item = floorsJson[i] as JObject;
                    string refValue = item?.Value<string>("ref");
                    if (!string.IsNullOrWhiteSpace(refValue) && refs.TryGetValue(refValue.Trim(), out long existingId))
                    {
                        skipped += 1;
                        continue;
                    }

                    SubTransaction subTransaction = new SubTransaction(doc);
                    try
                    {
                        subTransaction.Start();
                        Floor floor = CreateFloor(doc, level, item);
                        subTransaction.Commit();
                        created += 1;
                    }
                    catch (Exception ex)
                    {
                        if (subTransaction.GetStatus() == TransactionStatus.Started)
                        {
                            subTransaction.RollBack();
                        }
                        failures.Add(Failure("floors", i, ex.Message));
                    }
                    finally
                    {
                        subTransaction.Dispose();
                    }
                }

                doc.Regenerate();
                transaction.Commit();
                _warnings.AddRange(warningCollector.Warnings);
            }

            summary["floors"] = created;
            summary["floorsSkipped"] = skipped;
        }

        private void CreateRooms(
            Document doc,
            Level level,
            JArray roomsJson,
            List<Dictionary<string, object>> failures,
            Dictionary<string, object> summary)
        {
            var createdRooms = new List<Tuple<int, Room>>();
            int created = 0;
            int skipped = 0;
            Dictionary<string, long> refs = LoadRefs(doc, BuiltInCategory.OST_Rooms);

            using (var transaction = new Transaction(doc, "draw_level: rooms"))
            {
                var warningCollector = new BatchWarningCollector();
                BatchFailure.Attach(transaction, warningCollector);
                transaction.Start();

                for (int i = 0; i < roomsJson.Count; i++)
                {
                    JObject item = roomsJson[i] as JObject;
                    string refValue = item?.Value<string>("ref");
                    if (!string.IsNullOrWhiteSpace(refValue) && refs.TryGetValue(refValue.Trim(), out long existingId))
                    {
                        skipped += 1;
                        continue;
                    }

                    SubTransaction subTransaction = new SubTransaction(doc);
                    try
                    {
                        subTransaction.Start();
                        Room room = CreateRoom(doc, level, item);
                        subTransaction.Commit();
                        createdRooms.Add(Tuple.Create(i, room));
                        created += 1;
                    }
                    catch (Exception ex)
                    {
                        if (subTransaction.GetStatus() == TransactionStatus.Started)
                        {
                            subTransaction.RollBack();
                        }
                        failures.Add(Failure("rooms", i, ex.Message));
                    }
                    finally
                    {
                        subTransaction.Dispose();
                    }
                }

                doc.Regenerate();

                foreach (Tuple<int, Room> entry in createdRooms)
                {
                    if (entry.Item2.Area <= 0)
                    {
                        failures.Add(Failure("rooms", entry.Item1, $"room {entry.Item2.Number} is not enclosed"));
                        doc.Delete(entry.Item2.Id);
                        created -= 1;
                    }
                }

                transaction.Commit();
                _warnings.AddRange(warningCollector.Warnings);
            }

            summary["rooms"] = created;
            summary["roomsSkipped"] = skipped;
        }

        private Floor CreateFloor(Document doc, Level level, JObject item)
        {
            List<XYZ> points = ReadBoundary(item);
            if (points.Count < 3)
            {
                throw new ArgumentException("floor boundary needs at least 3 points");
            }

            double offsetMm = item.Value<double?>("offset") ?? 0;
            double z = level.Elevation + offsetMm / MmPerFoot;

            CurveLoop loop = new CurveLoop();
            for (int i = 0; i < points.Count; i++)
            {
                XYZ start = new XYZ(points[i].X, points[i].Y, z);
                XYZ end = new XYZ(points[(i + 1) % points.Count].X, points[(i + 1) % points.Count].Y, z);
                if (start.DistanceTo(end) < 0.001)
                {
                    continue;
                }
                loop.Append(Line.CreateBound(start, end));
            }

            FloorType floorType = ResolveFloorType(doc, item.Value<string>("typeName"));
            Floor floor;

#if REVIT2022_OR_GREATER
            floor = Floor.Create(doc, new List<CurveLoop> { loop }, floorType.Id, level.Id);
#else
            floor = doc.Create.NewFloor(loop, floorType, level, false);
#endif

            if (floor == null)
            {
                throw new InvalidOperationException("floor was not created");
            }

            Parameter heightParam = floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM);
            if (heightParam != null && !heightParam.IsReadOnly)
            {
                heightParam.Set(offsetMm / MmPerFoot);
            }

            string refValue = item.Value<string>("ref");
            if (!string.IsNullOrWhiteSpace(refValue))
            {
                ElementRef.Set(floor, refValue.Trim());
            }

            return floor;
        }

        private Room CreateRoom(Document doc, Level level, JObject item)
        {
            double[] point = ReadPoint(item);
            Room room = doc.Create.NewRoom(level, new UV(point[0] / MmPerFoot, point[1] / MmPerFoot));
            if (room == null)
            {
                throw new InvalidOperationException("room was not created");
            }

            string number = item.Value<string>("n") ?? item.Value<string>("number");
            string name = item.Value<string>("name");

            try
            {
                if (!string.IsNullOrWhiteSpace(number))
                {
                    room.Number = number;
                }
                if (!string.IsNullOrWhiteSpace(name))
                {
                    room.Name = name;
                }
            }
            catch
            {
                // Number/name are best effort; the room itself is still valid.
            }

            string refValue = item.Value<string>("ref");
            if (!string.IsNullOrWhiteSpace(refValue))
            {
                ElementRef.Set(room, refValue.Trim());
            }

            return room;
        }

        private static FloorType ResolveFloorType(Document doc, string typeName)
        {
            List<FloorType> types = new FilteredElementCollector(doc)
                .OfClass(typeof(FloorType))
                .Cast<FloorType>()
                .ToList();

            if (!string.IsNullOrWhiteSpace(typeName))
            {
                FloorType named = types.FirstOrDefault(
                    t => string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase));
                if (named == null)
                {
                    throw new ArgumentException($"floor type not found: {typeName}");
                }
                return named;
            }

            FloorType first = types.FirstOrDefault(t => !t.IsFoundationSlab);
            return first ?? types.FirstOrDefault();
        }

        private bool IsInsideWalls(Document doc, Level level, XYZ point, JArray wallsJson)
        {
            int crossings = 0;

            foreach (Wall wall in new FilteredElementCollector(doc)
                .OfClass(typeof(Wall))
                .WhereElementIsNotElementType()
                .Cast<Wall>())
            {
                if (!IsOnLevel(wall, level))
                {
                    continue;
                }

                LocationCurve location = wall.Location as LocationCurve;
                if (location?.Curve is Line line)
                {
                    crossings += RayCrossings(line.GetEndPoint(0), line.GetEndPoint(1), point);
                }
            }

            if (wallsJson != null)
            {
                foreach (JToken token in wallsJson)
                {
                    if (!(token is JObject item))
                    {
                        continue;
                    }

                    double[] points = ReadPoints(item);
                    XYZ start = new XYZ(points[0] / MmPerFoot, points[1] / MmPerFoot, point.Z);
                    XYZ end = new XYZ(points[2] / MmPerFoot, points[3] / MmPerFoot, point.Z);
                    crossings += RayCrossings(start, end, point);
                }
            }

            return crossings % 2 == 1;
        }

        private static bool IsOnLevel(Wall wall, Level level)
        {
            if (level == null)
            {
                return false;
            }

            Parameter constraint = wall.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT);
            if (constraint?.AsElementId() == level.Id)
            {
                return true;
            }

            LocationCurve location = wall.Location as LocationCurve;
            return location != null && Math.Abs(location.Curve.GetEndPoint(0).Z - level.Elevation) < 0.01;
        }

        private static int RayCrossings(XYZ start, XYZ end, XYZ point)
        {
            bool aboveStart = start.Y > point.Y;
            bool aboveEnd = end.Y > point.Y;

            if (aboveStart == aboveEnd)
            {
                return 0;
            }

            double x = start.X + (point.Y - start.Y) * (end.X - start.X) / (end.Y - start.Y);
            return x > point.X ? 1 : 0;
        }

        private static double PolygonArea(List<XYZ> points)
        {
            double sum = 0;
            for (int i = 0; i < points.Count; i++)
            {
                XYZ current = points[i];
                XYZ next = points[(i + 1) % points.Count];
                sum += current.X * next.Y - next.X * current.Y;
            }

            return Math.Abs(sum) / 2.0;
        }

        private static List<XYZ> ReadBoundary(JObject item)
        {
            JArray boundary = item["boundary"] as JArray;
            if (boundary == null || boundary.Count < 3)
            {
                throw new ArgumentException("boundary must contain at least 3 points");
            }

            var points = new List<XYZ>();
            foreach (JToken token in boundary)
            {
                JArray pair = token as JArray;
                if (pair == null || pair.Count < 2)
                {
                    throw new ArgumentException("boundary point must be [x,y]");
                }

                points.Add(new XYZ(
                    pair[0].Value<double>() / MmPerFoot,
                    pair[1].Value<double>() / MmPerFoot,
                    0));
            }

            return points;
        }

        private static double[] ReadPoint(JObject item)
        {
            JArray point = item["at"] as JArray;
            if (point == null || point.Count < 2)
            {
                throw new ArgumentException("at must be [x,y] in mm");
            }

            return new[] { point[0].Value<double>(), point[1].Value<double>() };
        }

        private static double[] ReadPoints(JObject item)
        {
            JArray points = item?["p"] as JArray;
            if (points == null || points.Count != 4)
            {
                throw new ArgumentException("p must be [x0,y0,x1,y1] in mm");
            }

            return new[]
            {
                points[0].Value<double>(),
                points[1].Value<double>(),
                points[2].Value<double>(),
                points[3].Value<double>(),
            };
        }

        private static void RegisterRef(JObject item, HashSet<string> seenRefs)
        {
            string refValue = item.Value<string>("ref");
            if (string.IsNullOrWhiteSpace(refValue))
            {
                return;
            }

            string key = refValue.Trim();
            if (!seenRefs.Add(key))
            {
                throw new ArgumentException($"duplicate ref: {key}");
            }
        }

        private static bool Empty(JArray array)
        {
            return array == null || array.Count == 0;
        }

        private void MergeFailures(
            List<Dictionary<string, object>> target,
            Dictionary<string, object> source,
            string phase)
        {
            if (!(source.TryGetValue("fail", out object value) && value is List<Dictionary<string, object>> failures))
            {
                if (source.TryGetValue("error", out object error) && error != null)
                {
                    target.Add(Failure(phase, -1, error.ToString()));
                }
                return;
            }

            foreach (Dictionary<string, object> failure in failures)
            {
                var copy = new Dictionary<string, object>(failure);
                copy["phase"] = phase;
                target.Add(copy);
            }
        }

        private void MergeWarnings(Dictionary<string, object> source)
        {
            if (source.TryGetValue("warn", out object value) && value is List<string> warnings)
            {
                _warnings.AddRange(warnings);
            }
        }

        private static Dictionary<string, long> LoadRefs(Document doc, BuiltInCategory category)
        {
            return ElementRef.Load(new FilteredElementCollector(doc)
                .OfCategory(category)
                .WhereElementIsNotElementType());
        }

        private static void CheckDuplicateRefs(params JArray[] arrays)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (JArray array in arrays)
            {
                if (array == null)
                {
                    continue;
                }

                foreach (JToken token in array)
                {
                    if (!(token is JObject item))
                    {
                        continue;
                    }

                    string refValue = item.Value<string>("ref");
                    if (string.IsNullOrWhiteSpace(refValue))
                    {
                        continue;
                    }

                    string key = refValue.Trim();
                    if (!seen.Add(key))
                    {
                        throw new ArgumentException($"duplicate ref: {key}");
                    }
                }
            }
        }

        private static int TotalSkipped(Dictionary<string, object> summary)
        {
            int total = 0;
            foreach (string key in new[] { "wallsSkipped", "openingsSkipped", "floorsSkipped", "roomsSkipped" })
            {
                if (summary.TryGetValue(key, out object value) && value is int count)
                {
                    total += count;
                }
            }
            return total;
        }

        private static Dictionary<string, object> Failure(string phase, int index, string why)
        {
            return new Dictionary<string, object>
            {
                { "phase", phase },
                { "i", index },
                { "why", why },
            };
        }
    }
}
