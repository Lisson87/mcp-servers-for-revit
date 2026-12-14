using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPCommandSet.Utils;
using ElementIdExtensions = RevitMCPCommandSet.Utils.ElementIdExtensions;
using RevitMCPSDK.API.Base;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Commands.Access
{
    public class BatchExportCommand : ExternalEventCommandBase
    {
        private BatchExportEventHandler _handler =>
            (BatchExportEventHandler)base.Handler;

        public override string CommandName => "batch_export";

        public BatchExportCommand(UIApplication uiApp)
            : base(new BatchExportEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<string>("format") ?? "pdf",
                    parameters["sheetIds"]?.ToObject<List<long>>(),
                    parameters["viewIds"]?.ToObject<List<long>>(),
                    parameters.Value<string>("outputDirectory"),
                    parameters.Value<string>("name") ?? "Export",
                    parameters.Value<string>("paperSize") ?? "A4",
                    parameters.Value<bool?>("dryRun") ?? false);

                if (!RaiseAndWaitForCompletion(300000))
                {
                    throw new TimeoutException("batch_export timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to export: {ex.Message}", ex);
            }
        }
    }

    public class BatchExportEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private string _format = "pdf";
        private List<long> _sheetIds;
        private List<long> _viewIds;
        private string _outputDirectory;
        private string _name = "Export";
        private string _paperSize = "A4";
        private bool _dryRun;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(
            string format,
            List<long> sheetIds,
            List<long> viewIds,
            string outputDirectory,
            string name,
            string paperSize,
            bool dryRun)
        {
            _format = (format ?? "pdf").Trim().ToLowerInvariant();
            _sheetIds = sheetIds ?? new List<long>();
            _viewIds = viewIds ?? new List<long>();
            _outputDirectory = outputDirectory;
            _name = string.IsNullOrWhiteSpace(name) ? "Export" : name;
            _paperSize = paperSize ?? "A4";
            _dryRun = dryRun;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "batch_export";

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

            if (_format != "pdf" && _format != "dwg" && _format != "dxf")
            {
                throw new ArgumentException("format must be pdf, dwg or dxf");
            }

            List<ElementId> viewIds = ResolveViews(doc);

            string directory = string.IsNullOrWhiteSpace(_outputDirectory)
                ? Path.Combine(Path.GetTempPath(), "revit-export-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"))
                : _outputDirectory;

            if (_dryRun)
            {
                return new Dictionary<string, object>
                {
                    { "ok", true },
                    { "dryRun", true },
                    { "format", _format },
                    { "directory", directory },
                    { "views", viewIds.Count },
                    { "ms", stopwatch.ElapsedMilliseconds },
                };
            }

            Directory.CreateDirectory(directory);
            DateTime started = DateTime.Now;

            switch (_format)
            {
                case "pdf":
                    ExportPdf(doc, directory, viewIds);
                    break;
                case "dwg":
                    ExportDwg(doc, directory, viewIds);
                    break;
                case "dxf":
                    ExportDxf(doc, directory, viewIds);
                    break;
            }

            string extension = "." + _format;
            List<string> files = Directory
                .GetFiles(directory)
                .Where(f => f.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                .Where(f => File.GetLastWriteTime(f) >= started.AddSeconds(-1))
                .OrderBy(f => f)
                .ToList();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "format", _format },
                { "directory", directory },
                { "count", files.Count },
                { "files", files.Take(100).Select(Path.GetFileName).ToList() },
                { "truncated", files.Count > 100 },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private List<ElementId> ResolveViews(Document doc)
        {
            var ids = new List<ElementId>();

            if (_sheetIds.Count > 0)
            {
                ids.AddRange(_sheetIds.Select(ElementIdExtensions.FromValue));
            }
            else if (_viewIds.Count > 0)
            {
                ids.AddRange(_viewIds.Select(ElementIdExtensions.FromValue));
            }
            else
            {
                ids.AddRange(new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .Where(s => !s.IsPlaceholder)
                    .Select(s => s.Id));
            }

            if (ids.Count == 0)
            {
                throw new InvalidOperationException("no sheets or views to export");
            }

            return ids;
        }

        private void ExportPdf(Document doc, string directory, List<ElementId> viewIds)
        {
#if REVIT2022_OR_GREATER
            var options = new PDFExportOptions
            {
                Combine = false,
                FileName = _name,
            };

            switch (_paperSize.ToUpperInvariant())
            {
                case "A3": options.PaperFormat = ExportPaperFormat.ISO_A3; break;
                case "A2": options.PaperFormat = ExportPaperFormat.ISO_A2; break;
                case "A1": options.PaperFormat = ExportPaperFormat.ISO_A1; break;
                case "A0": options.PaperFormat = ExportPaperFormat.ISO_A0; break;
                case "LETTER": options.PaperFormat = ExportPaperFormat.ANSI_A; break;
                case "TABLOID": options.PaperFormat = ExportPaperFormat.ANSI_B; break;
                default: options.PaperFormat = ExportPaperFormat.ISO_A4; break;
            }

            doc.Export(directory, viewIds, options);
#else
            throw new NotSupportedException("PDF export requires Revit 2022 or newer");
#endif
        }

        private void ExportDwg(Document doc, string directory, List<ElementId> viewIds)
        {
            var options = new DWGExportOptions
            {
                MergedViews = true,
                FileVersion = ACADVersion.R2018,
            };

            doc.Export(directory, _name, viewIds, options);
        }

        private void ExportDxf(Document doc, string directory, List<ElementId> viewIds)
        {
            var options = new DXFExportOptions
            {
                FileVersion = ACADVersion.R2018,
            };

            doc.Export(directory, _name, viewIds, options);
        }
    }
}
