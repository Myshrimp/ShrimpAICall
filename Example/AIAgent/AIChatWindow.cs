#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
using System;
using GameAI.Calls;
using System.Threading;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace GameAI.Example
{
    public sealed class AIChatWindow : MonoBehaviour
    {
        private static readonly Color Ink = new Color32(229, 237, 248, 255);
        private static readonly Color Muted = new Color32(159, 180, 207, 255);
        private static readonly Color Accent = new Color32(90, 230, 192, 255);
        private static readonly Color Surface = new Color32(36, 50, 71, 255);
        private static readonly Color Warning = new Color32(255, 189, 118, 255);
        private static InputField _focusedInput;
        public Func<bool> IsSceneLoading { get; set; }
        public static bool IsTyping => _focusedInput && _focusedInput.isFocused;

        private Font _font;
        private AIAgent _agent;
        private AIBattleAlerts _alerts;
        private Button _health;
        private Button _wave;
        private Button _level;
        private Button _auto;
        private int _remaining;
        private double _nextAnalysis;
        private bool _analyzing;
        private CancellationTokenSource _request;
        private RectTransform _panel;
        private Button _launcher;
        private Button _mode;
        private Button _clear;
        private Button _send;
        private Text _status;
        private Text _notice;
        private ScrollRect _scroll;
        private InputField _input;
        private bool _allowWrites;
        private bool _scrollToEnd;

        private void Start()
        {
            _alerts = new AIBattleAlerts(AICallCenter.Instance);
            _alerts.Changed += OnRulesChanged;
            _agent = new AIAgent(AICallCenter.Instance, _alerts) { IsSceneLoading = () => IsSceneLoading?.Invoke() == true };
            _agent.Progress += OnProgress;
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30000;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600, 900);
            scaler.matchWidthOrHeight = 0.5f;
            gameObject.AddComponent<GraphicRaycaster>();

            _launcher = MakeButton(transform, "AI 助手    F2", new Color32(15, 111, 101, 255), Toggle);
            Place((RectTransform)_launcher.transform, Vector2.right, -22, 22, 152, 48);
            _panel = Box(transform, "对话窗口", new Color32(14, 23, 39, 250));
            Place(_panel, Vector2.right, -22, 22, 550, 610);
            var line = Box(_panel, "顶线", Accent);
            Stretch(line, 0, 1, 0, -3, 0, 0);
            var title = Label(_panel, "战斗助手", 23, Ink);
            title.fontStyle = FontStyle.Bold;
            Place(title.rectTransform, Vector2.up, 22, -14, 130, 34);
            _status = Label(_panel, "本机 Codex", 16, Muted);
            Place(_status.rectTransform, Vector2.up, 23, -47, 220, 25);
            _mode = MakeButton(_panel, "只读模式", Surface, ToggleMode);
            _mode.GetComponentInChildren<Text>().color = Accent;
            Place((RectTransform)_mode.transform, Vector2.one, -212, -22, 132, 40);
            _clear = MakeButton(_panel, "清空", Surface, Clear);
            Place((RectTransform)_clear.transform, Vector2.one, -112, -22, 88, 40);
            var close = MakeButton(_panel, "收起", Surface, Toggle);
            Place((RectTransform)close.transform, Vector2.one, -18, -22, 82, 40);

            _health = AlertButton("低血量", 14, 120, () => _alerts.Toggle(AIBattleAlerts.Health));
            _wave = AlertButton("换波", 141, 111, () => _alerts.Toggle(AIBattleAlerts.Wave));
            _level = AlertButton("升级", 259, 111, () => _alerts.Toggle(AIBattleAlerts.Level));
            _auto = AlertButton("自动分析", 377, 159, ToggleAnalysis);
            _notice = Label(_panel, "", 15, Muted);
            Place(_notice.rectTransform, Vector2.up, 17, -118, 520, 26);
#if UNITY_EDITOR
            CodexMcpPolicy.Changed += OnMcpChanged;
#endif
            RefreshMcpStatus();
            var viewport = Box(_panel, "消息", new Color32(10, 17, 30, 185));
            Stretch(viewport, 0, 0, 14, 96, -14, -150, 1, 1);
            viewport.gameObject.AddComponent<RectMask2D>();
            _scroll = viewport.gameObject.AddComponent<ScrollRect>();
            _scroll.viewport = viewport;
            _scroll.horizontal = false;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 35;
            RectTransform content = Node(viewport, "对话记录");
            content.pivot = Vector2.up;
            Stretch(content, 0, 1, 0, 0, 0, 0);
            _scroll.content = content;
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(15, 15, 15, 15);
            layout.spacing = 12;
            layout.childForceExpandHeight = false;
            layout.childControlHeight = true;
            layout.childControlWidth = true;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            RectTransform field = Box(_panel, "输入指令", Surface);
            Stretch(field, 0, 0, 14, 36, -122, 84, 1, 0);
            var text = Label(field, "", 19, Ink);
            Stretch(text.rectTransform, 0, 0, 12, 0, -12, 0, 1, 1);
            var hint = Label(field, "输入问题或游戏指令…", 18, Muted);
            Stretch(hint.rectTransform, 0, 0, 12, 0, -12, 0, 1, 1);
            _input = field.gameObject.AddComponent<InputField>();
            _input.textComponent = text;
            _input.customCaretColor = true;
            _input.caretColor = Accent;
            _input.placeholder = hint;
            _input.targetGraphic = field.GetComponent<Image>();
            _input.characterLimit = 1000;
            _input.onEndEdit.AddListener(OnEndEdit);
            _focusedInput = _input;
            _send = MakeButton(_panel, "发送", new Color32(16, 128, 106, 255), SendOrStop);
            Place((RectTransform)_send.transform, Vector2.right, -14, 36, 96, 48);
            var footer = Label(_panel, "Enter 发送    ·    F2 收起    ·    模型会收到对话与工具结果", 15, Muted);
            Place(footer.rectTransform, Vector2.zero, 18, 4, 520, 28);
            Clear();
            _panel.gameObject.SetActive(false);
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F2)) Toggle();
            if (!_panel.gameObject.activeSelf || !_alerts.Active) return;
            if (_alerts.BattleEnded())
            {
                ResetAlerts();
                Add("战局已结束，已取消本局提醒和自动分析。", Muted);
                return;
            }
            var events = _alerts.Take();
            if (events == null) return;
            foreach (var item in events) Add("提醒    " + AIBattleAlerts.Summary(item), Warning);
            if (_remaining == 0 || _request != null || Time.realtimeSinceStartupAsDouble < _nextAnalysis ||
                _input.text.Length != 0 || !string.IsNullOrEmpty(Input.compositionString)) return;
            RunRequest(null, events);
        }

        private Button AlertButton(string title, int left, int width, UnityAction action)
        {
            var button = MakeButton(_panel, title, Surface, action);
            Place((RectTransform)button.transform, Vector2.up, left, -78, width, 38);
            var text = button.GetComponentInChildren<Text>();
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 12;
            text.resizeTextMaxSize = 17;
            return button;
        }

        private void OnRulesChanged()
        {
            if (_remaining > 0) Add("提醒条件已更改，自动分析已关闭。", Muted);
            _remaining = 0;
            RefreshAlerts();
        }

        private void RefreshAlerts()
        {
            _health.GetComponentInChildren<Text>(true).text = _alerts.Label(AIBattleAlerts.Health);
            _wave.GetComponentInChildren<Text>(true).text = _alerts.Label(AIBattleAlerts.Wave);
            _level.GetComponentInChildren<Text>(true).text = _alerts.Label(AIBattleAlerts.Level);
            var label = _auto.GetComponentInChildren<Text>(true);
            label.text = _analyzing ? "停止自动分析" : _remaining > 0 ? $"自动分析 余{_remaining}次" : "自动分析 关";
            label.color = _remaining > 0 || _analyzing ? Warning : Muted;
            _auto.interactable = _alerts.Active && (_request == null || _analyzing);
            _health.interactable = _wave.interactable = _level.interactable = _request == null;
        }

        private void ResetAlerts()
        {
            if (_analyzing) _request?.Cancel();
            _remaining = 0;
            _alerts.Dispose();
            RefreshAlerts();
        }

        private void RefreshMcpStatus()
        {
            var manual = CodexMcpPolicy.Current(false);
            var automatic = CodexMcpPolicy.Current(true);
            if (_request == null) _status.text = "对话 MCP · " + manual.Label;
            _status.color = manual.HasAccess ? Warning : Muted;
            _notice.text = $"自动分析 MCP · {automatic.Label}    每次开启最多 3 次，发送事件和状态";
            _notice.color = automatic.HasAccess ? Warning : Muted;
        }

#if UNITY_EDITOR
        private void OnMcpChanged(bool automatic)
        {
            if (_analyzing == automatic) _request?.Cancel();
            if (automatic) _remaining = 0;
            RefreshMcpStatus();
            RefreshAlerts();
            if (_panel.gameObject.activeSelf)
                Add(automatic ? "自动分析的 MCP 配置已变更，自动分析已关闭。" : "对话的 MCP 配置已变更。", Muted);
        }
#endif

        private void ToggleAnalysis()
        {
            if (_analyzing || _remaining > 0)
            {
                _remaining = 0;
                if (_analyzing) _request.Cancel();
                Add("自动分析已关闭。", Muted);
            }
            else if (_alerts.Active)
            {
                _remaining = 3;
                Add("已开启 Codex 自动分析，每 30 秒最多调用一次，游戏只接收建议。", Muted);
                if (CodexMcpPolicy.Current(true).HasAccess)
                    Add("自动分析可访问个人 MCP 服务，服务权限由各自的配置决定。", Warning);
            }
            RefreshAlerts();
        }

        private void LateUpdate()
        {
            if (!_scrollToEnd || !_panel.gameObject.activeSelf) return;
            Canvas.ForceUpdateCanvases();
            _scroll.verticalNormalizedPosition = 0;
            _scrollToEnd = false;
        }

        private void Toggle()
        {
            bool open = !_panel.gameObject.activeSelf;
            _panel.gameObject.SetActive(open);
            _launcher.gameObject.SetActive(!open);
            if (open)
            {
                var area = ((RectTransform)transform).rect.size;
                _panel.localScale = Vector3.one * Mathf.Clamp01(Mathf.Min((area.x - 44) / 550, (area.y - 44) / 610));
                _scrollToEnd = true;
                RefreshMcpStatus();
                if (_request == null) _input.ActivateInputField();
            }
            else
            {
                _request?.Cancel();
                ResetAlerts();
                if (_allowWrites) ToggleMode();
            }
        }

        private void ToggleMode()
        {
            _allowWrites = !_allowWrites;
            var label = _mode.GetComponentInChildren<Text>(true);
            label.text = _allowWrites ? "允许操作" : "只读模式";
            label.color = _allowWrites ? Warning : Accent;
            Add(_allowWrites ? "已允许 Codex 修改游戏状态，收起窗口后恢复只读。" : "已切换为 AICall 只读模式。", Muted);
        }

        private void Clear()
        {
            ResetAlerts();
            _agent.Clear();
            while (_scroll.content.childCount > 0) RemoveOldest();
            Add("可以问我「当前在哪个场景？」或「战场上还有多少敌人？」", Ink);
            Add("需要切关、暂停或生成敌人时，点击上方「只读模式」开启操作。", Muted);
            Add("点击上方按钮开启本地提醒，或告诉我「血量低于 30% 时提醒我」。收起后取消。", Muted);
            _input.text = "";
        }

        private void OnEndEdit(string value)
        {
            if (_request == null && _panel.gameObject.activeInHierarchy && string.IsNullOrEmpty(Input.compositionString) &&
                (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))) SendOrStop();
        }

        private void SendOrStop()
        {
            if (_request != null)
            {
                if (_analyzing) _remaining = 0;
                _request.Cancel();
                return;
            }
            string message = _input.text.Trim();
            if (message.Length == 0) return;
            _input.text = "";
            Add("你    " + message, Accent);
            RunRequest(message, null);
        }

        private async void RunRequest(string message, Newtonsoft.Json.Linq.JArray events)
        {
            _analyzing = events != null;
            if (_analyzing)
            {
                _remaining--;
                _nextAnalysis = Time.realtimeSinceStartupAsDouble + 30;
            }
            bool completed = false;
            _request = new CancellationTokenSource();
            SetBusy(true);
            try
            {
                string reply = _analyzing ? await _agent.AnalyzeAsync(events, _request.Token)
                    : await _agent.SendAsync(message, _allowWrites, _request.Token);
                if (!this || _request.IsCancellationRequested) return;
                if (_analyzing && _alerts.BattleEnded()) { ResetAlerts(); return; }
                Add((_analyzing ? "战术建议    " : "助手    ") + reply, Ink);
                completed = true;
            }
            catch (OperationCanceledException)
            {
                if (this && !_analyzing) Add("已停止，已执行的游戏操作仍然生效。", Muted);
            }
            catch (AICallException ex) { if (this) Add(ex.Message, Warning); }
            catch (JsonException) { if (this) Add("Codex 返回的数据格式不正确，本轮已停止。", Warning); }
            catch (Exception ex) { if (this) Add($"调用失败（{ex.GetType().Name}），请检查本机 Codex 环境。", Warning); }
            finally
            {
                _request.Dispose();
                _request = null;
                if (_analyzing && !completed) _remaining = 0;
                if (this && _analyzing && completed && _remaining == 0) Add("本次自动分析次数已用完，本地提醒继续生效。", Muted);
                _analyzing = false;
                if (this) SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            _mode.interactable = _clear.interactable = _input.interactable = !busy;
            _send.GetComponentInChildren<Text>(true).text = busy ? "停止" : "发送";
            if (busy) _status.text = _analyzing ? "正在分析战局…" : "正在等待 Codex…";
            else RefreshMcpStatus();
            RefreshAlerts();
            if (!busy && _panel.gameObject.activeSelf) _input.ActivateInputField();
        }

        private void OnProgress(string message)
        {
            if (this) Add(message, Muted);
        }

        private void RemoveOldest()
        {
            var item = _scroll.content.GetChild(0);
            item.gameObject.SetActive(false);
            item.SetParent(null, false);
            Destroy(item.gameObject);
        }

        private void Add(string message, Color color)
        {
            if (_scroll.content.childCount >= 36) RemoveOldest();
            var item = Label(_scroll.content, message, color == Muted ? 16 : 19, color);
            item.alignment = TextAnchor.UpperLeft;
            item.horizontalOverflow = HorizontalWrapMode.Wrap;
            item.lineSpacing = 1.15f;
            _scrollToEnd = true;
        }

        private void OnDisable()
        {
            _request?.Cancel();
            if (_alerts != null && _auto) ResetAlerts();
        }

        private void OnDestroy()
        {
#if UNITY_EDITOR
            CodexMcpPolicy.Changed -= OnMcpChanged;
#endif
            if (_alerts != null)
            {
                _alerts.Changed -= OnRulesChanged;
                _alerts.Dispose();
            }
            if (_agent != null) _agent.Progress -= OnProgress;
            if (_focusedInput == _input) _focusedInput = null;
            _request?.Cancel();
        }

        private static RectTransform Node(Transform parent, string name)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            return rect;
        }

        private static RectTransform Box(Transform parent, string name, Color color)
        {
            RectTransform rect = Node(parent, name);
            rect.gameObject.AddComponent<Image>().color = color;
            return rect;
        }

        private Text Label(Transform parent, string value, int size, Color color)
        {
            var text = Node(parent, "文本").gameObject.AddComponent<Text>();
            text.font = _font;
            text.fontSize = size;
            text.color = color;
            text.supportRichText = false;
            text.raycastTarget = false;
            text.alignment = TextAnchor.MiddleLeft;
            text.text = value;
            return text;
        }

        private Button MakeButton(Transform parent, string value, Color color, UnityAction action)
        {
            var rect = Box(parent, value, color);
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = rect.GetComponent<Image>();
            button.onClick.AddListener(action);
            Text text = Label(rect, value, 18, Ink);
            text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, 0, 0, 0, 0, 0, 0, 1, 1);
            return button;
        }

        private static void Place(RectTransform rect, Vector2 anchor, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(x, y);
        }

        private static void Stretch(RectTransform rect, float x, float y, float left, float bottom,
            float right, float top, float maxX = 1, float maxY = 1)
        {
            rect.anchorMin = new Vector2(x, y);
            rect.anchorMax = new Vector2(maxX, maxY);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(right, top);
        }
    }
}
#endif
