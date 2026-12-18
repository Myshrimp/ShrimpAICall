using System;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace GameAI.Calls.Editor
{
    [CustomEditor(typeof(AICallCenter))]
    public sealed class AICallCenterEditor : UnityEditor.Editor
    {
        public static event Action DrawProjectOptions;
        internal static void DrawExtensions() => DrawProjectOptions?.Invoke();

        [NonSerialized] private string _token = "";
        [NonSerialized] private bool _writes;
        [NonSerialized] private bool _autoGenerate = true;
        private string _request = "{\"action\":\"list_tools\"}";
        private string _reply;
        private string _filter = "";
        private string _selected;
        private bool _waiting;
        private bool _showServer;
        private bool _showSchema;
        private bool _showHistory;
        private string _eventFilter = "";
        private bool _showStates;
        private bool _showEntities;
        private string _entityType = "";
        private JObject _entityPage;
        private int _entityIndex;
        private string _entityError;
        private bool _liveStates;
        private string _stateFilter = "";
        private Vector2 _stateScroll;
        private JArray _definitions;
        private JObject _snapshot;
        private string _stateError;
        private double _nextStateRefresh;
        private Vector2 _responseScroll;
        private Vector2 _historyScroll;
        private JArray _tools;
        private double _nextRefresh;

        public override bool RequiresConstantRepaint() => Application.isPlaying && EditorApplication.timeSinceStartup >= _nextRefresh;

        public override void OnInspectorGUI()
        {
            var center = (AICallCenter)target;
            DrawExtensions();
            if (!Application.isPlaying || center != AICallCenter.Instance)
            {
                DrawStartupOptions();
                EditorGUILayout.HelpBox("进入运行模式后，选择当前生效的 AICallCenter。", MessageType.Info);
                return;
            }

            if (_tools == null || Event.current.type == EventType.Layout && EditorApplication.timeSinceStartup >= _nextRefresh)
            {
                _tools = center.GetTools();
                _nextRefresh = EditorApplication.timeSinceStartup + 0.5;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField($"可用工具  {_tools.Count}", EditorStyles.boldLabel);
                if (GUILayout.Button("重新扫描", GUILayout.Width(88)))
                {
                    center.ScanScene();
                    _nextRefresh = 0;
                }
            }
            _showServer = EditorGUILayout.Foldout(_showServer, !center.IsListening ? "本机 HTTP · 未启动" :
                center.ServerAllowsWrites ? "本机 HTTP · 允许操作" : "本机 HTTP · 只读", true);
            if (_showServer) DrawServer(center);
            _showEntities = EditorGUILayout.Foldout(_showEntities, "游戏实体", true);
            if (_showEntities) DrawEntities(center);
            _showStates = EditorGUILayout.Foldout(_showStates, "游戏状态 · 只读", true);
            if (_showStates) DrawStates(center);

            _filter = EditorGUILayout.TextField(_filter, EditorStyles.toolbarSearchField);
            var visible = _tools.OfType<JObject>().Where(t => Matches((string)t["name"]) ||
                Matches((string)t["description"])).ToArray();
            if (visible.Length == 0) EditorGUILayout.HelpBox("没有匹配的工具。", MessageType.Info);
            else
            {
                int index = Array.FindIndex(visible, t => (string)t["name"] == _selected);
                var names = visible.Select(t => ((bool)t["readOnly"] ? "查询  " : "操作  ") + t["name"]).ToArray();
                int choice = EditorGUILayout.Popup(Math.Max(index, 0), names);
                JObject tool = visible[choice];
                _selected = (string)tool["name"];
                EditorGUILayout.LabelField((string)tool["description"], EditorStyles.wordWrappedLabel);
                _showSchema = EditorGUILayout.Foldout(_showSchema, "参数定义", true);
                if (_showSchema) EditorGUILayout.TextArea(tool["parameters"].ToString(Formatting.Indented));
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("填入调用示例"))
                        _request = new JObject { ["name"] = _selected, ["arguments"] = Example(tool["parameters"]) }
                            .ToString(Formatting.Indented);
                    if (GUILayout.Button("复制工具定义"))
                        EditorGUIUtility.systemCopyBuffer = tool.ToString(Formatting.Indented);
                }
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("本地调用 · 允许操作", EditorStyles.boldLabel);
            _request = EditorGUILayout.TextArea(_request, GUILayout.MinHeight(65));
            using (new EditorGUI.DisabledScope(_waiting))
                if (GUILayout.Button(_waiting ? "等待结果…" : "执行 JSON")) Invoke(center);
            if (!string.IsNullOrEmpty(_reply))
            {
                if (GUILayout.Button("复制结果")) EditorGUIUtility.systemCopyBuffer = _reply;
                _responseScroll = EditorGUILayout.BeginScrollView(_responseScroll, GUILayout.MaxHeight(220));
                EditorGUILayout.TextArea(_reply, EditorStyles.textArea);
                EditorGUILayout.EndScrollView();
            }
            _showHistory = EditorGUILayout.Foldout(_showHistory, "最近 64 条事件 · 最新在前", true);
            if (!_showHistory) return;
            _eventFilter = EditorGUILayout.TextField("事件名或实体 ID", _eventFilter);
            _historyScroll = EditorGUILayout.BeginScrollView(_historyScroll, GUILayout.MaxHeight(240));
            foreach (var entry in center.History.Reverse())
            {
                string label = $"{entry["event"]}  {entry["entityId"]}";
                if (label.IndexOf(_eventFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                EditorGUILayout.LabelField($"#{entry["sequence"]}  帧 {entry["frame"]}  {label}  " +
                    entry["data"]?.ToString(Formatting.None), EditorStyles.wordWrappedLabel);
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawEntities(AICallCenter center)
        {
            const int limit = 25;
            EditorGUI.BeginChangeCheck();
            _entityType = EditorGUILayout.TextField("实体类型（空为全部）", _entityType);
            if (EditorGUI.EndChangeCheck()) { _entityPage = null; _entityError = null; }
            int offset = (int?)_entityPage?["offset"] ?? 0;
            int next = -1;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("查询实体")) next = 0;
                using (new EditorGUI.DisabledScope(offset == 0))
                    if (GUILayout.Button("上一页")) next = offset - limit;
                using (new EditorGUI.DisabledScope(_entityPage == null || !(bool)_entityPage["hasMore"]))
                    if (GUILayout.Button("下一页")) next = offset + limit;
            }
            if (next >= 0)
            {
                _entityIndex = 0;
                _entityError = null;
                try { _entityPage = center.ListEntities(string.IsNullOrEmpty(_entityType) ? null : _entityType, next, limit); }
                catch (AICallException e) { _entityError = e.Message; _entityPage = null; }
            }
            if (_entityError != null) EditorGUILayout.HelpBox(_entityError, MessageType.Warning);
            if (_entityPage == null) return;
            var entities = (JArray)_entityPage["entities"];
            if (entities.Count == 0) { EditorGUILayout.LabelField("当前页没有可用实体"); return; }
            var names = entities.Select(e => $"{e["type"]}  {e["name"]}  ({e["id"]})").ToArray();
            _entityIndex = EditorGUILayout.Popup(_entityIndex, names);
            var selected = entities[_entityIndex];
            EditorGUILayout.LabelField((string)selected["id"], EditorStyles.wordWrappedLabel);
            if (!string.IsNullOrEmpty((string)selected["description"]))
                EditorGUILayout.LabelField((string)selected["description"], EditorStyles.wordWrappedLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("复制实体 ID")) EditorGUIUtility.systemCopyBuffer = (string)selected["id"];
                if (GUILayout.Button("填入状态查询")) FillEntityRequest(selected, "get_state");
                if (GUILayout.Button("填入方法查询")) FillEntityRequest(selected, "list_tools");
            }
        }

        private void FillEntityRequest(JToken entity, string action)
        {
            var body = new JObject { ["action"] = action, ["entityId"] = entity["id"] };
            if (entity["entityVersion"] != null) body["entityVersion"] = entity["entityVersion"];
            _request = body.ToString(Formatting.Indented);
        }

        private void DrawStates(AICallCenter center)
        {
            EditorGUI.BeginChangeCheck();
            _stateFilter = EditorGUILayout.TextField("状态名、分组或描述", _stateFilter);
            if (EditorGUI.EndChangeCheck()) { _snapshot = null; _stateError = null; }
            double now = EditorApplication.timeSinceStartup;
            bool refresh = Event.current.type == EventType.Layout && now >= _nextStateRefresh;
            if (_definitions == null || refresh)
            {
                try { _definitions = center.ListStates(); }
                catch (AICallException e)
                {
                    _definitions = new JArray();
                    _snapshot = null;
                    _stateError = e.Message;
                }
                _nextStateRefresh = now + 0.5;
            }

            bool MatchesState(string value) => (value ?? "").IndexOf(_stateFilter, StringComparison.OrdinalIgnoreCase) >= 0;
            var visible = _definitions.OfType<JObject>().Where(d => MatchesState((string)d["name"]) ||
                MatchesState((string)d["group"]) || MatchesState((string)d["description"])).ToArray();
            using (new EditorGUILayout.HorizontalScope())
            {
                _liveStates = GUILayout.Toggle(_liveStates, "实时刷新");
                bool read = GUILayout.Button("读取当前列表");
                if (read || refresh && _liveStates && visible.Length > 0 ||
                    _snapshot != null && (int)_snapshot["revision"] != center.ToolRevision)
                {
                    _snapshot = null;
                    _stateError = null;
                    if (visible.Length > 0 && (read || _liveStates))
                    {
                        try
                        {
                            _snapshot = visible.Length == _definitions.Count ? center.GetState() :
                                center.GetState(visible.Select(d => (string)d["name"]).ToArray());
                        }
                        catch (AICallException e) { _stateError = $"{e.Parameter} {e.Message}"; }
                    }
                }
                using (new EditorGUI.DisabledScope(_snapshot == null))
                    if (GUILayout.Button("复制状态 JSON")) EditorGUIUtility.systemCopyBuffer = _snapshot.ToString();
            }
            if (_stateError != null) EditorGUILayout.HelpBox(_stateError, MessageType.Warning);
            if (_snapshot != null)
                EditorGUILayout.LabelField($"帧 {_snapshot["frame"]} · 读取 {(double)_snapshot["elapsedMs"]:F2} ms · 缓存命中 {_snapshot["cacheHits"]}");
            _stateScroll = EditorGUILayout.BeginScrollView(_stateScroll, GUILayout.MaxHeight(260));
            foreach (var group in visible.GroupBy(d => (string)d["group"] ?? "未分组"))
            {
                EditorGUILayout.LabelField(group.Key, EditorStyles.boldLabel);
                foreach (var item in group)
                {
                    string name = (string)item["name"];
                    EditorGUILayout.LabelField(name + ((bool)item["autoInclude"] ? "  [上下文]" : ""), (string)item["description"]);
                    var value = _snapshot?["states"]?[name];
                    if (value != null) EditorGUILayout.LabelField(value.ToString(Formatting.None), EditorStyles.wordWrappedLabel);
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private bool Matches(string text) => text.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0;

        private static JToken Example(JToken schema)
        {
            if (schema["default"] != null) return schema["default"].DeepClone();
            if (schema["enum"] is JArray options && options.Count > 0) return options[0].DeepClone();
            if (schema["type"] is JArray) return JValue.CreateNull();
            switch ((string)schema["type"])
            {
                case "object":
                    var obj = new JObject();
                    foreach (var field in ((JObject)schema["properties"]).Properties())
                        obj[field.Name] = Example(field.Value);
                    return obj;
                case "array": return new JArray(Example(schema["items"]));
                case "boolean": return false;
                case "integer":
                case "number":
                    double n = Math.Max((double?)schema["minimum"] ?? double.MinValue,
                        Math.Min(0, (double?)schema["maximum"] ?? double.MaxValue));
                    if ((string)schema["type"] == "integer")
                        return new JValue((long)(n > 0 ? Math.Ceiling(n) : Math.Floor(n)));
                    return n;
                default: return "";
            }
        }

        internal static void DrawStartupOptions()
        {
            bool auto = AICallCenter.AutoStartHttp;
            if (EditorGUILayout.ToggleLeft("进入 Play 模式自动启动 HTTP（只读）", auto) != auto)
                AICallCenter.AutoStartHttp = !auto;
            bool discover = AICallCenter.DiscoverTemporaryHttp;
            if (EditorGUILayout.ToggleLeft("允许同一系统用户的本机程序发现自动生成的令牌", discover) != discover)
                AICallCenter.DiscoverTemporaryHttp = !discover;
        }

        private void DrawServer(AICallCenter center)
        {
            EditorGUILayout.LabelField(AICallCenter.ServerUrl, EditorStyles.boldLabel);
            if (!string.IsNullOrEmpty(center.ServerMessage))
                EditorGUILayout.HelpBox(center.ServerMessage, MessageType.Info);
            if (center.IsListening)
            {
                _token = "";
                _writes = false;
                EditorGUILayout.LabelField(center.IsDiscoverable ? "本机发现已开启" : "本机发现未开启");
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (center.CanCopyToken && GUILayout.Button("复制令牌")) center.CopyServerToken();
                    if (GUILayout.Button("测试连接")) _ = center.TestServerAsync();
                    if (GUILayout.Button("停止服务")) center.StopServer();
                }
                return;
            }

            DrawStartupOptions();
            bool generate = EditorGUILayout.ToggleLeft("自动生成临时令牌", _autoGenerate);
            if (generate != _autoGenerate) { _autoGenerate = generate; _token = ""; }
            if (_autoGenerate)
            {
                EditorGUILayout.LabelField("临时令牌", "••••••••••••••••（64 位）");
            }
            else _token = EditorGUILayout.PasswordField("手动令牌（至少 24 位）", _token);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("重新生成")) { _autoGenerate = true; _token = ""; center.RegenerateTemporaryToken(); }
                using (new EditorGUI.DisabledScope(!_autoGenerate && string.IsNullOrEmpty(_token)))
                    if (GUILayout.Button("复制令牌"))
                    {
                        if (_autoGenerate) center.CopyTemporaryToken();
                        else EditorGUIUtility.systemCopyBuffer = _token;
                    }
            }
            _writes = EditorGUILayout.ToggleLeft("允许外部修改游戏状态（仅本次）", _writes);
            if (_writes && _autoGenerate && AICallCenter.DiscoverTemporaryHttp)
                EditorGUILayout.HelpBox("同一系统账号下的其他程序也能读取令牌并操作游戏。", MessageType.Warning);
            if (!GUILayout.Button("启动本机 HTTP")) return;
            if (_autoGenerate) center.StartTemporaryServer(_writes);
            else center.StartManualServer(_token, _writes);
            if (center.IsListening) { _token = ""; _writes = false; }
        }

        private async void Invoke(AICallCenter center)
        {
            _waiting = true;
            try
            {
                _reply = JObject.Parse(await center.InvokeAsync(_request)).ToString(Formatting.Indented);
                _responseScroll = Vector2.zero;
            }
            catch (Exception ex) { _reply = ex.Message; }
            finally { _waiting = false; if (this) Repaint(); }
        }
    }
}
