using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;
using ElementIdExtensions = RevitMCPCommandSet.Utils.ElementIdExtensions;

namespace RevitMCPCommandSet.Commands.Families
{
    public class LoadFamilyCommand : ExternalEventCommandBase
    {
        private LoadFamilyEventHandler _handler => (LoadFamilyEventHandler)base.Handler;

        public override string CommandName => "load_family";

        public LoadFamilyCommand(UIApplication uiApp)
            : base(new LoadFamilyEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<string>("action") ?? "list",
                    parameters.Value<string>("familyPath"),
                    parameters.Value<string>("categoryFilter"),
                    parameters.Value<string>("nameFilter"),
                    parameters.Value<int?>("sourceTypeId"),
                    parameters.Value<string>("newTypeName"),
                    parameters.Value<bool?>("includeTypes") ?? false,
                    parameters.Value<bool?>("includeInPlace") ?? false);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("load_family timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to run family operation: {ex.Message}", ex);
            }
        }
    }

    public class LoadFamilyEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private string _action = "list";
        private string _familyPath;
        private string _categoryFilter;
        private string _nameFilter;
        private int? _sourceTypeId;
        private string _newTypeName;
        private bool _includeTypes;
        private bool _includeInPlace;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(
            string action,
            string familyPath,
            string categoryFilter,
            string nameFilter,
            int? sourceTypeId,
            string newTypeName,
            bool includeTypes,
            bool includeInPlace)
        {
            _action = (action ?? "list").Trim().ToLowerInvariant();
            _familyPath = familyPath;
            _categoryFilter = categoryFilter;
            _nameFilter = nameFilter;
            _sourceTypeId = sourceTypeId;
            _newTypeName = newTypeName;
            _includeTypes = includeTypes;
            _includeInPlace = includeInPlace;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "load_family";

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

            switch (_action)
            {
                case "load":
                    return Load(doc, stopwatch);
                case "list":
                    return List(doc, stopwatch);
                case "duplicate_type":
                case "duplicate":
                    return DuplicateType(doc, stopwatch);
                default:
                    throw new InvalidOperationException($"Unknown action '{_action}'. Use load, list or duplicate_type.");
            }
        }

        private object Load(Document doc, Stopwatch stopwatch)
        {
            if (string.IsNullOrWhiteSpace(_familyPath))
            {
                throw new InvalidOperationException("familyPath is required for action 'load'");
            }

            string path = Environment.ExpandEnvironmentVariables(_familyPath.Trim());
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Family file not found: {path}");
            }
            if (!string.Equals(Path.GetExtension(path), ".rfa", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("familyPath must point to a .rfa file");
            }

            Family family;
            using (Transaction transaction = new Transaction(doc, "Load family"))
            {
                transaction.Start();
                try
                {
                    bool loaded = doc.LoadFamily(path, out family);
                    transaction.Commit();

                    if (!loaded || family == null)
                    {
                        return new Dictionary<string, object>
                        {
                            { "ok", false },
                            { "action", "load" },
                            { "error", "Family could not be loaded; it may already exist in the project" },
                            { "path", Path.GetFullPath(path) },
                            { "ms", stopwatch.ElapsedMilliseconds },
                        };
                    }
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
                { "action", "load" },
                { "familyId", family.Id.GetValue() },
                { "familyName", family.Name },
                { "category", family.FamilyCategory?.Name ?? "" },
                { "path", Path.GetFullPath(path) },
                { "types", GetTypes(doc, family) },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private object List(Document doc, Stopwatch stopwatch)
        {
            var families = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => _includeInPlace || !f.IsInPlace)
                .Where(f => string.IsNullOrWhiteSpace(_categoryFilter)
                    || (f.FamilyCategory?.Name ?? "").IndexOf(_categoryFilter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(f => string.IsNullOrWhiteSpace(_nameFilter)
                    || (f.Name ?? "").IndexOf(_nameFilter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(f => f.FamilyCategory?.Name ?? "")
                .ThenBy(f => f.Name)
                .ToList();

            var result = new List<Dictionary<string, object>>();
            foreach (Family family in families)
            {
                var entry = new Dictionary<string, object>
                {
                    { "familyId", family.Id.GetValue() },
                    { "familyName", family.Name },
                    { "category", family.FamilyCategory?.Name ?? "" },
                    { "typeCount", family.GetFamilySymbolIds().Count },
                    { "isEditable", family.IsEditable },
                    { "isInPlace", family.IsInPlace },
                };

                if (_includeTypes)
                {
                    entry["types"] = GetTypes(doc, family);
                }

                result.Add(entry);
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "action", "list" },
                { "count", result.Count },
                { "families", result },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private object DuplicateType(Document doc, Stopwatch stopwatch)
        {
            if (!_sourceTypeId.HasValue || _sourceTypeId.Value <= 0)
            {
                throw new InvalidOperationException("sourceTypeId is required for action 'duplicate_type'");
            }
            if (string.IsNullOrWhiteSpace(_newTypeName))
            {
                throw new InvalidOperationException("newTypeName is required for action 'duplicate_type'");
            }

            FamilySymbol source = doc.GetElement(ElementIdExtensions.FromValue(_sourceTypeId.Value)) as FamilySymbol;
            if (source == null)
            {
                throw new InvalidOperationException($"Family type {_sourceTypeId.Value} not found");
            }

            ElementType newType;
            using (Transaction transaction = new Transaction(doc, "Duplicate family type"))
            {
                transaction.Start();
                try
                {
                    newType = source.Duplicate(_newTypeName.Trim());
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
                { "action", "duplicate_type" },
                { "newTypeId", newType.Id.GetValue() },
                { "newTypeName", newType.Name },
                { "sourceTypeId", source.Id.GetValue() },
                { "sourceTypeName", source.Name },
                { "familyName", source.FamilyName },
                { "category", source.Category?.Name ?? "" },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private static List<Dictionary<string, object>> GetTypes(Document doc, Family family)
        {
            var types = new List<Dictionary<string, object>>();
            foreach (ElementId typeId in family.GetFamilySymbolIds())
            {
                if (doc.GetElement(typeId) is FamilySymbol symbol)
                {
                    types.Add(new Dictionary<string, object>
                    {
                        { "typeId", symbol.Id.GetValue() },
                        { "typeName", symbol.Name },
                        { "isActive", symbol.IsActive },
                    });
                }
            }

            return types;
        }
    }
}
