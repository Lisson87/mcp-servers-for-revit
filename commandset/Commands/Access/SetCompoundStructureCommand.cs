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
    public class SetCompoundStructureCommand : ExternalEventCommandBase
    {
        private SetCompoundStructureEventHandler _handler => (SetCompoundStructureEventHandler)base.Handler;

        public override string CommandName => "set_compound_structure";

        public SetCompoundStructureCommand(UIApplication uiApp)
            : base(new SetCompoundStructureEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<int?>("typeId"),
                    parameters.Value<string>("typeName"),
                    parameters.Value<string>("category"),
                    parameters.Value<string>("duplicateAsName"),
                    parameters["layers"] as JArray);

                if (!RaiseAndWaitForCompletion(120000))
                {
                    throw new TimeoutException("set_compound_structure timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to set compound structure: {ex.Message}", ex);
            }
        }
    }

    public class SetCompoundStructureEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private int? _typeId;
        private string _typeName;
        private string _category;
        private string _duplicateAsName;
        private JArray _layers;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(int? typeId, string typeName, string category, string duplicateAsName, JArray layers)
        {
            _typeId = typeId;
            _typeName = typeName;
            _category = category;
            _duplicateAsName = duplicateAsName;
            _layers = layers;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "set_compound_structure";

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

            if (_layers == null || _layers.Count == 0)
            {
                throw new InvalidOperationException("layers must contain at least one layer");
            }
            if (_layers.Count > 20)
            {
                throw new InvalidOperationException("A compound structure supports at most 20 layers");
            }

            HostObjAttributes hostType = CompoundStructureSupport.ResolveType(doc, _typeId, _typeName, _category);
            string sourceTypeName = hostType.Name;
            CompoundStructure structure = hostType.GetCompoundStructure();
            if (structure == null)
            {
                throw new InvalidOperationException($"Type '{hostType.Name}' has no compound structure");
            }

            var materialLookup = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
            foreach (Material material in new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>())
            {
                materialLookup[material.Name] = material.Id;
            }

            var newLayers = new List<CompoundStructureLayer>();
            foreach (JToken token in _layers)
            {
                string functionName = token.Value<string>("function");
                if (!Enum.TryParse(functionName, true, out MaterialFunctionAssignment function))
                {
                    throw new InvalidOperationException($"Invalid layer function '{functionName}'");
                }

                double widthMm = token.Value<double?>("widthMm") ?? 0;
                if (widthMm < 0)
                {
                    throw new InvalidOperationException("Layer width cannot be negative");
                }
                if (function != MaterialFunctionAssignment.Membrane && widthMm <= 0)
                {
                    throw new InvalidOperationException("Non-membrane layers must have widthMm greater than zero");
                }

                double widthFeet = function == MaterialFunctionAssignment.Membrane ? 0 : widthMm / 304.8;
                ElementId materialId = ElementId.InvalidElementId;

                int? materialIdValue = token.Value<int?>("materialId");
                if (materialIdValue.HasValue && materialIdValue.Value > 0)
                {
                    materialId = ElementIdExtensions.FromValue(materialIdValue.Value);
                    if (!(doc.GetElement(materialId) is Material))
                    {
                        throw new InvalidOperationException($"Element {materialIdValue.Value} is not a material");
                    }
                }
                else
                {
                    string materialName = token.Value<string>("materialName");
                    if (!string.IsNullOrWhiteSpace(materialName))
                    {
                        if (!materialLookup.TryGetValue(materialName.Trim(), out materialId))
                        {
                            throw new InvalidOperationException($"Material '{materialName}' not found");
                        }
                    }
                }

                var layer = new CompoundStructureLayer(widthFeet, function, materialId);
                layer.LayerCapFlag = token.Value<bool?>("wraps") ?? false;
                newLayers.Add(layer);
            }

            using (Transaction transaction = new Transaction(doc, "Set compound structure"))
            {
                transaction.Start();
                try
                {
                    if (!string.IsNullOrWhiteSpace(_duplicateAsName))
                    {
                        hostType = hostType.Duplicate(_duplicateAsName.Trim()) as HostObjAttributes;
                        if (hostType == null)
                        {
                            throw new InvalidOperationException("Type could not be duplicated");
                        }
                        structure = hostType.GetCompoundStructure();
                        if (structure == null)
                        {
                            throw new InvalidOperationException("Duplicated type has no compound structure");
                        }
                    }

                    structure.SetLayers(newLayers);
                    hostType.SetCompoundStructure(structure);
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

            CompoundStructure finalStructure = hostType.GetCompoundStructure();
            var appliedLayers = new List<Dictionary<string, object>>();
            double totalWidthMm = 0;

            if (finalStructure != null)
            {
                totalWidthMm = finalStructure.GetWidth() * 304.8;
                appliedLayers = finalStructure.GetLayers()
                    .Select((layer, index) => new Dictionary<string, object>
                    {
                        { "index", index },
                        { "function", layer.Function.ToString() },
                        { "widthMm", Math.Round(layer.Width * 304.8, 2) },
                        { "materialId", layer.MaterialId.GetValue() },
                        { "materialName", CompoundStructureSupport.MaterialName(doc, layer.MaterialId) },
                        { "wraps", layer.LayerCapFlag },
                    })
                    .ToList();
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "typeId", hostType.Id.GetValue() },
                { "typeName", hostType.Name ?? "" },
                { "sourceTypeName", sourceTypeName },
                { "duplicated", !string.IsNullOrWhiteSpace(_duplicateAsName) },
                { "layerCount", appliedLayers.Count },
                { "totalWidthMm", Math.Round(totalWidthMm, 2) },
                { "layers", appliedLayers },
                { "ms", stopwatch.ElapsedMilliseconds },
            };
        }
    }
}
