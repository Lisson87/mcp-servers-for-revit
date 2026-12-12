using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Base;
using RevitMCPCommandSet.Services.Architecture;

namespace RevitMCPCommandSet.Commands.Architecture
{
    /// <summary>
    /// Command to draw a whole floor in one call.
    /// </summary>
    public class DrawLevelCommand : ExternalEventCommandBase
    {
        private DrawLevelEventHandler _handler => (DrawLevelEventHandler)Handler;

        public override string CommandName => "draw_level";

        public DrawLevelCommand(UIApplication uiApp)
            : base(new DrawLevelEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                if (parameters["levelName"] == null && parameters["level"] == null)
                {
                    throw new ArgumentException("Missing required parameter: levelName");
                }

                _handler.SetParameters(parameters);

                if (!RaiseAndWaitForCompletion(300000))
                {
                    throw new TimeoutException("draw_level timed out");
                }

                return _handler.Result;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to draw level: {ex.Message}", ex);
            }
        }
    }
}
