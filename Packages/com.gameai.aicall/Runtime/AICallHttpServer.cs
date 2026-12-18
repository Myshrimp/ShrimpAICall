using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GameAI.Calls
{
    internal sealed class AICallHttpServer : IDisposable
    {
        private const string Host = "127.0.0.1:17861";
        internal const string BaseUrl = "http://" + Host + "/ai/";
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<string, bool, CancellationToken, Task<string>> _submit;
        private readonly string _authorization;
        internal bool AllowWrites { get; }
        internal volatile bool ListenFailed;
        private readonly SemaphoreSlim _slots = new(16);
        private readonly UTF8Encoding _utf8 = new(false, true);
        private long _window;
        private int _count;

        internal AICallHttpServer(string token, bool allowWrites,
            Func<string, bool, CancellationToken, Task<string>> submit)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length < 24 || token.Length > 256 ||
                !System.Text.RegularExpressions.Regex.IsMatch(token, @"\A[A-Za-z0-9._~-]+\z"))
                throw new ArgumentException("令牌须为 24 到 256 位，仅使用字母、数字、点、下划线、波浪号或短横线");
            _authorization = "Bearer " + token;
            AllowWrites = allowWrites;
            _submit = submit;
            _listener.Prefixes.Add(BaseUrl);
            try { _listener.Start(); }
            catch { _listener.Close(); throw; }
            _ = Task.Run(ListenAsync);
        }

#if UNITY_EDITOR
        internal void CopyToken() => UnityEditor.EditorGUIUtility.systemCopyBuffer = _authorization.Substring(7);

        internal async Task<string> TestAsync()
        {
            using var handler = new System.Net.Http.HttpClientHandler { UseProxy = false, AllowAutoRedirect = false };
            using var client = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            client.DefaultRequestHeaders.Add("Authorization", _authorization);
            try
            {
                using var response = await client.GetAsync(BaseUrl + "tools", _stop.Token);
                if (!response.IsSuccessStatusCode) return $"连接失败，HTTP {(int)response.StatusCode}";
                var reply = Newtonsoft.Json.Linq.JObject.Parse(await response.Content.ReadAsStringAsync());
                if ((bool?)reply["success"] == true && reply["result"] is Newtonsoft.Json.Linq.JArray tools)
                    return $"连接成功，鉴权通过，当前可用工具 {tools.Count} 个";
                return "服务未返回有效的工具列表";
            }
            catch (OperationCanceledException) { return "连接超时或服务已停止，请检查 Unity 是否暂停"; }
            catch (Exception) { return "连接测试失败，请检查本机监听及 Unity 运行状态"; }
        }
#endif

        private async Task ListenAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    HttpListenerContext context = await _listener.GetContextAsync().ConfigureAwait(false);
                    long second = System.Diagnostics.Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency;
                    if (_window != second) { _window = second; _count = 0; }
                    if (++_count > 32 || !_slots.Wait(0))
                    {
                        try
                        {
                            context.Response.StatusCode = 429;
                            context.Response.Close();
                        }
                        catch (Exception ex) when (ex is IOException || ex is HttpListenerException || ex is ObjectDisposedException) { }
                        continue;
                    }
                    _ = HandleAsync(context);
                }
            }
            catch (Exception) when (_stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                ListenFailed = true;
                UnityEngine.Debug.LogException(ex);
            }
        }

        private bool Authorized(HttpListenerRequest request)
        {
            if (!IPAddress.IsLoopback(request.RemoteEndPoint.Address) || request.Headers["Host"] != Host ||
                request.Headers["Origin"] != null) return false;
            string actual = request.Headers["Authorization"];
            if (actual == null || actual.Length != _authorization.Length) return false;
            int different = 0;
            for (int i = 0; i < actual.Length; i++) different |= actual[i] ^ _authorization[i];
            return different == 0;
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            var response = context.Response;
            var request = context.Request;
            try
            {
                if (!Authorized(request)) { response.StatusCode = 403; return; }
                string json;
                if (request.HttpMethod == "GET" && request.Url.AbsolutePath == "/ai/tools")
                    json = "{\"action\":\"list_tools\"}";
                else if (request.HttpMethod == "GET" && request.Url.AbsolutePath == "/ai/entities")
                    json = "{\"action\":\"list_entities\"}";
                else if (request.HttpMethod == "GET" && request.Url.AbsolutePath == "/ai/states")
                    json = "{\"action\":\"list_states\"}";
                else if (request.HttpMethod == "GET" && request.Url.AbsolutePath == "/ai/context")
                    json = "{\"action\":\"get_context\"}";
                else if (request.HttpMethod == "GET" && request.Url.AbsolutePath == "/ai/events")
                    json = "{\"action\":\"events\"}";
                else if (request.HttpMethod == "POST" && request.Url.AbsolutePath == "/ai/call")
                {
                    long length = request.ContentLength64;
                    if (length < 0) { response.StatusCode = 411; return; }
                    if (length > AICallProtocol.MaxBytes) { response.StatusCode = 413; return; }
                    var buffer = new byte[(int)length];
                    using var read = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                    read.CancelAfter(3000);
                    using var abort = read.Token.Register(() =>
                    {
                        try { response.Abort(); }
                        catch (ObjectDisposedException) { }
                    });
                    for (int offset = 0; offset < length;)
                    {
                        int n = await request.InputStream.ReadAsync(buffer, offset, buffer.Length - offset, read.Token)
                            .ConfigureAwait(false);
                        if (n == 0) { response.StatusCode = 400; return; }
                        offset += n;
                    }
                    json = _utf8.GetString(buffer);
                }
                else { response.StatusCode = 404; return; }

                string reply = await _submit(json, AllowWrites, _stop.Token).ConfigureAwait(false);
                byte[] bytes = _utf8.GetBytes(reply);
                response.ContentType = "application/json; charset=utf-8";
                response.Headers["Cache-Control"] = "no-store";
                response.ContentLength64 = bytes.Length;
                await response.OutputStream.WriteAsync(bytes, 0, bytes.Length, _stop.Token).ConfigureAwait(false);
            }
            catch (DecoderFallbackException) { response.StatusCode = 400; }
            catch (Exception ex) when (ex is IOException || ex is HttpListenerException ||
                ex is ObjectDisposedException || ex is OperationCanceledException) { }
            catch (Exception ex) { UnityEngine.Debug.LogException(ex); }
            finally
            {
                _slots.Release();
                try { response.Close(); }
                catch (Exception ex) when (ex is IOException || ex is HttpListenerException || ex is ObjectDisposedException) { }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Close();
        }
    }
}
