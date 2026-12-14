using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    public class GetWarningsCommand : ExternalEventCommandBase
    {
        private GetWarningsEventHandler _handler =>
            (GetWarningsEventHandler)base.Handler;

        public override string CommandName => "get_warnings";

        public GetWarningsCommand(UIApplication uiApp)
            : base(new GetWarningsEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<int?>("maxWarnings") ?? 100,
                    parameters.Value<string>("filter"));

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("get_warnings timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to get warnings: {ex.Message}", ex);
            }
        }
    }

    public class GetWarningsEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private int _maxWarnings = 100;
        private string _filter;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(int maxWarnings, string filter)
        {
            _maxWarnings = Math.Min(Math.Max(maxWarnings, 1), 1000);
            _filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "get_warnings";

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

            IList<FailureMessage> warnings = doc.GetWarnings();
            var groups = new Dictionary<string, WarningGroup>(StringComparer.Ordinal);
            var bySeverity = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                { "Warning", 0 },
                { "Error", 0 },
            };

            foreach (FailureMessage warning in warnings)
            {
                string description = warning.GetDescriptionText() ?? "";
                if (_filter != null &&
                    description.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                string severity = warning.GetSeverity().ToString();
                bySeverity[severity] = bySeverity.TryGetValue(severity, out int count) ? count + 1 : 1;

                string key = severity + "|" + description;
                if (!groups.TryGetValue(key, out WarningGroup group))
                {
                    group = new WarningGroup { Severity = severity, Message = description };
                    groups[key] = group;
                }

                group.Count += 1;
                if (group.ElementIds.Count < 5)
                {
                    var failing = warning.GetFailingElements();
                    if (failing != null)
                    {
                        foreach (ElementId id in failing)
                        {
                            if (group.ElementIds.Count >= 5)
                            {
                                break;
                            }

                            long value = id.GetValue();
                            if (!group.ElementIds.Contains(value))
                            {
                                group.ElementIds.Add(value);
                            }
                        }
                    }
                }
            }

            var resultGroups = groups.Values
                .OrderByDescending(g => g.Count)
                .Take(_maxWarnings)
                .Select(g => new Dictionary<string, object>
                {
                    { "severity", g.Severity },
                    { "message", g.Message },
                    { "count", g.Count },
                    { "ids", g.ElementIds },
                })
                .ToList();

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "total", warnings.Count },
                { "returned", resultGroups.Count },
                { "truncated", groups.Count > _maxWarnings },
                { "bySeverity", bySeverity },
                { "groups", resultGroups },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }

        private class WarningGroup
        {
            public string Severity { get; set; }
            public string Message { get; set; }
            public int Count { get; set; }
            public List<long> ElementIds { get; } = new List<long>();
        }
    }
}
