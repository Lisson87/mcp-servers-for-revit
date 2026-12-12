using Newtonsoft.Json;
using RevitMCPSDK.API.Interfaces;
using System;
using System.IO;
using System.Security.Cryptography;

namespace revit_mcp_plugin.Configuration
{
    /// <summary>
    /// Per-user server settings shared with the MCP server.
    /// Stored in %APPDATA%\revit_mcp_plugin\config.json so that the
    /// plugin and the Node server read the same port and access token.
    /// </summary>
    public class ServerConfig
    {
        [JsonProperty("port")]
        public int Port { get; set; } = 8080;

        [JsonProperty("token")]
        public string Token { get; set; } = string.Empty;

        [JsonProperty("timeoutSeconds")]
        public int TimeoutSeconds { get; set; } = 300;


        public static string GetConfigPath()
        {
            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "revit_mcp_plugin");

            Directory.CreateDirectory(directory);
            return Path.Combine(directory, "config.json");
        }

        public static ServerConfig LoadOrCreate(ILogger logger = null)
        {
            string path = GetConfigPath();
            ServerConfig config = null;

            try
            {
                if (File.Exists(path))
                {
                    config = JsonConvert.DeserializeObject<ServerConfig>(File.ReadAllText(path));
                }
            }
            catch (Exception ex)
            {
                logger?.Warning("Failed to read server config: {0}", ex.Message);
            }

            if (config == null)
            {
                config = new ServerConfig();
            }

            bool changed = false;

            if (config.Port <= 0 || config.Port > 65535)
            {
                config.Port = 8080;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(config.Token))
            {
                config.Token = GenerateToken();
                changed = true;
            }

            if (config.TimeoutSeconds < 5 || config.TimeoutSeconds > 3600)
            {
                config.TimeoutSeconds = 300;
                changed = true;
            }


            if (changed)
            {
                try
                {
                    File.WriteAllText(path, JsonConvert.SerializeObject(config, Formatting.Indented));
                }
                catch (Exception ex)
                {
                    logger?.Error("Failed to write server config: {0}", ex.Message);
                }
            }

            return config;
        }

        private static string GenerateToken()
        {
            byte[] bytes = new byte[32];

            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }

            return BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
        }
    }
}

