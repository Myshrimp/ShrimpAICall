using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using GameAI.Calls;
using GameAI.Calls.Editor;
using UnityEditor;
using UnityEngine;

namespace GameAI.Example.Editor
{
    [InitializeOnLoad]
    internal static class CodexMcpPanel
    {
        private static readonly string[] Modes = { "隔离", "白名单", "完整" };
        private static readonly CancellationTokenSource Lifetime = new();
        private static bool _expanded;
        private static bool _loading;
        private static string[] _servers;
        private static string _error;

        static CodexMcpPanel()
        {
            AICallCenterEditor.DrawProjectOptions += Draw;
            AssemblyReloadEvents.beforeAssemblyReload += Lifetime.Cancel;
            EditorApplication.quitting += Lifetime.Cancel;
        }

        private static void Draw()
        {
            var manual = CodexMcpPolicy.Current(false);
            var automatic = CodexMcpPolicy.Current(true);
            _expanded = EditorGUILayout.Foldout(_expanded,
                $"个人 MCP · 对话 {manual.Label} / 自动分析 {automatic.Label}", true);
            if (!_expanded) return;
            EditorGUILayout.HelpBox("仅本次编辑器会话有效。AICall 的只读开关不能限制 MCP 服务的权限。切换设置会取消对应请求。",
                MessageType.Info);
            DrawMode(false, manual);
            DrawMode(true, automatic);
            if (manual.Mode != CodexMcpMode.AllowList && automatic.Mode != CodexMcpMode.AllowList) return;

            using (new EditorGUI.DisabledScope(_loading))
                if (GUILayout.Button(_loading ? "正在查询本机 Codex…" : "刷新已启用的 MCP 服务")) Refresh();
            if (_error != null) EditorGUILayout.HelpBox(_error, MessageType.Error);

            var names = new SortedSet<string>(_servers ?? Array.Empty<string>(), StringComparer.Ordinal);
            names.UnionWith(manual.Allowed);
            names.UnionWith(automatic.Allowed);
            if (_servers != null && _servers.Length == 0)
                EditorGUILayout.HelpBox("个人 CLI 未启用 MCP 服务。", MessageType.Info);
            EditorGUILayout.LabelField("按服务名精确匹配，未勾选时全部隔离。", EditorStyles.wordWrappedMiniLabel);
            foreach (string name in names)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool missing = _servers != null && !_servers.Contains(name);
                    EditorGUILayout.LabelField(name + (missing ? "（未启用）" : ""), EditorStyles.wordWrappedLabel);
                    DrawToggle(false, manual, name, missing);
                    DrawToggle(true, automatic, name, missing);
                }
            }
        }

        private static void DrawMode(bool automatic, CodexMcpPolicy policy)
        {
            var mode = (CodexMcpMode)EditorGUILayout.Popup(automatic ? "AIEvent 自动分析" : "手动对话",
                (int)policy.Mode, Modes);
            if (mode != policy.Mode) CodexMcpPolicy.Set(automatic, mode, policy.Allowed);
            if (mode == CodexMcpMode.Full)
                EditorGUILayout.HelpBox("完整模式继承个人 CLI 已启用的 MCP 服务，包括以后新增的服务。", MessageType.Warning);
            if (automatic && mode != CodexMcpMode.Isolated)
                EditorGUILayout.HelpBox("自动分析可能把事件和状态发给外部服务。请只开放可信的只读服务。修改后需要重新开启自动分析。",
                    MessageType.Warning);
        }

        private static void DrawToggle(bool automatic, CodexMcpPolicy policy, string name, bool missing)
        {
            if (policy.Mode != CodexMcpMode.AllowList) return;
            bool allowed = policy.Allowed.Contains(name);
            using (new EditorGUI.DisabledScope(missing && !allowed))
            {
                bool next = EditorGUILayout.ToggleLeft(automatic ? "自动" : "对话", allowed, GUILayout.Width(56));
                if (next == allowed) return;
                var names = new SortedSet<string>(policy.Allowed, StringComparer.Ordinal);
                if (next) names.Add(name);
                else names.Remove(name);
                CodexMcpPolicy.Set(automatic, policy.Mode, names);
            }
        }

        private static async void Refresh()
        {
            _loading = true;
            _error = null;
            try { _servers = await CodexMcpPolicy.ListServersAsync(Lifetime.Token); }
            catch (OperationCanceledException) { }
            catch (AICallException ex) { _error = ex.Message; }
            catch (Exception) { _error = "无法获取个人 MCP 配置，请检查本机 Codex CLI。"; }
            finally { _loading = false; }
        }
    }
}
