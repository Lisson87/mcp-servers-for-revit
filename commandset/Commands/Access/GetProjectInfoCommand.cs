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

namespace RevitMCPCommandSet.Commands.Access
{
    public class GetProjectInfoCommand : ExternalEventCommandBase
    {
        private GetProjectInfoEventHandler _handler => (GetProjectInfoEventHandler)base.Handler;

        public override string CommandName => "get_project_info";

        public GetProjectInfoCommand(UIApplication uiApp)
            : base(new GetProjectInfoEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<bool?>("includePhases") ?? true,
                    parameters.Value<bool?>("includeWorksets") ?? true,
                    parameters.Value<bool?>("includeLinks") ?? true,
                    parameters.Value<bool?>("includeLevels") ?? true,
                    parameters.Value<bool?>("compact") ?? false);

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("get_project_info timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to get project info: {ex.Message}", ex);
            }
        }
    }

    public class GetProjectInfoEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private bool _includePhases = true;
        private bool _includeWorksets = true;
        private bool _includeLinks = true;
        private bool _includeLevels = true;
        private bool _compact;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(bool phases, bool worksets, bool links, bool levels, bool compact)
        {
            _includePhases = phases;
            _includeWorksets = worksets;
            _includeLinks = links;
            _includeLevels = levels;
            _compact = compact;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "get_project_info";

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

            ProjectInfo info = doc.ProjectInformation;
            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "projectName", info?.Name ?? "" },
                { "projectNumber", info?.Number ?? "" },
                { "projectAddress", info?.Address ?? "" },
                { "buildingName", info?.BuildingName ?? "" },
                { "author", info?.Author ?? "" },
                { "organization", info?.OrganizationName ?? "" },
                { "status", info?.Status ?? "" },
                { "filePath", doc.PathName ?? "" },
                { "isWorkshared", doc.IsWorkshared },
            };

            if (_includePhases)
            {
                var phases = doc.Phases
                    .Cast<Phase>()
                    .Select(p => new Dictionary<string, object>
                    {
                        { "id", p.Id.GetValue() },
                        { "name", p.Name },
                    })
                    .ToList();

                if (_compact)
                {
                    result["phaseCount"] = phases.Count;
                }
                else
                {
                    result["phases"] = phases;
                }
            }

            if (_includeWorksets && doc.IsWorkshared)
            {
                var worksets = new FilteredWorksetCollector(doc)
                    .OfKind(WorksetKind.UserWorkset)
                    .Select(w => new Dictionary<string, object>
                    {
                        { "id", w.Id.IntegerValue },
                        { "name", w.Name },
                        { "isOpen", w.IsOpen },
                        { "isEditable", w.IsEditable },
                    })
                    .ToList();

                if (_compact)
                {
                    result["worksetCount"] = worksets.Count;
                }
                else
                {
                    result["worksets"] = worksets;
                }
            }

            if (_includeLinks)
            {
                var links = new List<object>();
                foreach (RevitLinkInstance link in new FilteredElementCollector(doc)
                    .OfClass(typeof(RevitLinkInstance))
                    .Cast<RevitLinkInstance>())
                {
                    RevitLinkType type = doc.GetElement(link.GetTypeId()) as RevitLinkType;
                    links.Add(new Dictionary<string, object>
                    {
                        { "id", link.Id.GetValue() },
                        { "name", link.Name },
                        { "isLoaded", type != null && RevitLinkType.IsLoaded(doc, type.Id) },
                        { "path", GetLinkPath(type) },
                    });
                }

                if (_compact)
                {
                    result["linkCount"] = links.Count;
                }
                else
                {
                    result["links"] = links;
                }
            }

            if (_includeLevels)
            {
                var levels = new FilteredElementCollector(doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .OrderBy(l => l.Elevation)
                    .Select(l => new Dictionary<string, object>
                    {
                        { "id", l.Id.GetValue() },
                        { "name", l.Name },
                        { "elevationMm", Math.Round(l.Elevation * 304.8) },
                    })
                    .ToList();

                if (_compact)
                {
                    result["levelCount"] = levels.Count;
                }
                else
                {
                    result["levels"] = levels;
                }
            }

            result["ms"] = stopwatch.ElapsedMilliseconds;
            return result;
        }

        private static string GetLinkPath(RevitLinkType type)
        {
            if (type == null)
            {
                return "";
            }

            try
            {
                ExternalFileReference reference = type.GetExternalFileReference();
                if (reference == null)
                {
                    return "";
                }

                return ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetAbsolutePath());
            }
            catch
            {
                return "";
            }
        }
    }
}
