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

namespace RevitMCPCommandSet.Commands.Schedules
{
    public class ExportScheduleCommand : ExternalEventCommandBase
    {
        private ExportScheduleEventHandler _handler => (ExportScheduleEventHandler)base.Handler;

        public override string CommandName => "export_schedule";

        public ExportScheduleCommand(UIApplication uiApp)
            : base(new ExportScheduleEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<int?>("scheduleId"),
                    parameters.Value<string>("scheduleName") ?? parameters.Value<string>("name"),
                    parameters.Value<string>("exportPath") ?? parameters.Value<string>("path"),
                    parameters.Value<string>("delimiter") ?? "tab",
                    parameters.Value<bool?>("includeHeaders") ?? true,
                    parameters.Value<bool?>("includeTitle") ?? false,
                    parameters.Value<bool?>("overwrite") ?? false);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("export_schedule timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to export schedule: {ex.Message}", ex);
            }
        }
    }

    public class ExportScheduleEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private int? _scheduleId;
        private string _scheduleName;
        private string _exportPath;
        private string _delimiter = "tab";
        private bool _includeHeaders = true;
        private bool _includeTitle;
        private bool _overwrite;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(int? scheduleId, string scheduleName, string exportPath, string delimiter, bool includeHeaders, bool includeTitle, bool overwrite)
        {
            _scheduleId = scheduleId;
            _scheduleName = scheduleName;
            _exportPath = exportPath;
            _delimiter = delimiter;
            _includeHeaders = includeHeaders;
            _includeTitle = includeTitle;
            _overwrite = overwrite;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "export_schedule";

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

            ViewSchedule schedule = ResolveSchedule(doc);
            string targetPath = ResolveTargetPath(schedule);

            if (File.Exists(targetPath) && !_overwrite)
            {
                throw new IOException($"File already exists: {targetPath}. Pass overwrite=true to replace it.");
            }

            string directory = Path.GetDirectoryName(targetPath);
            if (string.IsNullOrWhiteSpace(directory))
            {
                throw new InvalidOperationException("Export path has no directory");
            }
            Directory.CreateDirectory(directory);

            string baseName = Path.GetFileNameWithoutExtension(targetPath);
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = SanitizeFileName(schedule.Name);
            }

            var options = new ViewScheduleExportOptions
            {
                FieldDelimiter = ResolveDelimiter(),
                ColumnHeaders = _includeHeaders ? ExportColumnHeaders.OneRow : ExportColumnHeaders.None,
                HeadersFootersBlanks = _includeTitle,
                TextQualifier = ExportTextQualifier.None,
            };

            schedule.Export(directory, baseName, options);

            string exportedPath = Path.Combine(directory, baseName + ".txt");
            if (!File.Exists(exportedPath))
            {
                throw new InvalidOperationException($"Revit did not produce an export file at {exportedPath}");
            }

            if (!string.Equals(Path.GetFullPath(exportedPath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(targetPath))
                {
                    File.Delete(targetPath);
                }
                File.Move(exportedPath, targetPath);
            }

            long bytes = new FileInfo(targetPath).Length;
            int lineCount = File.ReadLines(targetPath).Count();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "scheduleId", schedule.Id.GetValue() },
                { "scheduleName", schedule.Name },
                { "exportPath", Path.GetFullPath(targetPath) },
                { "delimiter", options.FieldDelimiter },
                { "headers", _includeHeaders },
                { "lines", lineCount },
                { "bytes", bytes },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private ViewSchedule ResolveSchedule(Document doc)
        {
            if (_scheduleId.HasValue)
            {
                ViewSchedule byId = doc.GetElement(ElementIdExtensions.FromValue(_scheduleId.Value)) as ViewSchedule;
                if (byId == null)
                {
                    throw new InvalidOperationException($"No schedule found with id {_scheduleId.Value}");
                }
                return byId;
            }

            if (!string.IsNullOrWhiteSpace(_scheduleName))
            {
                ViewSchedule byName = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule))
                    .Cast<ViewSchedule>()
                    .FirstOrDefault(s => string.Equals(s.Name, _scheduleName.Trim(), StringComparison.OrdinalIgnoreCase));

                if (byName == null)
                {
                    throw new InvalidOperationException($"No schedule found named '{_scheduleName}'");
                }
                return byName;
            }

            throw new InvalidOperationException("Provide scheduleId or scheduleName");
        }

        private string ResolveTargetPath(ViewSchedule schedule)
        {
            if (!string.IsNullOrWhiteSpace(_exportPath))
            {
                string path = Environment.ExpandEnvironmentVariables(_exportPath.Trim());
                if (!Path.HasExtension(path))
                {
                    path += ".csv";
                }
                return Path.GetFullPath(path);
            }

            string folder = Path.Combine(Path.GetTempPath(), "revit_mcp_exports");
            return Path.GetFullPath(Path.Combine(folder, SanitizeFileName(schedule.Name) + ".csv"));
        }

        private string ResolveDelimiter()
        {
            switch ((_delimiter ?? "tab").Trim().ToLowerInvariant())
            {
                case "comma":
                case ",":
                    return ",";
                case "semicolon":
                case ";":
                    return ";";
                case "space":
                    return " ";
                case "pipe":
                case "|":
                    return "|";
                default:
                    return "\t";
            }
        }

        private static string SanitizeFileName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string result = new string((name ?? "schedule")
                .Select(c => invalid.Contains(c) ? '_' : c)
                .ToArray())
                .Trim();
            return string.IsNullOrWhiteSpace(result) ? "schedule" : result;
        }
    }
}
