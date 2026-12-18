#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
using System;
using System.Collections.Generic;
#if UNITY_EDITOR
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
#endif

namespace GameAI.Example
{
    public enum CodexMcpMode { Isolated, AllowList, Full }

    public sealed class CodexMcpPolicy
    {
        public CodexMcpMode Mode { get; }
        public IReadOnlyList<string> Allowed { get; }
        public bool HasAccess => Mode == CodexMcpMode.Full || Mode == CodexMcpMode.AllowList && Allowed.Count > 0;
        public string Label => Mode switch
        {
            CodexMcpMode.Full => "完整",
            CodexMcpMode.AllowList => $"白名单 {Allowed.Count}",
            _ => "隔离"
        };

        private CodexMcpPolicy(CodexMcpMode mode, string names)
        {
            Mode = mode;
            Allowed = Array.AsReadOnly(names.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
        }

        internal bool Allows(string name)
        {
            if (Mode == CodexMcpMode.Full) return true;
            if (Mode == CodexMcpMode.AllowList)
                foreach (string allowed in Allowed)
                    if (allowed == name) return true;
            return false;
        }

#if UNITY_EDITOR
        private static string Key(bool automatic) => automatic ? "GameAI.Example.Codex.AutoMcp" : "GameAI.Example.Codex.ChatMcp";

        public static CodexMcpPolicy Current(bool automatic)
        {
            string key = Key(automatic);
            return new CodexMcpPolicy((CodexMcpMode)SessionState.GetInt(key, 0), SessionState.GetString(key + ".Names", ""));
        }

        public static void Set(bool automatic, CodexMcpMode mode, IEnumerable<string> names)
        {
            string key = Key(automatic);
            SessionState.SetInt(key, (int)mode);
            SessionState.SetString(key + ".Names", string.Join(",", names));
            Changed?.Invoke(automatic);
        }

        internal static event Action<bool> Changed;

        public static Task<string[]> ListServersAsync(CancellationToken token) => LocalCodex.ListServersAsync(token);
#else
        public static CodexMcpPolicy Current(bool automatic) => new(CodexMcpMode.Isolated, "");
#endif
    }
}
#endif
