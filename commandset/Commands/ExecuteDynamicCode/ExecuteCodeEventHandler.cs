using System.IO;
using System.Reflection;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Interfaces;

namespace RevitMCPCommandSet.Commands.ExecuteDynamicCode
{
    /// <summary>
    /// 处理代码执行的外部事件处理器
    /// </summary>
    public class ExecuteCodeEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        public const string TransactionModeAuto = "auto";
        public const string TransactionModeNone = "none";

        // Результат возвращается как объект: двойное кодирование (JSON-строка
        // внутри JSON) удваивало экранирование и раздувало ответ.
        private const int MaxResultChars = 2_000_000;

        private static readonly JsonSerializer ResultSerializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            NullValueHandling = NullValueHandling.Ignore,
            MaxDepth = 64,
        });

        // Compiling every snippet costs hundreds of milliseconds: references are
        // collected once and compiled assemblies are reused by code hash.
        private const int MaxCachedAssemblies = 64;

        private static readonly object ReferencesLock = new object();
        private static readonly ConcurrentDictionary<string, Lazy<byte[]>> AssemblyCache =
            new ConcurrentDictionary<string, Lazy<byte[]>>(StringComparer.Ordinal);

        private static MetadataReference[] _references;

        // 代码执行参数
        private string _generatedCode;
        private object[] _executionParameters;
        private string _transactionMode = TransactionModeAuto;

        // 执行结果信息
        public ExecutionResultInfo ResultInfo { get; private set; }

        // 状态同步对象
        public bool TaskCompleted { get; private set; }
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        // 设置要执行的代码和参数
        public void SetExecutionParameters(string code, object[] parameters = null, string transactionMode = TransactionModeAuto)
        {
            _generatedCode = code;
            _executionParameters = parameters ?? Array.Empty<object>();
            _transactionMode = transactionMode == TransactionModeNone ? TransactionModeNone : TransactionModeAuto;
            TaskCompleted = false;
            _resetEvent.Reset();
        }

        // 等待执行完成 - IWaitableExternalEventHandler接口实现
        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
            return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        public void Execute(UIApplication app)
        {
            try
            {
                var doc = app.ActiveUIDocument.Document;
                ResultInfo = new ExecutionResultInfo();

                object result;
                if (_transactionMode == TransactionModeNone)
                {
                    result = CompileAndExecuteCode(
                        code: _generatedCode,
                        doc: doc,
                        parameters: _executionParameters
                    );
                }
                else
                {
                    using (var transaction = new Transaction(doc, "执行AI代码"))
                    {
                        transaction.Start();

                        result = CompileAndExecuteCode(
                            code: _generatedCode,
                            doc: doc,
                            parameters: _executionParameters
                        );

                        transaction.Commit();
                    }
                }

                ResultInfo.Success = true;
                ResultInfo.Result = ToSerializableResult(result);
            }
            catch (Exception ex)
            {
                ResultInfo.Success = false;
                ResultInfo.ErrorMessage = $"执行失败: {ex.Message}";
            }
            finally
            {
                TaskCompleted = true;
                _resetEvent.Set();
            }
        }

        private static object ToSerializableResult(object result)
        {
            if (result == null)
            {
                return null;
            }

            if (result is JToken token)
            {
                return token;
            }

            // Код часто возвращает уже сериализованную строку — разворачиваем её,
            // чтобы ответ не содержал JSON внутри JSON.
            if (result is string text)
            {
                string trimmed = text.TrimStart();
                if (trimmed.Length > 1 && (trimmed[0] == '{' || trimmed[0] == '['))
                {
                    try
                    {
                        return JToken.Parse(text);
                    }
                    catch (JsonException)
                    {
                        return text;
                    }
                }
                return text;
            }

            if (result is IConvertible)
            {
                return result;
            }

            JToken serialized;
            try
            {
                serialized = JToken.FromObject(result, ResultSerializer);
            }
            catch (Exception)
            {
                return result.ToString();
            }

            string compact = serialized.ToString(Formatting.None);
            if (compact.Length > MaxResultChars)
            {
                return new JObject
                {
                    ["truncated"] = true,
                    ["chars"] = compact.Length,
                    ["hint"] = "return fewer fields or use summary output",
                };
            }

            return serialized;
        }

        private object CompileAndExecuteCode(string code, Document doc, object[] parameters)
        {
            // 包装代码以规范入口点
            var wrappedCode = $@"
using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System.Collections.Generic;

namespace AIGeneratedCode
{{
    public static class CodeExecutor
    {{
        public static object Execute(Document document, object[] parameters)
        {{
            // 用户代码入口
            {code}
        }}
    }}
}}";

            var assembly = Assembly.Load(GetOrCompileBytes(wrappedCode));
            var executorType = assembly.GetType("AIGeneratedCode.CodeExecutor");
            var executeMethod = executorType.GetMethod("Execute");

            return executeMethod.Invoke(null, new object[] { doc, parameters });
        }

        private static byte[] GetOrCompileBytes(string wrappedCode)
        {
            if (AssemblyCache.Count > MaxCachedAssemblies)
            {
                AssemblyCache.Clear();
            }

            string key = ComputeHash(wrappedCode);
            Lazy<byte[]> lazy = AssemblyCache.GetOrAdd(
                key,
                _ => new Lazy<byte[]>(() => CompileAssembly(wrappedCode)));

            return lazy.Value;
        }

        private static byte[] CompileAssembly(string wrappedCode)
        {
            var syntaxTree = CSharpSyntaxTree.ParseText(wrappedCode);

            var compilation = CSharpCompilation.Create(
                "AIGeneratedCode",
                syntaxTrees: new[] { syntaxTree },
                references: GetReferences(),
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );

            using (var ms = new MemoryStream())
            {
                var result = compilation.Emit(ms);

                if (!result.Success)
                {
                    var errors = string.Join("\n", result.Diagnostics
                        .Where(d => d.Severity == DiagnosticSeverity.Error)
                        .Select(d => $"Line {d.Location.GetLineSpan().StartLinePosition.Line}: {d.GetMessage()}"));
                    throw new Exception($"代码编译错误:\n{errors}");
                }

                return ms.ToArray();
            }
        }

        private static MetadataReference[] GetReferences()
        {
            MetadataReference[] cached = _references;
            if (cached != null)
            {
                return cached;
            }

            lock (ReferencesLock)
            {
                if (_references == null)
                {
                    _references = AppDomain.CurrentDomain.GetAssemblies()
                        .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
                        .Select(a => MetadataReference.CreateFromFile(a.Location))
                        .Cast<MetadataReference>()
                        .ToArray();
                }

                return _references;
            }
        }

        private static string ComputeHash(string value)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                return BitConverter.ToString(bytes).Replace("-", string.Empty);
            }
        }

        public string GetName()
        {
            return "执行AI代码";
        }
    }

    // 执行结果数据结构
    public class ExecutionResultInfo
    {
        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("result", NullValueHandling = NullValueHandling.Ignore)]
        public object Result { get; set; }

        [JsonProperty("errorMessage")]
        public string ErrorMessage { get; set; } = string.Empty;
    }
}
