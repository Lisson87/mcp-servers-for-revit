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

namespace RevitMCPCommandSet.Commands.Schedules
{
    public class CreateScheduleCommand : ExternalEventCommandBase
    {
        private CreateScheduleEventHandler _handler => (CreateScheduleEventHandler)base.Handler;

        public override string CommandName => "create_schedule";

        public CreateScheduleCommand(UIApplication uiApp)
            : base(new CreateScheduleEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(parameters);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("create_schedule timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to create schedule: {ex.Message}", ex);
            }
        }
    }

    public class CreateScheduleEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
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

        public string GetName() => "create_schedule";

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

            string type = (_parameters.Value<string>("scheduleType") ?? _parameters.Value<string>("type") ?? "regular").Trim();
            string name = _parameters.Value<string>("name");
            List<string> warnings = new List<string>();
            var added = new List<Dictionary<string, object>>();
            var missing = new List<string>();

            using (Transaction transaction = new Transaction(doc, "Create Schedule"))
            {
                transaction.Start();
                try
                {
                    ViewSchedule schedule = CreateSchedule(doc, type);

                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        TrySetName(schedule, name.Trim());
                    }

                    ScheduleDefinition definition = schedule.Definition;
                    List<SchedulableField> schedulable = definition.GetSchedulableFields().ToList();
                    Dictionary<string, ScheduleFieldId> fieldIds = AddFields(doc, definition, schedulable, added, missing, warnings);
                    AddFilters(definition, fieldIds, warnings);
                    AddSortFields(definition, fieldIds, warnings);
                    AddGroupFields(definition, fieldIds, warnings);
                    SetDisplayProperties(definition, warnings);
                    int fieldCount = definition.GetFieldCount();
                    List<string> availableFields = missing.Count == 0
                        ? new List<string>()
                        : schedulable
                            .Select(sf =>
                            {
                                try { return sf.GetName(doc); }
                                catch { return null; }
                            })
                            .Where(n => !string.IsNullOrWhiteSpace(n))
                            .Distinct()
                            .Take(80)
                            .ToList();

                    transaction.Commit();

                    return new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "scheduleId", schedule.Id.GetValue() },
                        { "name", schedule.Name },
                        { "type", type },
                        { "fieldCount", fieldCount },
                        { "fields", added },
                        { "missingFields", missing },
                        { "availableFields", availableFields },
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

        private ViewSchedule CreateSchedule(Document doc, string type)
        {
            string normalized = type.ToLowerInvariant().Replace("_", "").Replace(" ", "");
            ElementId categoryId = ResolveCategoryId(doc);

            switch (normalized)
            {
                case "materialtakeoff":
                case "material":
                    return ViewSchedule.CreateMaterialTakeoff(doc, categoryId);
                case "keyschedule":
                case "key":
                    return ViewSchedule.CreateKeySchedule(doc, categoryId);
                case "noteblock":
                    return ViewSchedule.CreateNoteBlock(doc, ResolveNoteBlockFamilyId(doc));
                case "sheetlist":
                    return ViewSchedule.CreateSheetList(doc);
                case "viewlist":
                    return ViewSchedule.CreateViewList(doc);
                case "revisionschedule":
                    return ViewSchedule.CreateRevisionSchedule(doc);
                case "keynotelegend":
                    return ViewSchedule.CreateKeynoteLegend(doc);
                default:
                    return ViewSchedule.CreateSchedule(doc, categoryId);
            }
        }

        private ElementId ResolveCategoryId(Document doc)
        {
            string categoryName = _parameters.Value<string>("categoryName");
            if (!string.IsNullOrWhiteSpace(categoryName))
            {
                string normalized = categoryName.Trim();
                if (!normalized.StartsWith("OST_", StringComparison.OrdinalIgnoreCase))
                {
                    normalized = "OST_" + normalized;
                }

                if (!Enum.TryParse(normalized, true, out BuiltInCategory category))
                {
                    throw new InvalidOperationException($"Unknown category '{categoryName}'");
                }

                return new ElementId(category);
            }

            int? categoryId = _parameters.Value<int?>("categoryId");
            if (categoryId.HasValue && categoryId.Value > 0)
            {
                return ElementIdExtensions.FromValue(categoryId.Value);
            }

            return ElementId.InvalidElementId;
        }

        private ElementId ResolveNoteBlockFamilyId(Document doc)
        {
            int? familyId = _parameters.Value<int?>("familyId");
            if (!familyId.HasValue || familyId.Value <= 0)
            {
                throw new InvalidOperationException("familyId is required for note_block schedules");
            }

            return ElementIdExtensions.FromValue(familyId.Value);
        }

        private Dictionary<string, ScheduleFieldId> AddFields(
            Document doc,
            ScheduleDefinition definition,
            List<SchedulableField> schedulable,
            List<Dictionary<string, object>> added,
            List<string> missing,
            List<string> warnings)
        {
            var fieldIds = new Dictionary<string, ScheduleFieldId>(StringComparer.OrdinalIgnoreCase);
            JArray fields = _parameters["fields"] as JArray;
            if (fields == null || fields.Count == 0)
            {
                return fieldIds;
            }

            foreach (JToken token in fields)
            {
                string fieldName;
                string heading = null;
                bool hidden = false;
                string alignment = null;
                double? widthMm = null;
                double? gridColumnWidth = null;

                if (token.Type == JTokenType.String)
                {
                    fieldName = token.ToString();
                }
                else
                {
                    fieldName = token.Value<string>("parameterName")
                        ?? token.Value<string>("name")
                        ?? token.Value<string>("field");
                    heading = token.Value<string>("heading");
                    hidden = token.Value<bool?>("isHidden") ?? token.Value<bool?>("hidden") ?? false;
                    alignment = token.Value<string>("horizontalAlignment") ?? token.Value<string>("alignment");
                    widthMm = token.Value<double?>("widthMm");
                    gridColumnWidth = token.Value<double?>("gridColumnWidth");
                }

                if (string.IsNullOrWhiteSpace(fieldName))
                {
                    continue;
                }

                SchedulableField match;
                try
                {
                    match = schedulable.FirstOrDefault(sf =>
                        string.Equals(sf.GetName(doc), fieldName.Trim(), StringComparison.OrdinalIgnoreCase));
                }
                catch
                {
                    match = null;
                }

                if (match == null)
                {
                    missing.Add(fieldName.Trim());
                    continue;
                }

                try
                {
                    ScheduleField field = definition.AddField(match);
                    fieldIds[fieldName.Trim()] = field.FieldId;

                    if (!string.IsNullOrWhiteSpace(heading))
                    {
                        field.ColumnHeading = heading;
                    }
                    if (hidden)
                    {
                        field.IsHidden = true;
                    }
                    if (!string.IsNullOrWhiteSpace(alignment))
                    {
                        switch (alignment.Trim().ToLowerInvariant())
                        {
                            case "center":
                                field.HorizontalAlignment = ScheduleHorizontalAlignment.Center;
                                break;
                            case "right":
                                field.HorizontalAlignment = ScheduleHorizontalAlignment.Right;
                                break;
                            default:
                                field.HorizontalAlignment = ScheduleHorizontalAlignment.Left;
                                break;
                        }
                    }
                    if (widthMm.HasValue && widthMm.Value > 0)
                    {
                        field.GridColumnWidth = widthMm.Value / 304.8;
                    }
                    else if (gridColumnWidth.HasValue && gridColumnWidth.Value > 0)
                    {
                        field.GridColumnWidth = gridColumnWidth.Value;
                    }

                    added.Add(new Dictionary<string, object>
                    {
                        { "name", fieldName.Trim() },
                        { "heading", field.ColumnHeading },
                    });
                }
                catch (Exception ex)
                {
                    warnings.Add($"field '{fieldName.Trim()}' skipped: {ex.Message}");
                }
            }

            if (missing.Count > 0)
            {
                warnings.Add($"fields not found: {string.Join(", ", missing)}");
            }

            return fieldIds;
        }

        private void AddFilters(ScheduleDefinition definition, Dictionary<string, ScheduleFieldId> fieldIds, List<string> warnings)
        {
            JArray filters = _parameters["filters"] as JArray;
            if (filters == null)
            {
                return;
            }

            foreach (JToken token in filters)
            {
                string fieldName = token.Value<string>("fieldName") ?? token.Value<string>("field") ?? token.Value<string>("name");
                string filterTypeName = token.Value<string>("filterType") ?? token.Value<string>("type") ?? "Equal";
                string value = token.Value<string>("filterValue") ?? token.Value<string>("value");

                if (!TryResolveFieldId(fieldIds, fieldName, out ScheduleFieldId fieldId))
                {
                    warnings.Add($"filter skipped, unknown field '{fieldName}'");
                    continue;
                }

                if (!Enum.TryParse(filterTypeName, true, out ScheduleFilterType filterType))
                {
                    warnings.Add($"filter skipped, unknown type '{filterTypeName}'");
                    continue;
                }

                try
                {
                    ScheduleFilter filter = value == null
                        ? new ScheduleFilter(fieldId, filterType)
                        : new ScheduleFilter(fieldId, filterType, value);
                    definition.AddFilter(filter);
                }
                catch (Exception ex)
                {
                    warnings.Add($"filter '{fieldName}' skipped: {ex.Message}");
                }
            }
        }

        private void AddSortFields(ScheduleDefinition definition, Dictionary<string, ScheduleFieldId> fieldIds, List<string> warnings)
        {
            JArray sortFields = _parameters["sortFields"] as JArray;
            if (sortFields == null)
            {
                return;
            }

            foreach (JToken token in sortFields)
            {
                string fieldName = token.Value<string>("fieldName") ?? token.Value<string>("field") ?? token.Value<string>("name");
                if (!TryResolveFieldId(fieldIds, fieldName, out ScheduleFieldId fieldId))
                {
                    warnings.Add($"sort skipped, unknown field '{fieldName}'");
                    continue;
                }

                ScheduleSortOrder order = string.Equals(
                    token.Value<string>("sortOrder") ?? token.Value<string>("order"),
                    "Descending",
                    StringComparison.OrdinalIgnoreCase)
                    ? ScheduleSortOrder.Descending
                    : ScheduleSortOrder.Ascending;

                try
                {
                    var sortGroup = new ScheduleSortGroupField(fieldId, order)
                    {
                        ShowHeader = token.Value<bool?>("showHeader") ?? true,
                        ShowFooter = token.Value<bool?>("showFooter") ?? false,
                        ShowBlankLine = token.Value<bool?>("showBlankLine") ?? false,
                    };
                    definition.AddSortGroupField(sortGroup);
                }
                catch (Exception ex)
                {
                    warnings.Add($"sort '{fieldName}' skipped: {ex.Message}");
                }
            }
        }

        private void AddGroupFields(ScheduleDefinition definition, Dictionary<string, ScheduleFieldId> fieldIds, List<string> warnings)
        {
            JArray groupFields = _parameters["groupFields"] as JArray;
            if (groupFields == null)
            {
                return;
            }

            foreach (JToken token in groupFields)
            {
                string fieldName = token.Value<string>("fieldName") ?? token.Value<string>("field") ?? token.Value<string>("name");
                if (!TryResolveFieldId(fieldIds, fieldName, out ScheduleFieldId fieldId))
                {
                    warnings.Add($"group skipped, unknown field '{fieldName}'");
                    continue;
                }

                ScheduleSortOrder order = string.Equals(
                    token.Value<string>("sortOrder") ?? token.Value<string>("order"),
                    "Descending",
                    StringComparison.OrdinalIgnoreCase)
                    ? ScheduleSortOrder.Descending
                    : ScheduleSortOrder.Ascending;

                try
                {
                    var sortGroup = new ScheduleSortGroupField(fieldId, order)
                    {
                        ShowHeader = token.Value<bool?>("showHeader") ?? true,
                        ShowFooter = token.Value<bool?>("showFooter") ?? false,
                        ShowBlankLine = token.Value<bool?>("showBlankLine") ?? false,
                    };
                    definition.AddSortGroupField(sortGroup);
                }
                catch (Exception ex)
                {
                    warnings.Add($"group '{fieldName}' skipped: {ex.Message}");
                }
            }
        }

        private static bool TryResolveFieldId(Dictionary<string, ScheduleFieldId> fieldIds, string fieldName, out ScheduleFieldId fieldId)
        {
            fieldId = null;
            if (string.IsNullOrWhiteSpace(fieldName))
            {
                return false;
            }

            return fieldIds.TryGetValue(fieldName.Trim(), out fieldId);
        }

        private void SetDisplayProperties(ScheduleDefinition definition, List<string> warnings)
        {
            TrySet(() => definition.ShowTitle = _parameters.Value<bool?>("showTitle") ?? definition.ShowTitle, warnings, "showTitle");
            TrySet(() => definition.ShowHeaders = _parameters.Value<bool?>("showHeaders") ?? definition.ShowHeaders, warnings, "showHeaders");
            TrySet(() => definition.ShowGridLines = _parameters.Value<bool?>("showGridLines") ?? definition.ShowGridLines, warnings, "showGridLines");

            if (_parameters["isItemized"] != null || _parameters["itemized"] != null)
            {
                bool itemized = _parameters.Value<bool?>("isItemized") ?? _parameters.Value<bool>("itemized");
                TrySet(() => definition.IsItemized = itemized, warnings, "isItemized");
            }
            if (_parameters["showGrandTotal"] != null)
            {
                TrySet(() => definition.ShowGrandTotal = _parameters.Value<bool>("showGrandTotal"), warnings, "showGrandTotal");
            }
            if (_parameters["showGrandTotalCount"] != null)
            {
                TrySet(() => definition.ShowGrandTotalCount = _parameters.Value<bool>("showGrandTotalCount"), warnings, "showGrandTotalCount");
            }

            string grandTotalTitle = _parameters.Value<string>("grandTotalTitle");
            if (!string.IsNullOrWhiteSpace(grandTotalTitle))
            {
                TrySet(() => definition.GrandTotalTitle = grandTotalTitle, warnings, "grandTotalTitle");
            }

            if (_parameters["includeLinkedFiles"] != null && definition.CanIncludeLinkedFiles())
            {
                TrySet(() => definition.IncludeLinkedFiles = _parameters.Value<bool>("includeLinkedFiles"), warnings, "includeLinkedFiles");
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

        private static void TrySetName(ViewSchedule schedule, string name)
        {
            try
            {
                schedule.Name = name;
                return;
            }
            catch
            {
                for (int i = 2; i <= 99; i++)
                {
                    try
                    {
                        schedule.Name = $"{name} ({i})";
                        return;
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
