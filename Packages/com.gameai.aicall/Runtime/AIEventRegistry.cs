using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GameAI.Calls
{
    internal sealed class AIEventRegistry
    {
        private sealed class Binding
        {
            internal object Target;
            internal EventInfo Member;
            internal Delegate Handler;
            internal string Description;
        }

        private static readonly Dictionary<Type, List<(EventInfo member, AIEventAttribute attr)>> Cache = new();
        private static readonly Regex Key = new(@"\A[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*\z");
        private readonly SortedDictionary<string, Binding> _bindings = new(StringComparer.Ordinal);
        private readonly AIEntity _owner;

        internal AIEventRegistry(AIEntity owner = null) => _owner = owner;
        internal IEnumerable<object> Targets => _bindings.Values.Select(b => b.Target);
        internal static bool Valid(string name) => name != null && name.Length <= 128 && Key.IsMatch(name);

        internal static bool HasEvents(Type type)
        {
            if (Cache.TryGetValue(type, out var events)) return events.Count > 0;
            events = new();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var member in type.GetEvents(flags))
            {
                var attr = member.GetCustomAttribute<AIEventAttribute>(false);
                if (attr == null) continue;
                if (member.EventHandlerType != typeof(Action) && member.EventHandlerType != typeof(Action<JObject>))
                {
                    Debug.LogError($"[AIEvent] 跳过 {type.Name}.{member.Name}，仅支持 Action 和 Action<JObject>");
                    continue;
                }
                events.Add((member, attr));
            }
            Cache.Add(type, events);
            return events.Count > 0;
        }

        internal bool Register(object target, string objectId = null)
        {
            bool changed = false;
            if (!HasEvents(target.GetType())) return false;
            foreach (var (member, attr) in Cache[target.GetType()])
            {
                string name = attr.Name ?? member.Name;
                if (objectId != null) name = objectId + "." + name;
                if (_bindings.TryGetValue(name, out var current) &&
                    ReferenceEquals(target, current.Target) && current.Member == member) continue;
                if (current != null || !Valid(name) || name == "call")
                {
                    Debug.LogError($"[AIEvent] 事件名无效、重复或已保留：{name}");
                    continue;
                }

                var binding = new Binding { Target = target, Member = member, Description = attr.Description };
                void Emit(JObject data)
                {
                    try
                    {
                        var center = AICallCenter.Instance;
                        if (ReferenceEquals(center, null) || binding.Handler == null) return;
                        center.CheckThread();
                        if (AICallRegistry.IsAvailable(target, _owner))
                            center.Publish(name, data, _owner?.BoundId, _owner?.Version);
                    }
                    catch (Exception ex) { Debug.LogException(ex); }
                }
                binding.Handler = member.EventHandlerType == typeof(Action)
                    ? (Delegate)(Action)(() => Emit(null)) : (Action<JObject>)Emit;
                try
                {
                    member.GetAddMethod(true).Invoke(target, new object[] { binding.Handler });
                    _bindings.Add(name, binding);
                    changed = true;
                }
                catch (Exception ex) { binding.Handler = null; Debug.LogException(ex); }
            }
            return changed;
        }

        internal bool Unregister(object target) => Remove(_bindings.Where(p => ReferenceEquals(p.Value.Target, target))
            .Select(p => p.Key).ToArray());

        internal void PruneComponents()
        {
            foreach (var target in Targets.OfType<MonoBehaviour>().Distinct().ToArray())
                if (!target || !ReferenceEquals(AIEntity.OwnerOf(target), _owner)) Unregister(target);
        }

        internal void Clear() => Remove(_bindings.Keys.ToArray());

        private bool Remove(string[] names)
        {
            foreach (string name in names)
            {
                var binding = _bindings[name];
                _bindings.Remove(name);
                var handler = binding.Handler;
                binding.Handler = null;
                try { binding.Member.GetRemoveMethod(true).Invoke(binding.Target, new object[] { handler }); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
            return names.Length > 0;
        }

        internal JArray List()
        {
            var result = new JArray();
            foreach (var pair in _bindings)
                if (AICallRegistry.IsAvailable(pair.Value.Target, _owner))
                    result.Add(new JObject { ["name"] = pair.Key, ["description"] = pair.Value.Description });
            return result;
        }
    }
}
