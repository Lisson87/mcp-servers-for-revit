using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Base;
using RevitMCPCommandSet.Services.Architecture;

namespace RevitMCPCommandSet.Commands.Architecture
{
    /// <summary>
    /// Command to place a batch of doors and windows into existing walls.
    /// </summary>
    public class PlaceOpeningsBatchCommand : ExternalEventCommandBase
    {
        private PlaceOpeningsBatchEventHandler _handler => (PlaceOpeningsBatchEventHandler)Handler;

        public override string CommandName => "place_openings_batch";

        public PlaceOpeningsBatchCommand(UIApplication uiApp)
            : base(new PlaceOpeningsBatchEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                if (parameters["openings"] == null)
                {
                    throw new ArgumentException("Missing required parameter: openings");
                }

                _handler.SetParameters(parameters);

                if (!RaiseAndWaitForCompletion(180000))
                {
                    throw new TimeoutException("place_openings_batch timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to place openings: {ex.Message}", ex);
            }
        }
    }
}
