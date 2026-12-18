using UnityEditor;
using UnityEngine;

namespace GameAI.Calls.Editor
{
    public sealed class AICallWindow : EditorWindow
    {
        private UnityEditor.Editor _inspector;
        private Vector2 _scroll;

        [MenuItem("Window/AICall/调试窗口")]
        private static void Open() => GetWindow<AICallWindow>("AICall");

        private void OnGUI()
        {
            var center = AICallCenter.Instance;
            if (!Application.isPlaying || !center)
            {
                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                AICallCenterEditor.DrawExtensions();
                EditorGUILayout.LabelField("本机 HTTP", EditorStyles.boldLabel);
                AICallCenterEditor.DrawStartupOptions();
                EditorGUILayout.HelpBox("运行时需要 AICallCenter。Demo 启动器会自动创建，其他项目可挂在场景根对象上。", MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }
            UnityEditor.Editor.CreateCachedEditor(center, typeof(AICallCenterEditor), ref _inspector);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            _inspector.OnInspectorGUI();
            EditorGUILayout.EndScrollView();
        }

        private void OnInspectorUpdate()
        {
            if (!_inspector || _inspector.target != AICallCenter.Instance || _inspector.RequiresConstantRepaint())
                Repaint();
        }

        private void OnDisable()
        {
            if (_inspector) DestroyImmediate(_inspector);
        }
    }
}
