using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameAI.Calls
{
    // 在默认执行顺序的游戏逻辑之前处理请求，包括暂停期间。
    [DefaultExecutionOrder(-100)]
    public sealed class AICallCenter : MonoBehaviour
    {
        private sealed class Request
        {
            internal JObject Body;
            internal int Revision;
            internal bool AllowWrites;
            internal bool External;
            internal CancellationToken Cancellation;
            internal CancellationToken Caller;
            internal CancellationToken Lifetime;
            internal readonly TaskCompletionSource<(string Response, string Status)> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal JToken Id => Body["id"];

            internal void Finish(string response, string status = "OK") => Reply.TrySetResult((response, status));

            internal void Abort()
            {
                bool cancelled = Caller.IsCancellationRequested || Lifetime.IsCancellationRequested;
                string code = cancelled ? "CANCELLED" : "TIMEOUT";
                Finish(AICallProtocol.Error(Id, code, cancelled ? "调用已取消" : "调用超时，已开始的操作可能仍会完成"), code);
            }
        }

        public static AICallCenter Instance { get; private set; }
        private readonly AICallRegistry _registry = new();
        private AIEntityRegistry _entities;
        private readonly LinkedList<Request> _pending = new();
        private readonly HashSet<Request> _running = new();
        private readonly AIEventStream _events = new();
        private readonly CancellationTokenSource _lifetime = new();
        private bool _closed;
        private int _mainThread;
        private int _scanAfterFrame = -1;
        public IEnumerable<JObject> History => _events.History;
        public bool IsListening => _server != null;
        public bool ServerAllowsWrites => _server != null && _server.AllowWrites;
        private AICallHttpServer _server;
        private string _serverSession;
        private string ToolVersion => _serverSession + ":" + ToolRevision;
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
        private AICallDiscovery _discovery;
        [NonSerialized] private string _temporaryToken;
        public bool IsDiscoverable => _discovery != null;

        private static string GenerateToken()
        {
            var bytes = new byte[32];
            using var rng = System.Security.Cryptography.RandomNumberGenerator.Create();
            rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "");
        }

        public void StartTemporaryServer(bool allowWrites = false)
        {
            CheckThread();
            if (_server != null) return;
            bool discover = true;
#if UNITY_EDITOR
            discover = DiscoverTemporaryHttp;
#endif
            StartServerCore(_temporaryToken ??= GenerateToken(), allowWrites, discover);
            if (_server != null) _temporaryToken = null;
#if UNITY_EDITOR
            CanCopyToken = _server != null;
#else
            if (_server != null && !IsDiscoverable) StopServer();
#endif
        }
#endif
#if UNITY_EDITOR
        public const string ServerUrl = AICallHttpServer.BaseUrl;
        private static string PreferenceKey => "GameAI.AICall." + Application.dataPath;
        public static bool AutoStartHttp
        {
            get => UnityEditor.EditorPrefs.GetBool(PreferenceKey + ".AutoStart", false);
            set => UnityEditor.EditorPrefs.SetBool(PreferenceKey + ".AutoStart", value);
        }
        public static bool DiscoverTemporaryHttp
        {
            get => UnityEditor.EditorPrefs.GetBool(PreferenceKey + ".Discovery", true);
            set => UnityEditor.EditorPrefs.SetBool(PreferenceKey + ".Discovery", value);
        }

        public string ServerMessage { get; private set; }
        public bool CanCopyToken { get; private set; }

        public void RegenerateTemporaryToken()
        {
            CheckThread();
            if (_server == null) _temporaryToken = GenerateToken();
        }

        public void CopyTemporaryToken()
        {
            CheckThread();
            if (_server == null) UnityEditor.EditorGUIUtility.systemCopyBuffer = _temporaryToken ??= GenerateToken();
        }

        public void StartManualServer(string token, bool allowWrites)
        {
            CheckThread();
            if (_server != null) return;
            _temporaryToken = null;
            StartServer(token, allowWrites);
            CanCopyToken = _server != null;
        }

        public void CopyServerToken()
        {
            CheckThread();
            if (CanCopyToken) _server?.CopyToken();
        }

        public async Task TestServerAsync()
        {
            CheckThread();
            var server = _server;
            if (server == null) return;
            ServerMessage = "正在测试本机连接…";
            string result = await server.TestAsync();
            if (_server == server) ServerMessage = result;
        }
#endif

        private void Awake()
        {
            if (Instance != null && Instance != this) { Destroy(this); return; }
            _entities = new AIEntityRegistry(_registry);
            Instance = this;
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            if (transform.parent == null) DontDestroyOnLoad(gameObject);
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += StopServer;
#endif
        }

        private void Start()
        {
            if (Instance != this) return;
            ScanScene();
            _scanAfterFrame = -1;
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
            string token = Environment.GetEnvironmentVariable("AICALL_TOKEN");
            if (!string.IsNullOrEmpty(token))
                StartServer(token, Environment.GetEnvironmentVariable("AICALL_ALLOW_WRITES") == "1");
#if UNITY_EDITOR
            else if (AutoStartHttp) StartTemporaryServer();
#endif
#endif
        }

        // 等待重复的持久化入口在帧末销毁，避免把待销毁的组件注册为新工具。
        private void OnSceneLoaded(Scene scene, LoadSceneMode mode) => _scanAfterFrame = Time.frameCount;
        private void OnSceneUnloaded(Scene scene) => _registry.Prune();

        internal void CheckThread()
        {
            if (_mainThread != Thread.CurrentThread.ManagedThreadId)
                throw new InvalidOperationException("请在 Unity 主线程操作注册表，跨线程调用请使用 InvokeAsync");
        }

        public void Register(object target, string objectId = null)
        {
            CheckThread();
            _registry.Prune();
            if (target is MonoBehaviour component && component && AIEntity.OwnerOf(component) is AIEntity owner)
            {
                if (objectId != null) throw new ArgumentException("实体组件请通过 AIEntity.Initialize 设置 ID");
                owner.Refresh();
                return;
            }
            _registry.Register(target, objectId);
        }

        public void Unregister(object target)
        {
            CheckThread();
            _registry.Unregister(target);
        }

        public void ScanScene()
        {
            CheckThread();
            _registry.Prune();
            foreach (var component in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!component) continue;
                if (component is AIEntity entity)
                {
                    if (entity.isActiveAndEnabled) _entities.Scan(entity);
                    continue;
                }
                if (AIEntity.OwnerOf(component)) continue;
                try { _registry.Register(component); }
                catch (ArgumentException ex) { Debug.LogError($"[AICall] {ex.Message}", component); }
            }
        }

        internal void RefreshChildren(AIEntity entity)
        {
            CheckThread();
            _registry.Prune();
            if (entity.IncludeChildren) return;
            foreach (var component in entity.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!component || component.GetComponentInParent<AIEntity>(true) != entity ||
                    component.gameObject == entity.gameObject) continue;
                try { _registry.Register(component); }
                catch (ArgumentException ex) { Debug.LogError($"[AICall] {ex.Message}", component); }
            }
        }

        internal void QueueEntity(AIEntity entity) { CheckThread(); _entities.Queue(entity); }
        internal void RemoveEntity(AIEntity entity) { CheckThread(); _entities.Remove(entity); }
        public void RegisterProvider(IAIEntityProvider provider) { CheckThread(); _entities.RegisterProvider(provider); }
        public void UnregisterProvider(IAIEntityProvider provider) { CheckThread(); _entities.UnregisterProvider(provider); }

        public JObject ListEntities(string type = null, int offset = 0, int limit = 50)
        {
            CheckThread();
            return _entities.List(type, offset, limit);
        }

        public JArray GetEntityTools(string entityId, bool allowWrites = true)
        {
            CheckThread();
            return _entities.Resolve(entityId, null).List(allowWrites);
        }

        public JObject GetEntityState(string entityId, string[] names = null, string group = null)
        {
            CheckThread();
            if (entityId == null) throw new ArgumentNullException(nameof(entityId));
            return ReadStates(names, group, false, entityId);
        }

        public JArray GetTools() => GetTools(true);
        public JArray GetTools(bool allowWrites) { CheckThread(); return _registry.List(allowWrites); }
        public int ToolRevision => _registry.Revision;
        public string GetToolsJson() => GetTools().ToString(Formatting.None);
        public bool HasTool(string name) { CheckThread(); return _registry.Find(name, true) != null; }

        public JArray ListStates()
        {
            CheckThread();
            _registry.RefreshAvailability();
            return _registry.States.List();
        }

        public JObject GetState(string[] names = null, string group = null) => ReadStates(names, group, false);
        public JObject GetContext() => ReadStates(null, null, true);

        private AICallRegistry Scope(string id, string version) => id == null ? _registry : _entities.Resolve(id, version);

        private JObject ReadStates(string[] names, string group, bool context, string id = null, string version = null)
        {
            CheckThread();
            var scope = Scope(id, version);
            scope.RefreshAvailability();
            var snapshot = scope.States.Read(ToolRevision, names, group, context);
            if (id != null) snapshot["entityId"] = id;
            if (scope.EntityVersion != null) snapshot["entityVersion"] = scope.EntityVersion;
            return snapshot;
        }

        private static string OptionalString(JObject body, string key)
        {
            var value = body[key];
            if (value == null) return null;
            if (value.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)value))
                throw AIParameter.Invalid(key, "需要非空字符串");
            return (string)value;
        }

        private static int PageNumber(JObject body, string key, int fallback)
        {
            var value = body[key];
            if (value == null) return fallback;
            if (value.Type != JTokenType.Integer || !int.TryParse(value.ToString(), out int result) || result < 0)
                throw AIParameter.Invalid(key, "需要非负整数");
            return result;
        }

        private static string[] OptionalNames(JObject body, int maximum)
        {
            if (body["names"] == null) return null;
            if (!(body["names"] is JArray array) || array.Count == 0 || array.Count > maximum)
                throw AIParameter.Invalid("names", $"需要 1 到 {maximum} 个名称");
            var names = new string[array.Count];
            for (int i = 0; i < names.Length; i++)
            {
                if (array[i].Type != JTokenType.String) throw AIParameter.Invalid("names", "需要字符串数组");
                names[i] = (string)array[i];
            }
            return names;
        }

        private JObject QueryStates(JObject body, string id, string version)
        {
            foreach (var field in body.Properties())
                if (field.Name != "id" && field.Name != "action" && field.Name != "names" && field.Name != "group" &&
                    field.Name != "entityId" && field.Name != "entityVersion")
                    throw AIParameter.Invalid(field.Name, "未知状态查询字段");
            if (body["group"] != null && body["group"].Type != JTokenType.String)
                throw AIParameter.Invalid("group", "需要字符串");
            var names = OptionalNames(body, 128);
            return ReadStates(names, (string)body["group"], false, id, version);
        }

        public void Publish(string eventName, JObject data) => Publish(eventName, data, null, null);

        public void Publish(string eventName, JObject data, string entityId, string entityVersion = null)
        {
            CheckThread();
            if (entityVersion != null && entityId == null) throw AIParameter.Invalid("entityId", "缺少目标实体");
            if (eventName == "call") throw AIParameter.Invalid("eventName", "call 是系统保留事件");
            _events.Publish(eventName, data, entityId, entityVersion);
        }

        public JArray ListEvents(string entityId = null, string entityVersion = null)
        {
            CheckThread();
            if (entityId != null) return _entities.ListEvents(entityId, entityVersion);
            if (entityVersion != null) throw AIParameter.Invalid("entityId", "缺少目标实体");
            _registry.Prune();
            var result = _registry.Events.List();
            result.Add(new JObject { ["name"] = "call", ["description"] = "工具调用结束，包含工具名和状态码" });
            return result;
        }

        public AIEventSubscription SubscribeEvent(string name, AIEventCondition condition = null,
            double cooldownSeconds = 0, string entityId = null, string entityVersion = null) =>
            Subscribe(name, condition, cooldownSeconds, entityId, entityVersion, false);

        public AIEventSubscription SubscribeGlobalEvent(string name, AIEventCondition condition = null,
            double cooldownSeconds = 0) => Subscribe(name, condition, cooldownSeconds, null, null, true);

        private AIEventSubscription Subscribe(string name, AIEventCondition condition, double cooldownSeconds,
            string entityId, string entityVersion, bool globalOnly)
        {
            CheckThread();
            if (_closed) throw new ObjectDisposedException(nameof(AICallCenter));
            var subscription = new AIEventSubscription(this, name, condition, cooldownSeconds, entityId, entityVersion, globalOnly);
            _events.Add(subscription);
            return subscription;
        }

        internal void Unsubscribe(AIEventSubscription subscription)
        {
            CheckThread();
            _events.Remove(subscription);
        }

        public JObject GetEvents(long after = 0, int limit = AIEventStream.Capacity, string[] names = null,
            string entityId = null, string entityVersion = null, string sessionId = null, AIEventCondition condition = null)
        {
            CheckThread();
            _registry.RefreshAvailability();
            return _events.Read(ToolRevision, after, limit, names, entityId, entityVersion, sessionId, condition);
        }

        private JObject QueryEvents(JObject body, string entityId, string version)
        {
            foreach (var field in body.Properties())
                if (field.Name != "id" && field.Name != "action" && field.Name != "names" && field.Name != "after" &&
                    field.Name != "limit" && field.Name != "entityId" && field.Name != "entityVersion" &&
                    field.Name != "sessionId" && field.Name != "condition")
                    throw AIParameter.Invalid(field.Name, "未知事件查询字段");
            long after = 0;
            if (body["after"] != null && (body["after"].Type != JTokenType.Integer ||
                !long.TryParse(body["after"].ToString(), out after)))
                throw AIParameter.Invalid("after", "需要非负整数");
            var names = OptionalNames(body, AIEventStream.Capacity);
            return GetEvents(after, PageNumber(body, "limit", AIEventStream.Capacity), names, entityId, version,
                OptionalString(body, "sessionId"), AIEventCondition.Parse(body["condition"]));
        }

        public void StartServer(string token, bool allowWrites = false) => StartServerCore(token, allowWrites, false);

        private void StartServerCore(string token, bool allowWrites, bool discover)
        {
            CheckThread();
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
            if (_server != null) return;
#if UNITY_EDITOR
            ServerMessage = null;
#endif
            try
            {
                _serverSession = Guid.NewGuid().ToString("N");
                _server = new AICallHttpServer(token, allowWrites, (json, writes, stop) => SubmitAsync(json, writes, stop, true));
            }
            catch (Exception ex)
            {
                string message = ex is ArgumentException ? ex.Message : "本机 HTTP 启动失败，请检查 17861 端口占用和监听权限";
#if UNITY_EDITOR
                ServerMessage = message;
#endif
                Debug.LogError($"[AICall] {message}");
                return;
            }
            if (discover)
            {
                try { _discovery = new AICallDiscovery(token, allowWrites); }
                catch (Exception)
                {
                    Debug.LogWarning("[AICall] 无法安全创建临时连接文件，本机发现已关闭");
                }
            }
#else
            throw new NotSupportedException("外部调用仅支持编辑器和桌面开发构建");
#endif
        }

        public void StopServer()
        {
            CheckThread();
#if UNITY_EDITOR
            CanCopyToken = false;
            ServerMessage = null;
#endif
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
            _temporaryToken = null;
            try { _discovery?.Dispose(); }
            catch (Exception) { Debug.LogWarning("[AICall] 临时连接文件清理失败，请检查用户目录权限"); }
            _discovery = null;
#endif
            var server = _server;
            _server = null;
            server?.Dispose();
        }

        public Task<string> InvokeAsync(string json, CancellationToken cancellation = default) =>
            SubmitAsync(json, true, cancellation);

        public Task<string> InvokeToolAsync(string name, JObject arguments, bool allowWrites,
            int revision, CancellationToken cancellation = default)
        {
            CheckThread();
            if (revision != ToolRevision)
                throw new AICallException("STALE_REQUEST", "注册表已变化，请重新获取工具列表");
            var body = new JObject { ["name"] = name, ["arguments"] = arguments };
            return SubmitAsync(body.ToString(Formatting.None), allowWrites, cancellation);
        }

        public Task<string> InvokeEntityToolAsync(string entityId, string name, JObject arguments, bool allowWrites,
            string entityVersion = null, CancellationToken cancellation = default)
        {
            CheckThread();
            if (string.IsNullOrWhiteSpace(entityId)) throw AIParameter.Invalid("entityId", "缺少目标实体");
            var body = new JObject { ["entityId"] = entityId, ["name"] = name, ["arguments"] = arguments ?? new JObject() };
            if (entityVersion != null) body["entityVersion"] = entityVersion;
            return SubmitAsync(body.ToString(Formatting.None), allowWrites, cancellation);
        }

        private async Task<string> SubmitAsync(string json, bool allowWrites, CancellationToken cancellation, bool external = false)
        {
            JObject body;
            try { body = AICallProtocol.Parse(json); }
            catch (JsonException) { return AICallProtocol.Error(null, "INVALID_JSON", "JSON 格式无效或包含重复字段"); }
            catch (AICallException e) { return AICallProtocol.Error(null, e.Code, e.Message, e.Parameter); }
            var request = new Request
            {
                Body = body, AllowWrites = allowWrites, Revision = _registry.Revision, External = external,
                Caller = cancellation, Lifetime = _lifetime.Token
            };
            var node = new LinkedListNode<Request>(request);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            request.Cancellation = timeout.Token;
            using var registration = timeout.Token.Register(() =>
            {
                lock (_pending)
                    if (node.List != null) _pending.Remove(node);
                request.Abort();
            });
            lock (_pending)
            {
                if (_closed) return AICallProtocol.Error(request.Id, "CANCELLED", "调用中心已关闭");
                if (!timeout.IsCancellationRequested)
                {
                    if (_pending.Count >= 64) return AICallProtocol.Error(request.Id, "BUSY", "队列已满");
                    _pending.AddLast(node);
                }
            }
            return (await request.Reply.Task.ConfigureAwait(false)).Response;
        }

        private void Update()
        {
            if (_server != null && _server.ListenFailed)
            {
                StopServer();
#if UNITY_EDITOR
                ServerMessage = "本机 HTTP 监听已中断，请检查日志后重新启动";
#endif
            }
            if (_scanAfterFrame >= 0 && Time.frameCount > _scanAfterFrame)
            {
                _scanAfterFrame = -1;
                ScanScene();
            }
            _entities.Flush();
            for (int i = 0; i < 8 && _running.Count < 16; i++)
            {
                Request request;
                lock (_pending)
                {
                    if (_pending.Count == 0) break;
                    request = _pending.First.Value;
                    _pending.RemoveFirst();
                }
                if (!request.Reply.Task.IsCompleted) _ = ExecuteAsync(request);
            }
        }

        private async Task ExecuteAsync(Request request)
        {
            _running.Add(request);
            string name = null;
            string entityId = null;
            string entityVersion = null;
            try
            {
                var body = request.Body;
                if (body["action"] != null && body["action"].Type != JTokenType.String)
                    throw AIParameter.Invalid("action", "需要字符串");
                entityId = OptionalString(body, "entityId");
                string version = OptionalString(body, "entityVersion");
                if (version != null && entityId == null) throw AIParameter.Invalid("entityId", "缺少目标实体");
                switch ((string)body["action"] ?? "call")
                {
                    case "list_entities":
                        request.Finish(AICallProtocol.Success(request.Id, ListEntities(OptionalString(body, "type"),
                            PageNumber(body, "offset", 0), PageNumber(body, "limit", 50))));
                        return;
                    case "list_tools":
                        if (entityId != null) _registry.RefreshAvailability();
                        request.Finish(AICallProtocol.Success(request.Id, Scope(entityId, version).List(request.AllowWrites),
                            request.External ? ToolVersion : null));
                        return;
                    case "list_states":
                        request.Finish(AICallProtocol.Success(request.Id,
                            entityId == null ? ListStates() : _entities.Resolve(entityId, version).States.List()));
                        return;
                    case "get_state":
                        request.Finish(AICallProtocol.Success(request.Id, QueryStates(body, entityId, version)));
                        return;
                    case "get_context":
                        request.Finish(AICallProtocol.Success(request.Id,
                            ReadStates(null, null, true, entityId, version)));
                        return;
                    case "list_events":
                        request.Finish(AICallProtocol.Success(request.Id, ListEvents(entityId, version)));
                        return;
                    case "events":
                        request.Finish(AICallProtocol.Success(request.Id, QueryEvents(body, entityId, version),
                            request.External ? ToolVersion : null));
                        return;
                    case "call":
                        foreach (var field in body.Properties())
                            if (field.Name != "id" && field.Name != "action" && field.Name != "name" &&
                                field.Name != "arguments" && field.Name != "entityId" &&
                                field.Name != "entityVersion" && field.Name != "toolVersion")
                                throw AIParameter.Invalid(field.Name, "未知调用字段");
                        break;
                    default: throw AIParameter.Invalid("action", "未知操作");
                }
                if (body["name"]?.Type != JTokenType.String || ((string)body["name"]).Length > 64)
                    throw AIParameter.Invalid("name", "需要有效的工具名称");
                if (body["arguments"] != null && !(body["arguments"] is JObject))
                    throw AIParameter.Invalid("arguments", "需要 JSON 对象");
                if (entityId?.Length > 129) throw AIParameter.Invalid("entityId", "实体 ID 过长");
                name = (string)body["name"];
                string toolVersion = OptionalString(body, "toolVersion");
                _registry.RefreshAvailability();
                if (request.Revision != _registry.Revision || toolVersion != null && toolVersion != ToolVersion)
                    throw new AICallException("STALE_REQUEST", "工具列表已变化，请重新查询");
                var scope = Scope(entityId, version);
                entityVersion = scope.EntityVersion;
                var tool = scope.Find(name, request.AllowWrites) ??
                    throw new AICallException("TOOL_NOT_FOUND", "工具不存在或目标已失效");
                if (request.External && !tool.Descriptor.Attribute.ReadOnly && toolVersion == null)
                    throw new AICallException("STALE_REQUEST", "写操作需要携带 list_tools 返回的 toolVersion", "toolVersion");
                var args = tool.Descriptor.Bind((JObject)body["arguments"] ?? new JObject(), _registry);
                request.Cancellation.ThrowIfCancellationRequested();
                object result = tool.Descriptor.Method.Invoke(tool.Target, args);
                if (result is Task task)
                {
                    if (await Task.WhenAny(task, request.Reply.Task) != task)
                    {
                        _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        return;
                    }
                    await task;
                    var property = tool.Descriptor.Method.ReturnType.GetProperty("Result");
                    result = property?.GetValue(task);
                }
                else if (result is IEnumerator routine)
                {
                    var finished = new TaskCompletionSource<bool>();
                    using var cancel = request.Cancellation.Register(() => finished.TrySetCanceled());
                    StartCoroutine(Drive(routine, finished, request.Cancellation, tool));
                    await finished.Task;
                    result = null;
                }
                request.Cancellation.ThrowIfCancellationRequested();
                request.Finish(AICallProtocol.Success(request.Id, result));
            }
            catch (Exception ex)
            {
                if (request.Cancellation.IsCancellationRequested) { request.Abort(); return; }
                if (ex is TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
                var error = ex as AICallException;
                string code = error?.Code ?? (ex is OperationCanceledException ? "CANCELLED" : "EXECUTION_FAILED");
                if (code == "EXECUTION_FAILED") Debug.LogException(ex);
                request.Finish(AICallProtocol.Error(request.Id, code,
                    error?.Message ?? "调用未完成，请检查 Unity 日志", error?.Parameter), code);
            }
            finally
            {
                _running.Remove(request);
                if (!_closed && name != null && request.Reply.Task.IsCompleted)
                {
                    var data = new JObject { ["name"] = name, ["status"] = request.Reply.Task.Result.Status };
                    if (entityId != null) data["entityId"] = entityId;
                    _events.Publish("call", data, entityId, entityVersion);
                }
            }
        }

        private static IEnumerator Drive(IEnumerator routine, TaskCompletionSource<bool> done,
            CancellationToken token, AICallRegistry.Tool tool)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(routine);
            try
            {
                while (stack.Count > 0)
                {
                    object yielded;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (!tool.Available) throw new AICallException("TARGET_GONE", "协程目标已销毁");
                        var current = stack.Peek();
                        if (!current.MoveNext())
                        {
                            (stack.Pop() as IDisposable)?.Dispose();
                            continue;
                        }
                        yielded = current.Current;
                    }
                    catch (Exception ex) { done.TrySetException(ex); yield break; }
                    if (yielded is IEnumerator nested && !(nested is CustomYieldInstruction)) stack.Push(nested);
                    else yield return yielded;
                }
                done.TrySetResult(true);
            }
            finally
            {
                while (stack.Count > 0) (stack.Pop() as IDisposable)?.Dispose();
            }
        }

        private void OnApplicationQuit()
        {
            if (Instance == this) StopServer();
        }

        private void OnDestroy()
        {
            if (Instance != this) return;
            lock (_pending) { _closed = true; _pending.Clear(); }
            _entities.Clear();
            _registry.Events.Clear();
            _events.Close();
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= StopServer;
#endif
            StopServer();
            _lifetime.Cancel();
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            Instance = null;
        }
    }
}
