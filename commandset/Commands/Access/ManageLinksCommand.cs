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
    public class ManageLinksCommand : ExternalEventCommandBase
    {
        private ManageLinksEventHandler _handler => (ManageLinksEventHandler)base.Handler;

        public override string CommandName => "manage_links";

        public ManageLinksCommand(UIApplication uiApp)
            : base(new ManageLinksEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<string>("action") ?? "list",
                    parameters.Value<int?>("linkId"));

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("manage_links timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to manage links: {ex.Message}", ex);
            }
        }
    }

    public class ManageLinksEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private string _action = "list";
        private int? _linkId;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(string action, int? linkId)
        {
            _action = (action ?? "list").Trim().ToLowerInvariant();
            _linkId = linkId;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "manage_links";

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
                case "list":
                    return ListLinks(doc, stopwatch);
                case "reload":
                    return ReloadLink(doc, stopwatch);
                case "unload":
                    return UnloadLink(doc, stopwatch);
                default:
                    throw new InvalidOperationException($"Unknown action '{_action}'. Use list, reload or unload.");
            }
        }

        private object ListLinks(Document doc, Stopwatch stopwatch)
        {
            List<RevitLinkInstance> instances = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .ToList();

            var links = new List<Dictionary<string, object>>();
            foreach (RevitLinkType type in new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkType))
                .Cast<RevitLinkType>())
            {
                string path = "";
                string status = "Unknown";
                try
                {
                    ExternalFileReference reference = type.GetExternalFileReference();
                    if (reference != null)
                    {
                        path = ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetAbsolutePath());
                        status = reference.GetLinkedFileStatus().ToString();
                    }
                }
                catch
                {
                }

                List<RevitLinkInstance> typeInstances = instances
                    .Where(i => i.GetTypeId() == type.Id)
                    .ToList();

                links.Add(new Dictionary<string, object>
                {
                    { "linkTypeId", type.Id.GetValue() },
                    { "name", type.Name ?? "" },
                    { "path", path },
                    { "status", status },
                    { "isLoaded", RevitLinkType.IsLoaded(doc, type.Id) },
                    { "instanceCount", typeInstances.Count },
                    { "instances", typeInstances.Select(i => new Dictionary<string, object>
                        {
                            { "id", i.Id.GetValue() },
                            { "name", i.Name ?? "" },
                        }).ToList() },
                });
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "action", "list" },
                { "count", links.Count },
                { "links", links },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private object ReloadLink(Document doc, Stopwatch stopwatch)
        {
            RevitLinkType type = RequireLinkType(doc);
            var loadResult = type.Reload();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "action", "reload" },
                { "linkTypeId", type.Id.GetValue() },
                { "name", type.Name ?? "" },
                { "result", loadResult?.LoadResult.ToString() ?? "" },
                { "isLoaded", RevitLinkType.IsLoaded(doc, type.Id) },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private object UnloadLink(Document doc, Stopwatch stopwatch)
        {
            if (!doc.IsWorkshared)
            {
                throw new InvalidOperationException("Links can only be unloaded in a workshared project");
            }

            RevitLinkType type = RequireLinkType(doc);
            type.Unload(null);

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "action", "unload" },
                { "linkTypeId", type.Id.GetValue() },
                { "name", type.Name ?? "" },
                { "isLoaded", RevitLinkType.IsLoaded(doc, type.Id) },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private RevitLinkType RequireLinkType(Document doc)
        {
            if (!_linkId.HasValue || _linkId.Value <= 0)
            {
                throw new InvalidOperationException($"linkId is required for action '{_action}'");
            }

            Element element = doc.GetElement(ElementIdExtensions.FromValue(_linkId.Value));
            RevitLinkType type = element as RevitLinkType;
            if (type == null)
            {
                throw new InvalidOperationException($"Revit link type {_linkId.Value} not found");
            }

            return type;
        }
    }
}
