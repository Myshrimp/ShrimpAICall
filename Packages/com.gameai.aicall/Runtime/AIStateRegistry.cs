using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace GameAI.Calls
{
    internal sealed class AIStateRegistry
    {
        internal sealed class Definition
        {
            internal AIStateAttribute Attribute;
            internal string Name;
            internal Type ValueType;
            internal MemberInfo Member;
        }

        internal sealed class Entry
        {
            internal Definition Definition;
            internal object Target;
            internal bool LastAvailable;
            internal AIEntity Owner;
            internal bool Available => AICallRegistry.IsAvailable(Target, Owner);
            private JToken _cached;
            private long _cachedAt;
            private int _cachedBytes;

            internal JToken Read(string name, ref int cacheHits, ref int remaining)
            {
                int ttl = Definition.Attribute.CacheMilliseconds;
                if (_cached != null && (Stopwatch.GetTimestamp() - _cachedAt) * 1000.0 / Stopwatch.Frequency < ttl)
                {
                    cacheHits++;
                    Consume(_cachedBytes, ref remaining);
                    return _cached.DeepClone();
                }
                JToken token;
                try
                {
                    object value = Definition.Member switch
                    {
                        FieldInfo field => field.GetValue(Target),
                        PropertyInfo property => property.GetValue(Target),
                        MethodInfo method => method.Invoke(Target, null),
                        _ => throw new InvalidOperationException()
                    };
                    if (value != null && Unsupported(value.GetType()))
                        throw new InvalidOperationException("状态必须返回同步数据快照");
                    token = AICallProtocol.ToToken(value);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex);
                    throw new AICallException("STATE_READ_FAILED", "状态读取失败，请检查 Unity 日志", name);
                }
                int bytes = Encoding.UTF8.GetByteCount(token.ToString(Formatting.None));
                Consume(bytes, ref remaining);
                if (ttl > 0)
                {
                    _cached = token.DeepClone();
                    _cachedBytes = bytes;
                    _cachedAt = Stopwatch.GetTimestamp();
                }
                return token;
            }

            internal bool Refresh()
            {
                bool available = Available;
                if (LastAvailable == available) return false;
                LastAvailable = available;
                _cached = null;
                return true;
            }
        }

        private static readonly Regex ValidName = new(@"\A[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*\z");
        private readonly Dictionary<Type, List<Definition>> _cache;
        private readonly AIEntity _owner;

        internal AIStateRegistry(AIStateRegistry shared, AIEntity owner)
        {
            _cache = shared?._cache ?? new Dictionary<Type, List<Definition>>();
            _owner = owner;
        }
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        internal IEnumerable<object> Targets => _entries.Values.Select(e => e.Target);

        private static bool Unsupported(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type == typeof(void) || type.IsByRef || type.IsPointer ||
                typeof(Object).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type) ||
                typeof(Task).IsAssignableFrom(type) || typeof(IEnumerator).IsAssignableFrom(type) ||
                (type.FullName?.StartsWith("System.Threading.Tasks.ValueTask", StringComparison.Ordinal) ?? false) ||
                type.FullName == "Friflo.Engine.ECS.Entity" || type.FullName == "Friflo.Engine.ECS.EntityStore";
        }

        internal List<Definition> Describe(Type type)
        {
            if (_cache.TryGetValue(type, out var definitions)) return definitions;
            definitions = new List<Definition>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (var member in type.GetMembers(flags))
            {
                var attribute = member.GetCustomAttribute<AIStateAttribute>(false);
                if (attribute == null) continue;
                Type valueType = member switch
                {
                    FieldInfo f => f.FieldType,
                    PropertyInfo p when p.GetGetMethod(true) != null && p.GetIndexParameters().Length == 0 => p.PropertyType,
                    MethodInfo m when !m.IsSpecialName && !m.IsGenericMethod && m.GetParameters().Length == 0 => m.ReturnType,
                    _ => null
                };
                if (valueType == null || Unsupported(valueType) || attribute.CacheMilliseconds < 0 ||
                    attribute.Group != null && !ValidName.IsMatch(attribute.Group))
                {
                    Debug.LogError($"[AIState] 跳过 {type.Name}.{member.Name}，请检查同步返回值、参数、分组和缓存时间");
                    continue;
                }
                definitions.Add(new Definition { Attribute = attribute, Name = attribute.Name ?? member.Name,
                    ValueType = valueType, Member = member });
            }
            _cache.Add(type, definitions);
            return definitions;
        }

        internal Dictionary<string, Entry> Prepare(object target, string id, List<Definition> definitions)
        {
            var pending = new Dictionary<string, Entry>(StringComparer.Ordinal);
            foreach (var definition in definitions)
            {
                string name = id == null ? definition.Name : id + "." + definition.Name;
                if (name.Length > 128 || !ValidName.IsMatch(name) || pending.ContainsKey(name))
                    throw new ArgumentException($"状态名无效或重复：{name}");
                if (_entries.TryGetValue(name, out var old))
                {
                    if (ReferenceEquals(old.Target, target) && old.Definition == definition) continue;
                    throw new ArgumentException($"状态名冲突：{name}，请指定独立对象 ID");
                }
                pending.Add(name, new Entry { Target = target, Definition = definition,
                    Owner = _owner, LastAvailable = AICallRegistry.IsAvailable(target, _owner) });
            }
            return pending;
        }

        internal void Add(Dictionary<string, Entry> pending)
        {
            foreach (var pair in pending) _entries.Add(pair.Key, pair.Value);
        }

        internal bool Unregister(object target)
        {
            var names = _entries.Where(p => ReferenceEquals(p.Value.Target, target)).Select(p => p.Key).ToList();
            foreach (string name in names) _entries.Remove(name);
            return names.Count > 0;
        }

        internal bool RefreshAvailability()
        {
            bool changed = false;
            foreach (var entry in _entries.Values) changed |= entry.Refresh();
            return changed;
        }

        private static void Consume(int bytes, ref int remaining)
        {
            remaining -= bytes;
            if (remaining < 0) throw new AICallException("STATE_TOO_LARGE", "状态超过 64 KiB，请缩小查询范围");
        }

        internal JArray List()
        {
            var result = new JArray();
            foreach (var pair in _entries.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!pair.Value.Available) continue;
                var d = pair.Value.Definition;
                result.Add(new JObject { ["name"] = pair.Key, ["description"] = d.Attribute.Description,
                    ["group"] = d.Attribute.Group, ["type"] = d.ValueType.Name,
                    ["autoInclude"] = d.Attribute.AutoInclude, ["cacheMilliseconds"] = d.Attribute.CacheMilliseconds });
            }
            int remaining = AICallProtocol.MaxBytes;
            Consume(Encoding.UTF8.GetByteCount(result.ToString(Formatting.None)), ref remaining);
            return result;
        }

        internal JObject Read(int revision, string[] names, string group, bool context)
        {
            var watch = Stopwatch.StartNew();
            if (names != null && (group != null || names.Length == 0 || names.Length > 128))
                throw AIParameter.Invalid("names", "请单独指定 1 到 128 个状态名");
            if (group != null && !ValidName.IsMatch(group)) throw AIParameter.Invalid("group", "分组名无效");
            var selected = names ?? _entries.Where(p => p.Value.Available &&
                (!context || p.Value.Definition.Attribute.AutoInclude) &&
                (group == null || p.Value.Definition.Attribute.Group == group))
                .Select(p => p.Key).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            if (group != null && selected.Length == 0)
                throw new AICallException("STATE_NOT_FOUND", "分组不存在或没有可用状态", group);
            var states = new JObject();
            int hits = 0;
            int remaining = AICallProtocol.MaxBytes - 2;
            foreach (string name in selected)
            {
                if (string.IsNullOrEmpty(name) || states.ContainsKey(name))
                    throw AIParameter.Invalid("names", "状态名不能为空或重复");
                if (!_entries.TryGetValue(name, out var entry) || !entry.Available)
                    throw new AICallException("STATE_NOT_FOUND", "状态不存在或目标不可用", name);
                remaining -= name.Length + (states.Count == 0 ? 3 : 4);
                states.Add(name, entry.Read(name, ref hits, ref remaining));
            }
            return new JObject { ["revision"] = revision, ["frame"] = Time.frameCount,
                ["capturedAtMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["states"] = states,
                ["cacheHits"] = hits, ["elapsedMs"] = watch.Elapsed.TotalMilliseconds };
        }
    }
}
