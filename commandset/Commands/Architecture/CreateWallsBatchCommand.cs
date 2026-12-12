using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Base;
using RevitMCPCommandSet.Services.Architecture;

namespace RevitMCPCommandSet.Commands.Architecture
{
    /// <summary>
    /// Command to create a batch of walls from a compact payload.
    /// </summary>
    public class CreateWallsBatchCommand : ExternalEventCommandBase
    {
        private CreateWallsBatchEventHandler _handler => (CreateWallsBatchEventHandler)Handler;

        public override string CommandName => "create_walls_batch";

        public CreateWallsBatchCommand(UIApplication uiApp)
            : base(new CreateWallsBatchEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                if (parameters["walls"] == null)
                {
                    throw new ArgumentException("Missing required parameter: walls");
                }

                _handler.SetParameters(parameters);

                if (!RaiseAndWaitForCompletion(180000))
                {
                    throw new TimeoutException("create_walls_batch timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to create walls: {ex.Message}", ex);
            }
        }
    }
}
