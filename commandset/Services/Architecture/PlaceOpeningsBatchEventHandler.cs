using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Services.Architecture
{
    /// <summary>
    /// Places doors and windows into existing walls. Openings reference host
    /// walls by index in the "wallIds" array (or by explicit "host" id) and
    /// are positioned by distance from the wall start, in millimetres.
    /// </summary>
    public class PlaceOpeningsBatchEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private const double MmPerFoot = 304.8;

        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);
        private readonly List<string> _warnings = new List<string>();
        private readonly Dictionary<string, FamilySymbol> _symbolCache =
            new Dictionary<string, FamilySymbol>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<long, Wall> _wallCache = new Dictionary<long, Wall>();

        private JObject _parameters;
        private List<FamilySymbol> _doorSymbols;
        private List<FamilySymbol> _windowSymbols;
        private bool _allowCreation;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(JObject parameters)
        {
            _parameters = parameters;
            _warnings.Clear();
            _symbolCache.Clear();
            _wallCache.Clear();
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
            return "place_openings_batch";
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
            JArray openings = _parameters["openings"] as JArray;
            if (openings == null || openings.Count == 0)
            {
                throw new ArgumentException("openings must contain at least one item");
            }

            List<long> wallIds = (_parameters["wallIds"] as JArray)?.Select(t => t.Value<long>()).ToList()
                ?? new List<long>();

            _doorSymbols = CollectSymbols(doc, BuiltInCategory.OST_Doors);
            _windowSymbols = CollectSymbols(doc, BuiltInCategory.OST_Windows);
            _allowCreation = !dryRun;

            var ids = new List<long>(new long[openings.Count]);
            var failures = new List<Dictionary<string, object>>();
            int wouldCreate = 0;
            int skipped = 0;

            Dictionary<string, long> refIndex = HasRefs(openings)
                ? LoadOpeningRefs(doc)
                : null;

            if (dryRun)
            {
                var seenRefs = new HashSet<string>(StringComparer.Ordinal);
                int existing = 0;

                for (int i = 0; i < openings.Count; i++)
                {
                    try
                    {
                        JObject item = openings[i] as JObject;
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

                        ValidateOpening(doc, wallIds, item, i);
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

            using (var transaction = new Transaction(doc, "place_openings_batch"))
            {
                var warningCollector = new BatchWarningCollector();
                BatchFailure.Attach(transaction, warningCollector);

                transaction.Start();

                try
                {
                    // Types are created before the per-opening subtransactions:
                    // rolling one back must not delete a symbol referenced by the cache.
                    var requests = new OpeningRequest[openings.Count];
                    var symbols = new FamilySymbol[openings.Count];
                    var preErrors = new string[openings.Count];
                    var refs = new string[openings.Count];
                    var existingIds = new long[openings.Count];
                    var seenRefs = new HashSet<string>(StringComparer.Ordinal);

                    for (int i = 0; i < openings.Count; i++)
                    {
                        try
                        {
                            JObject item = openings[i] as JObject;
                            string refValue = item?.Value<string>("ref");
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

                            requests[i] = ParseRequest(item, wallIds, i);
                            if (existingIds[i] == 0)
                            {
                                symbols[i] = ResolveRequestSymbol(requests[i]);
                            }
                        }
                        catch (Exception ex)
                        {
                            preErrors[i] = ex.Message;
                        }
                    }

                    for (int i = 0; i < openings.Count; i++)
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
                            ids[i] = PlaceOpening(doc, requests[i], symbols[i], refs[i]);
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

        private long PlaceOpening(Document doc, OpeningRequest request, FamilySymbol symbol, string refValue)
        {
            Wall wall = GetWall(doc, request.HostId);

            LocationCurve location = wall.Location as LocationCurve;
            if (location == null)
            {
                throw new ArgumentException($"wall {request.HostId} has no location curve");
            }

            Curve curve = location.Curve;
            double lengthMm = curve.Length * MmPerFoot;
            if (request.WidthMm > lengthMm)
            {
                throw new ArgumentException(
                    $"opening width {request.WidthMm:0} mm exceeds wall length {lengthMm:0} mm");
            }

            double atMm = Math.Min(Math.Max(request.AtMm, request.WidthMm / 2.0), lengthMm - request.WidthMm / 2.0);
            if (Math.Abs(atMm - request.AtMm) > 0.5)
            {
                _warnings.Add($"opening {request.Index} clamped to {atMm:0} mm");
            }

            XYZ point = PointAt(curve, atMm / MmPerFoot);
            Level level = ResolveLevel(doc, wall, point);
            if (level == null)
            {
                throw new InvalidOperationException($"no level found for wall {request.HostId}");
            }

            if (!symbol.IsActive)
            {
                symbol.Activate();
            }

            FamilyInstance instance = doc.Create.NewFamilyInstance(
                point,
                symbol,
                wall,
                level,
                StructuralType.NonStructural);

            if (instance == null)
            {
                throw new InvalidOperationException("NewFamilyInstance returned null");
            }

            if (!string.IsNullOrWhiteSpace(refValue))
            {
                ElementRef.Set(instance, refValue);
            }


            if (request.Kind == "window")
            {
                Parameter sill = instance.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
                if (sill != null && !sill.IsReadOnly)
                {
                    sill.Set(request.SillMm / MmPerFoot);
                }
            }

            if (request.Flip)
            {
                try
                {
                    instance.flipFacing();
                }
                catch
                {
                    // Some families do not support facing flips.
                }
            }

            return instance.Id.GetValue();
        }

        private void ValidateOpening(Document doc, List<long> wallIds, JObject item, int openingIndex)
        {
            OpeningRequest request = ParseRequest(item, wallIds, openingIndex);
            Wall wall = GetWall(doc, request.HostId);

            LocationCurve location = wall.Location as LocationCurve;
            if (location == null)
            {
                throw new ArgumentException($"wall {request.HostId} has no location curve");
            }

            double lengthMm = location.Curve.Length * MmPerFoot;
            if (request.WidthMm > lengthMm)
            {
                throw new ArgumentException(
                    $"opening width {request.WidthMm:0} mm exceeds wall length {lengthMm:0} mm");
            }

            if (FindSymbol(request.Kind, request.WidthMm, request.HeightMm) == null)
            {
                _warnings.Add($"opening {request.Index}: type {request.WidthMm:0}x{request.HeightMm:0} will be created");
            }
        }

        private OpeningRequest ParseRequest(JObject item, List<long> wallIds, int openingIndex)
        {
            if (item == null)
            {
                throw new ArgumentException("opening entry must be an object");
            }

            string kind = item.Value<string>("k");
            if (kind != "door" && kind != "window")
            {
                throw new ArgumentException("k must be door or window");
            }

            long hostId;
            if (item["host"] != null)
            {
                hostId = item["host"].Value<long>();
            }
            else if (item["wall"] != null)
            {
                int index = item["wall"].Value<int>();
                if (index < 0 || index >= wallIds.Count)
                {
                    throw new ArgumentException($"wall index {index} is outside wallIds");
                }
                hostId = wallIds[index];
            }
            else
            {
                throw new ArgumentException("host or wall index is required");
            }

            double widthMm = item.Value<double?>("w") ?? 0;
            double heightMm = item.Value<double?>("h") ?? 0;
            if (widthMm <= 0 || heightMm <= 0)
            {
                throw new ArgumentException("w and h must be positive");
            }
            return new OpeningRequest
            {
                Index = openingIndex,
                Kind = kind,
                HostId = hostId,
                SymbolName = item.Value<string>("symbolName") ?? item.Value<string>("symbol"),
                AtMm = item.Value<double?>("at") ?? (widthMm / 2.0),
                WidthMm = widthMm,
                HeightMm = heightMm,
                SillMm = item.Value<double?>("sill") ?? (kind == "window" ? 800 : 0),
                Flip = item.Value<bool?>("flip") ?? false,
            };
        }

        private FamilySymbol ResolveRequestSymbol(OpeningRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.SymbolName))
            {
                return ResolveSymbol(request.Kind, request.WidthMm, request.HeightMm);
            }

            string wanted = request.SymbolName;
            List<FamilySymbol> pool = request.Kind == "window" ? _windowSymbols : _doorSymbols;

            FamilySymbol named = pool.FirstOrDefault(s =>
                string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase) ||
                string.Equals($"{s.Family.Name}:{s.Name}", wanted, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.Family.Name, wanted, StringComparison.OrdinalIgnoreCase));

            if (named == null)
            {
                string available = string.Join(", ", pool.Take(10).Select(s => s.Name));
                throw new ArgumentException($"symbol not found: {wanted}. Available: {available}");
            }

            return named;
        }

        private FamilySymbol ResolveSymbol(string kind, double widthMm, double heightMm)
        {
            FamilySymbol symbol = FindSymbol(kind, widthMm, heightMm);
            if (symbol != null)
            {
                return symbol;
            }

            if (!_allowCreation)
            {
                throw new ArgumentException($"type {widthMm:0}x{heightMm:0} is not available");
            }

            List<FamilySymbol> pool = kind == "window" ? _windowSymbols : _doorSymbols;
            if (pool.Count == 0)
            {
                throw new InvalidOperationException($"no {kind} family symbols in the project");
            }

            FamilySymbol baseSymbol = pool.FirstOrDefault(HasSizeParameters) ?? pool[0];
            string prefix = kind == "door" ? "MCP D" : "MCP W";
            string baseName = $"{prefix}{Math.Round(widthMm)}x{Math.Round(heightMm)}";

            string name = baseName;
            int suffix = 2;
            while (pool.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                name = $"{baseName} {suffix}";
                suffix += 1;
            }

            symbol = baseSymbol.Duplicate(name) as FamilySymbol;
            if (symbol == null)
            {
                throw new InvalidOperationException($"failed to create type {name}");
            }

            if (!SetSize(symbol, widthMm, heightMm))
            {
                _warnings.Add($"{name}: size parameters not found, type keeps its original size");
            }

            pool.Add(symbol);
            _symbolCache[SizeKey(kind, widthMm, heightMm)] = symbol;
            return symbol;
        }

        private FamilySymbol FindSymbol(string kind, double widthMm, double heightMm)
        {
            string key = SizeKey(kind, widthMm, heightMm);
            if (_symbolCache.TryGetValue(key, out FamilySymbol cached))
            {
                return cached;
            }

            List<FamilySymbol> pool = kind == "window" ? _windowSymbols : _doorSymbols;
            FamilySymbol match = pool.FirstOrDefault(s => SizeMatches(s, widthMm, heightMm));
            if (match != null)
            {
                _symbolCache[key] = match;
            }

            return match;
        }

        private static string SizeKey(string kind, double widthMm, double heightMm)
        {
            return $"{kind}:{Math.Round(widthMm)}x{Math.Round(heightMm)}";
        }

        private static bool SizeMatches(FamilySymbol symbol, double widthMm, double heightMm)
        {
            double? width = ReadSize(symbol, "Ширина", "Width");
            double? height = ReadSize(symbol, "Высота", "Height");
            return width.HasValue
                && height.HasValue
                && Math.Abs(width.Value - widthMm) <= 1.0
                && Math.Abs(height.Value - heightMm) <= 1.0;
        }

        private static bool HasSizeParameters(FamilySymbol symbol)
        {
            return ReadSize(symbol, "Ширина", "Width").HasValue
                && ReadSize(symbol, "Высота", "Height").HasValue;
        }

        private static bool SetSize(FamilySymbol symbol, double widthMm, double heightMm)
        {
            Parameter width = FindParameter(symbol, "Ширина", "Width");
            Parameter height = FindParameter(symbol, "Высота", "Height");
            bool ok = true;

            if (width != null && !width.IsReadOnly)
            {
                width.Set(widthMm / MmPerFoot);
            }
            else
            {
                ok = false;
            }

            if (height != null && !height.IsReadOnly)
            {
                height.Set(heightMm / MmPerFoot);
            }
            else
            {
                ok = false;
            }

            return ok;
        }

        private static double? ReadSize(FamilySymbol symbol, string primary, string fallback)
        {
            Parameter parameter = FindParameter(symbol, primary, fallback);
            if (parameter == null || parameter.StorageType != StorageType.Double)
            {
                return null;
            }

            return parameter.AsDouble() * MmPerFoot;
        }

        private static Parameter FindParameter(FamilySymbol symbol, string primary, string fallback)
        {
            return symbol.LookupParameter(primary) ?? symbol.LookupParameter(fallback);
        }

        private Wall GetWall(Document doc, long wallId)
        {
            if (_wallCache.TryGetValue(wallId, out Wall cached))
            {
                return cached;
            }

            Element element = doc.GetElement(ToElementId(wallId));
            Wall wall = element as Wall;
            if (wall == null)
            {
                throw new ArgumentException($"wall {wallId} not found");
            }

            _wallCache[wallId] = wall;
            return wall;
        }

        private static ElementId ToElementId(long value)
        {
#if REVIT2024_OR_GREATER
            return new ElementId(value);
#else
            return new ElementId((int)value);
#endif
        }

        private static XYZ PointAt(Curve curve, double distanceFt)
        {
            Line line = curve as Line;
            if (line != null)
            {
                XYZ start = line.GetEndPoint(0);
                XYZ direction = (line.GetEndPoint(1) - start).Normalize();
                return start + direction * distanceFt;
            }

            double length = curve.Length;
            double parameter = length <= 0 ? 0 : Math.Min(Math.Max(distanceFt / length, 0), 1);
#if REVIT2026_OR_GREATER
            return curve.Evaluate(parameter, true);
#else
            return curve.Evaluate(parameter);
#endif
        }

        private static Level ResolveLevel(Document doc, Wall wall, XYZ point)
        {
            Parameter constraint = wall.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT);
            ElementId levelId = constraint?.AsElementId();
            Level level = levelId != null ? doc.GetElement(levelId) as Level : null;
            if (level != null)
            {
                return level;
            }

            return new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => Math.Abs(l.Elevation - point.Z))
                .FirstOrDefault();
        }

        private static List<FamilySymbol> CollectSymbols(Document doc, BuiltInCategory category)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(category)
                .Cast<FamilySymbol>()
                .ToList();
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

        private static Dictionary<string, long> LoadOpeningRefs(Document doc)
        {
            var elements = new List<Element>();
            elements.AddRange(new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Doors)
                .WhereElementIsNotElementType());
            elements.AddRange(new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Windows)
                .WhereElementIsNotElementType());

            return ElementRef.Load(elements);
        }

        private static Dictionary<string, object> Failure(int index, string why)
        {
            return new Dictionary<string, object>
            {
                { "i", index },
                { "why", why },
            };
        }

        private class OpeningRequest
        {
            public int Index { get; set; }
            public string Kind { get; set; }
            public string SymbolName { get; set; }
            public long HostId { get; set; }
            public double AtMm { get; set; }
            public double WidthMm { get; set; }
            public double HeightMm { get; set; }
            public double SillMm { get; set; }
            public bool Flip { get; set; }
        }
    }
}
