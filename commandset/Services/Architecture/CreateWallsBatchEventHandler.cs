using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Services.Architecture
{
    /// <summary>
    /// Creates walls from a compact batch payload. Units are millimetres.
    /// Wall types are resolved by name or by thickness; a missing thickness
    /// type is duplicated from the first basic wall type once per batch.
    /// </summary>
    public class CreateWallsBatchEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private const double MmPerFoot = 304.8;

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);
        private readonly List<string> _warnings = new List<string>();
        private readonly Dictionary<string, WallType> _typeCache =
            new Dictionary<string, WallType>(StringComparer.OrdinalIgnoreCase);

        private JObject _parameters;
        private List<WallType> _wallTypes;
        private WallType _baseWallType;
        private bool _allowTypeCreation;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(JObject parameters)
        {
            _parameters = parameters;
            _warnings.Clear();
            _typeCache.Clear();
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
            return "create_walls_batch";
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
            JArray wallsJson = _parameters["walls"] as JArray;
            if (wallsJson == null || wallsJson.Count == 0)
            {
                throw new ArgumentException("walls must contain at least one item");
            }

            double defaultHeight = _parameters.Value<double?>("height") ?? 3000;
            double defaultThickness = _parameters.Value<double?>("thickness") ?? 200;
            double defaultOffset = _parameters.Value<double?>("offset") ?? 0;
            string defaultType = _parameters.Value<string>("wallTypeName") ?? _parameters.Value<string>("type");

            Level level = ResolveLevel(doc, _parameters.Value<string>("levelName") ?? _parameters.Value<string>("level"));

            _wallTypes = new FilteredElementCollector(doc)
                .OfClass(typeof(WallType))
                .Cast<WallType>()
                .ToList();
            _baseWallType = _wallTypes.FirstOrDefault(t => t.Kind == WallKind.Basic);
            _allowTypeCreation = !dryRun;

            var ids = new List<long>(new long[wallsJson.Count]);
            var failures = new List<Dictionary<string, object>>();
            int wouldCreate = 0;
            int skipped = 0;

            Dictionary<string, long> refIndex = HasRefs(wallsJson)
                ? ElementRef.Load(new FilteredElementCollector(doc).OfClass(typeof(Wall)).WhereElementIsNotElementType())
                : null;

            if (dryRun)
            {
                var seenRefs = new HashSet<string>(StringComparer.Ordinal);
                int existing = 0;

                for (int i = 0; i < wallsJson.Count; i++)
                {
                    try
                    {
                        JObject item = wallsJson[i] as JObject;
                        string refValue = item?.Value<string>("ref");

                        if (!string.IsNullOrWhiteSpace(refValue))
                        {
                            string key = refValue.Trim();
                            if (!seenRefs.Add(key))
                            {
                                throw new ArgumentException($"duplicate ref: {key}");
                            }

                            if (refIndex != null && refIndex.ContainsKey(key))
                            {
                                existing += 1;
                                continue;
                            }
                        }

                        ValidateWall(doc, level, item, defaultType, defaultThickness, defaultHeight);
                        wouldCreate += 1;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(Failure(i, ex.Message));
                    }
                }

                return new Dictionary<string, object>
                {
                    { "ok", failures.Count == 0 },
                    { "dryRun", true },
                    { "wouldCreate", wouldCreate },
                    { "existing", existing },
                    { "fail", failures },
                    { "warn", _warnings },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            using (var transaction = new Transaction(doc, "create_walls_batch"))
            {
                var warningCollector = new BatchWarningCollector();
                BatchFailure.Attach(transaction, warningCollector);

                transaction.Start();

                try
                {
                    // Wall types must be created before the per-wall subtransactions:
                    // a rolled back subtransaction would delete a type the cache still
                    // references, and Revit does not allow nested subtransactions.
                    var wallTypes = new WallType[wallsJson.Count];
                    var preErrors = new string[wallsJson.Count];
                    var refs = new string[wallsJson.Count];
                    var existingIds = new long[wallsJson.Count];
                    var seenRefs = new HashSet<string>(StringComparer.Ordinal);

                    for (int i = 0; i < wallsJson.Count; i++)
                    {
                        try
                        {
                            JObject item = wallsJson[i] as JObject;
                            if (item == null)
                            {
                                throw new ArgumentException("wall entry must be an object");
                            }

                            string refValue = item.Value<string>("ref");
                            if (!string.IsNullOrWhiteSpace(refValue))
                            {
                                string key = refValue.Trim();
                                if (!seenRefs.Add(key))
                                {
                                    throw new ArgumentException($"duplicate ref: {key}");
                                }

                                refs[i] = key;
                                if (refIndex != null && refIndex.TryGetValue(key, out long existingId))
                                {
                                    existingIds[i] = existingId;
                                }
                            }

                            if (existingIds[i] == 0)
                            {
                                string typeName = item.Value<string>("wallTypeName") ?? item.Value<string>("type") ?? defaultType;
                                double thicknessMm = item.Value<double?>("t") ?? defaultThickness;
                                wallTypes[i] = ResolveWallType(typeName, thicknessMm);
                            }
                        }
                        catch (Exception ex)
                        {
                            preErrors[i] = ex.Message;
                        }
                    }

                    for (int i = 0; i < wallsJson.Count; i++)
                    {
                        if (preErrors[i] != null)
                        {
                            failures.Add(Failure(i, preErrors[i]));
                            continue;
                        }

                        if (existingIds[i] != 0)
                        {
                            ids[i] = existingIds[i];
                            skipped += 1;
                            continue;
                        }

                        SubTransaction subTransaction = new SubTransaction(doc);
                        try
                        {
                            subTransaction.Start();
                            ids[i] = CreateWall(
                                doc,
                                level,
                                wallsJson[i] as JObject,
                                wallTypes[i],
                                defaultHeight,
                                defaultOffset,
                                refs[i]);
                            subTransaction.Commit();
                        }
                        catch (Exception ex)
                        {
                            if (subTransaction.GetStatus() == TransactionStatus.Started)
                            {
                                subTransaction.RollBack();
                            }
                            failures.Add(Failure(i, ex.Message));
                        }
                        finally
                        {
                            subTransaction.Dispose();
                        }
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

                _warnings.AddRange(warningCollector.Warnings);
            }

            int created = ids.Count(id => id != 0);

            return new Dictionary<string, object>
            {
                { "ok", failures.Count == 0 },
                { "ids", ids },
                { "created", created },
                { "skipped", skipped },
                { "fail", failures },
                { "warn", _warnings },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private long CreateWall(
            Document doc,
            Level level,
            JObject item,
            WallType wallType,
            double defaultHeight,
            double defaultOffset,
            string refValue)
        {
            if (item == null)
            {
                throw new ArgumentException("wall entry must be an object");
            }

            double[] points = ReadPoints(item);
            double heightMm = item.Value<double?>("h") ?? defaultHeight;
            double offsetMm = item.Value<double?>("offset") ?? defaultOffset;

            if (heightMm <= 0)
            {
                throw new ArgumentException("height must be positive");
            }

            if (wallType == null)
            {
                throw new ArgumentException("wall type is not resolved");
            }

            XYZ start = new XYZ(points[0] / MmPerFoot, points[1] / MmPerFoot, level.Elevation);
            XYZ end = new XYZ(points[2] / MmPerFoot, points[3] / MmPerFoot, level.Elevation);

            double lengthMm = Math.Sqrt(
                Math.Pow(points[2] - points[0], 2) + Math.Pow(points[3] - points[1], 2));
            if (lengthMm < 1.0)
            {
                throw new ArgumentException("wall length is less than 1 mm");
            }

            Line line = Line.CreateBound(start, end);

            Wall wall = Wall.Create(
                doc,
                line,
                wallType.Id,
                level.Id,
                heightMm / MmPerFoot,
                offsetMm / MmPerFoot,
                false,
                false);

            if (wall == null)
            {
                throw new InvalidOperationException("Wall.Create returned null");
            }

            if (!string.IsNullOrWhiteSpace(refValue))
            {
                ElementRef.Set(wall, refValue);
            }

            return wall.Id.GetValue();
        }

        private void ValidateWall(Document doc, Level level, JObject item, string defaultType, double defaultThickness, double defaultHeight)
        {
            if (item == null)
            {
                throw new ArgumentException("wall entry must be an object");
            }

            double[] points = ReadPoints(item);
            double heightMm = item.Value<double?>("h") ?? defaultHeight;
            double thicknessMm = item.Value<double?>("t") ?? defaultThickness;
            string typeName = item.Value<string>("wallTypeName") ?? item.Value<string>("type") ?? defaultType;

            if (heightMm <= 0)
            {
                throw new ArgumentException("height must be positive");
            }

            ResolveWallType(typeName, thicknessMm);

            double lengthMm = Math.Sqrt(
                Math.Pow(points[2] - points[0], 2) + Math.Pow(points[3] - points[1], 2));
            if (lengthMm < 1.0)
            {
                throw new ArgumentException("wall length is less than 1 mm");
            }
        }

        private WallType ResolveWallType(string typeName, double thicknessMm)
        {
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                string nameKey = "name:" + typeName;
                if (_typeCache.TryGetValue(nameKey, out WallType byName))
                {
                    return byName;
                }

                WallType found = _wallTypes.FirstOrDefault(
                    t => string.Equals(t.Name, typeName, StringComparison.OrdinalIgnoreCase));
                if (found == null)
                {
                    throw new ArgumentException($"wall type not found: {typeName}");
                }

                _typeCache[nameKey] = found;
                return found;
            }

            if (thicknessMm <= 0)
            {
                throw new ArgumentException("thickness must be positive");
            }

            string key = "t:" + Math.Round(thicknessMm);
            if (_typeCache.TryGetValue(key, out WallType cached))
            {
                return cached;
            }

            WallType byWidth = _wallTypes.FirstOrDefault(
                t => t.Kind == WallKind.Basic && Math.Abs(t.Width * MmPerFoot - thicknessMm) <= 1.0);
            if (byWidth != null)
            {
                _typeCache[key] = byWidth;
                return byWidth;
            }

            if (!_allowTypeCreation)
            {
                _warnings.Add($"wall type {Math.Round(thicknessMm)}mm will be created");
                return null;
            }

            if (_baseWallType == null)
            {
                throw new InvalidOperationException("no basic wall type to create a new thickness from");
            }

            string newName = $"MCP {Math.Round(thicknessMm)}mm";
            WallType duplicated = _wallTypes.FirstOrDefault(
                t => string.Equals(t.Name, newName, StringComparison.OrdinalIgnoreCase));

            if (duplicated == null)
            {
                duplicated = _baseWallType.Duplicate(newName) as WallType;
                ApplySingleLayer(duplicated, thicknessMm / MmPerFoot);
                _wallTypes.Add(duplicated);
            }

            _typeCache[key] = duplicated;
            return duplicated;
        }

        private static void ApplySingleLayer(WallType wallType, double thicknessFt)
        {
            CompoundStructure structure = wallType.GetCompoundStructure();
            if (structure == null)
            {
                return;
            }

            IList<CompoundStructureLayer> layers = structure.GetLayers();
            ElementId materialId = layers.Count > 0 ? layers[0].MaterialId : ElementId.InvalidElementId;

            var layer = new CompoundStructureLayer(
                thicknessFt,
                MaterialFunctionAssignment.Structure,
                materialId);

            structure.SetLayers(new List<CompoundStructureLayer> { layer });
            wallType.SetCompoundStructure(structure);
        }

        private static double[] ReadPoints(JObject item)
        {
            JArray points = item["p"] as JArray;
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

        private static Level ResolveLevel(Document doc, string levelName)
        {
            if (string.IsNullOrWhiteSpace(levelName))
            {
                throw new ArgumentException("level is required");
            }

            List<Level> levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            Level level = levels.FirstOrDefault(
                l => string.Equals(l.Name, levelName, StringComparison.OrdinalIgnoreCase));

            if (level == null && double.TryParse(levelName, out double elevationMm))
            {
                double elevationFt = elevationMm / MmPerFoot;
                level = levels.OrderBy(l => Math.Abs(l.Elevation - elevationFt)).FirstOrDefault();
            }

            if (level == null)
            {
                string available = string.Join(", ", levels.Select(l => l.Name));
                throw new ArgumentException($"level not found: {levelName}. Available: {available}");
            }

            return level;
        }

        private static bool HasRefs(JArray items)
        {
            foreach (JToken token in items)
            {
                if (token is JObject item && !string.IsNullOrWhiteSpace(item.Value<string>("ref")))
                {
                    return true;
                }
            }

            return false;
        }

        private static Dictionary<string, object> Failure(int index, string why)
        {
            return new Dictionary<string, object>
            {
                { "i", index },
                { "why", why },
            };
        }
    }
}
