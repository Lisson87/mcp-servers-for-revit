using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Models.JsonRPC;
using RevitMCPSDK.API.Interfaces;
using revit_mcp_plugin.Configuration;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Core
{
    public class SocketService
    {
        private static SocketService _instance;
        private TcpListener _listener;
        private Thread _listenerThread;
        private bool _isRunning;
        private int _port = 8080;
        private string _token = string.Empty;
        private UIApplication _uiApp;
        private ICommandRegistry _commandRegistry;
        private ILogger _logger;
        private CommandExecutor _commandExecutor;
        private readonly ConcurrentDictionary<TcpClient, byte> _clients = new ConcurrentDictionary<TcpClient, byte>();

        private const int MaxMessageBytes = 8 * 1024 * 1024;
        private const string AuthMethod = "__auth";

        public static SocketService Instance
        {
            get
            {
                if(_instance == null)
                    _instance = new SocketService();
                return _instance;
            }
        }

        private SocketService()
        {
            _commandRegistry = new RevitCommandRegistry();
            _logger = new Logger();
        }

        public bool IsRunning => _isRunning;

        public int Port
        {
            get => _port;
            set => _port = value;
        }

        // 初始化
        // Initialization.
        public void Initialize(UIApplication uiApp)
        {
            _uiApp = uiApp;

            // 初始化事件管理器
            // Initialize ExternalEventManager
            ExternalEventManager.Instance.Initialize(uiApp, _logger);

            // 记录当前 Revit 版本
            // Get the current Revit version.
            var versionAdapter = new RevitMCPSDK.API.Utils.RevitVersionAdapter(_uiApp.Application);
            string currentVersion = versionAdapter.GetRevitVersion();
            _logger.Info("当前 Revit 版本: {0}\nCurrent Revit version: {0}", currentVersion);



            // 创建命令执行器
            // Create CommandExecutor
            _commandExecutor = new CommandExecutor(_commandRegistry, _logger);

            // 加载配置并注册命令
            // Load configuration and register commands.
            ConfigurationManager configManager = new ConfigurationManager(_logger);
            configManager.LoadConfiguration();
            

            //// 从配置中读取服务端口
            //// Read the service port and token from the shared user config.
            ServerConfig serverConfig = ServerConfig.LoadOrCreate(_logger);
            _port = serverConfig.Port;
            _token = serverConfig.Token;

            // 加载命令
            // Load command.
            CommandManager commandManager = new CommandManager(
                _commandRegistry, _logger, configManager, _uiApp);
            commandManager.LoadCommands();

            _logger.Info($"Socket service initialized on port {_port}");
        }

        public void Start()
        {
            if (_isRunning) return;

            try
            {
                // Loopback only: never expose the Revit API to the local network.
                _listener = new TcpListener(IPAddress.Loopback, _port);
                _listener.Start();

                _isRunning = true;
                _listenerThread = new Thread(ListenForClients)
                {
                    IsBackground = true
                };
                _listenerThread.Start();

                _logger.Info($"Socket service started on 127.0.0.1:{_port}");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                _listener = null;
                _logger.Error($"Failed to start socket service on port {_port}: {ex.Message}");
                throw;
            }
        }

        public void Stop()
        {
            if (!_isRunning) return;

            try
            {
                _isRunning = false;

                _listener?.Stop();
                _listener = null;

                foreach (TcpClient client in _clients.Keys)
                {
                    try { client.Close(); } catch { }
                }
                _clients.Clear();

                if(_listenerThread!=null && _listenerThread.IsAlive)
                {
                    _listenerThread.Join(1000);
                }
            }
            catch (Exception ex)
            {
                _logger.Warning("Failed to stop socket service: {0}", ex.Message);
            }
        }

        private void ListenForClients()
        {
            try
            {
                while (_isRunning)
                {
                    TcpClient client = _listener.AcceptTcpClient();

                    Thread clientThread = new Thread(HandleClientCommunication)
                    {
                        IsBackground = true
                    };
                    clientThread.Start(client);
                }
            }
            catch (SocketException ex)
            {
                if (_isRunning)
                {
                    _logger.Warning("Socket listener stopped: {0}", ex.Message);
                }
            }
            catch(Exception ex)
            {
                if (_isRunning)
                {
                    _logger.Error("Socket listener failed: {0}", ex.Message);
                }
            }
        }

        private void HandleClientCommunication(object clientObj)
        {
            TcpClient tcpClient = (TcpClient)clientObj;
            _clients.TryAdd(tcpClient, 0);

            try
            {
                using (NetworkStream stream = tcpClient.GetStream())
                {
                    byte[] buffer = new byte[8192];
                    MemoryStream pending = new MemoryStream();
                    bool authenticated = false;

                    while (_isRunning && tcpClient.Connected)
                    {
                        int bytesRead;

                        try
                        {
                            bytesRead = stream.Read(buffer, 0, buffer.Length);
                        }
                        catch (IOException)
                        {
                            break;
                        }
                        catch (ObjectDisposedException)
                        {
                            break;
                        }

                        if (bytesRead <= 0)
                        {
                            break;
                        }

                        for (int i = 0; i < bytesRead; i++)
                        {
                            byte current = buffer[i];

                            if (current == (byte)'\n')
                            {
                                string message = Encoding.UTF8.GetString(pending.ToArray()).TrimEnd('\r');
                                pending.SetLength(0);

                                if (message.Length == 0)
                                {
                                    continue;
                                }

                                if (!authenticated)
                                {
                                    string authResponse;
                                    authenticated = TryAuthenticate(message, out authResponse);
                                    WriteResponse(stream, authResponse);

                                    if (!authenticated)
                                    {
                                        return;
                                    }

                                    continue;
                                }

                                string response = ProcessJsonRPCRequest(message);
                                WriteResponse(stream, response);
                            }
                            else
                            {
                                pending.WriteByte(current);

                                if (pending.Length > MaxMessageBytes)
                                {
                                    _logger.Warning("Closing client: request exceeds {0} bytes", MaxMessageBytes);
                                    WriteResponse(stream, CreateErrorResponse(null, JsonRPCErrorCodes.InvalidRequest, "Request too large"));
                                    return;
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warning("Client connection failed: {0}", ex.Message);
            }
            finally
            {
                byte removed;
                _clients.TryRemove(tcpClient, out removed);
                try { tcpClient.Close(); } catch { }
            }
        }

        private static void WriteResponse(NetworkStream stream, string response)
        {
            byte[] responseData = Encoding.UTF8.GetBytes(response + "\n");
            stream.Write(responseData, 0, responseData.Length);
        }

        private bool TryAuthenticate(string message, out string response)
        {
            try
            {
                JObject request = JObject.Parse(message);
                string method = (string)request["method"];
                string token = (string)request["params"]?["token"];
                string id = (string)request["id"];

                if (!string.Equals(method, AuthMethod, StringComparison.Ordinal) ||
                    !FixedTimeEquals(token, _token))
                {
                    response = CreateErrorResponse(id, JsonRPCErrorCodes.InvalidRequest, "Authentication failed");
                    return false;
                }

                response = CreateSuccessResponse(id, new JObject { ["ok"] = true });
                return true;
            }
            catch (Exception)
            {
                response = CreateErrorResponse(null, JsonRPCErrorCodes.ParseError, "Invalid authentication request");
                return false;
            }
        }

        private static bool FixedTimeEquals(string left, string right)
        {
            if (left == null || right == null)
            {
                return false;
            }

            byte[] a = Encoding.UTF8.GetBytes(left);
            byte[] b = Encoding.UTF8.GetBytes(right);

            int diff = a.Length ^ b.Length;
            int length = Math.Min(a.Length, b.Length);

            for (int i = 0; i < length; i++)
            {
                diff |= a[i] ^ b[i];
            }

            return diff == 0;
        }

        private string ProcessJsonRPCRequest(string requestJson)
        {
            JsonRPCRequest request;

            try
            {
                // 解析JSON-RPC请求
                // Parse JSON-RPC requests.
                request = JsonConvert.DeserializeObject<JsonRPCRequest>(requestJson);

                // 验证请求格式是否有效
                // Verify that the request format is valid.
                if (request == null || !request.IsValid())
                {
                    return CreateErrorResponse(
                        null,
                        JsonRPCErrorCodes.InvalidRequest,
                        "Invalid JSON-RPC request"
                    );
                }

                // 查找命令
                // Search for the command in the registry.
                if (!_commandRegistry.TryGetCommand(request.Method, out var command))
                {
                    return CreateErrorResponse(request.Id, JsonRPCErrorCodes.MethodNotFound,
                        $"Method '{request.Method}' not found");
                }

                // 执行命令
                // Execute command.
                try
                {                
                    object result = command.Execute(request.GetParamsObject(), request.Id);

                    return CreateSuccessResponse(request.Id, result);
                }
                catch (Exception ex)
                {
                    return CreateErrorResponse(request.Id, JsonRPCErrorCodes.InternalError, ex.Message);
                }
            }
            catch (JsonException)
            {
                // JSON解析错误
                // JSON parsing error.
                return CreateErrorResponse(
                    null,
                    JsonRPCErrorCodes.ParseError,
                    "Invalid JSON"
                );
            }
            catch (Exception ex)
            {
                // 处理请求时的其他错误
                // Catch other errors produced when processing requests.
                return CreateErrorResponse(
                    null,
                    JsonRPCErrorCodes.InternalError,
                    $"Internal error: {ex.Message}"
                );
            }
        }

        private string CreateSuccessResponse(string id, object result)
        {
            var response = new JsonRPCSuccessResponse
            {
                Id = id,
                Result = result is JToken jToken ? jToken : JToken.FromObject(result)
            };

            return response.ToJson();
        }

        private string CreateErrorResponse(string id, int code, string message, object data = null)
        {
            var response = new JsonRPCErrorResponse
            {
                Id = id,
                Error = new JsonRPCError
                {
                    Code = code,
                    Message = message,
                    Data = data != null ? JToken.FromObject(data) : null
                }
            };

            return response.ToJson();
        }
    }
}
