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

namespace RevitMCPCommandSet.Commands.Access
{
    public class GetCompoundStructureCommand : ExternalEventCommandBase
    {
        private GetCompoundStructureEventHandler _handler => (GetCompoundStructureEventHandler)base.Handler;

        public override string CommandName => "get_compound_structure";

        public GetCompoundStructureCommand(UIApplication uiApp)
            : base(new GetCompoundStructureEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.SetParameters(
                    parameters.Value<int?>("typeId"),
                    parameters.Value<string>("typeName"),
                    parameters.Value<string>("category"));

                if (!RaiseAndWaitForCompletion(60000))
                {
                    throw new TimeoutException("get_compound_structure timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to get compound structure: {ex.Message}", ex);
            }
        }
    }

    public class GetCompoundStructureEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        private int? _typeId;
        private string _typeName;
        private string _category;

        public object Result { get; private set; }
        public bool TaskCompleted { get; private set; }

        public void SetParameters(int? typeId, string typeName, string category)
        {
            _typeId = typeId;
            _typeName = typeName;
            _category = category;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public string GetName() => "get_compound_structure";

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

            HostObjAttributes hostType = CompoundStructureSupport.ResolveType(doc, _typeId, _typeName, _category);
            CompoundStructure structure = hostType.GetCompoundStructure();

            var result = new Dictionary<string, object>
            {
                { "ok", true },
                { "typeId", hostType.Id.GetValue() },
                { "typeName", hostType.Name ?? "" },
                { "category", hostType.Category?.Name ?? "" },
                { "hasCompoundStructure", structure != null },
                { "ms", stopwatch.ElapsedMilliseconds },
            };

            if (structure == null)
            {
                return result;
            }

            result["totalWidthMm"] = Math.Round(structure.GetWidth() * 304.8, 2);
            result["layerCount"] = structure.LayerCount;
            result["firstCoreLayerIndex"] = structure.GetFirstCoreLayerIndex();
            result["lastCoreLayerIndex"] = structure.GetLastCoreLayerIndex();
            result["isVerticallyCompound"] = structure.IsVerticallyCompound;
            result["variableLayerIndex"] = structure.VariableLayerIndex;
            result["structuralMaterialIndex"] = structure.StructuralMaterialIndex;
            result["openingWrapping"] = structure.OpeningWrapping.ToString();
            result["endCap"] = structure.EndCap.ToString();
            result["layers"] = structure.GetLayers()
                .Select((layer, index) => new Dictionary<string, object>
                {
                    { "index", index },
                    { "function", CompoundStructureSupport.LayerFunction(layer) },
                    { "widthMm", Math.Round(layer.Width * 304.8, 2) },
                    { "materialId", layer.MaterialId.GetValue() },
                    { "materialName", CompoundStructureSupport.MaterialName(doc, layer.MaterialId) },
                    { "wraps", layer.LayerCapFlag },
                })
                .ToList();

            return result;
        }
    }
}
