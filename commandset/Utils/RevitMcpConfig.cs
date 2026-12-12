using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace RevitMCPCommandSet.Utils
{
    /// <summary>
    /// Reads the shared plugin/server settings written by the Revit plugin.
    /// </summary>
    public static class RevitMcpConfig
    {
        public static int GetTimeoutSeconds(int fallback = 300)
        {
            try
            {
                string path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "revit_mcp_plugin",
                    "config.json");

                if (!File.Exists(path))
                {
                    return fallback;
                }

                JObject config = JObject.Parse(File.ReadAllText(path));
                int seconds = config.Value<int?>("timeoutSeconds") ?? fallback;
                return Math.Min(Math.Max(seconds, 5), 3600);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
