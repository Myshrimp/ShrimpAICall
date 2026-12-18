using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameAI.Calls
{
    internal sealed class AICallDescriptor
    {
        internal readonly string Name;
        internal readonly AICallAttribute Attribute;
        internal readonly MethodInfo Method;
        internal readonly JObject Schema;
        private readonly ParameterInfo[] _parameters;
        private readonly Dictionary<string, AIParameter> _bindings = new();

        internal AICallDescriptor(MethodInfo method, AICallAttribute attribute)
        {
            Method = method;
            Attribute = attribute;
            Name = attribute.Name ?? method.Name;
            Type result = method.ReturnType;
            if (method.IsGenericMethod || method.IsSpecialName || result.IsByRef || result.IsPointer ||
                (result == typeof(void) && method.IsDefined(typeof(AsyncStateMachineAttribute), false)) ||
                (result.FullName?.StartsWith("System.Threading.Tasks.ValueTask", StringComparison.Ordinal) ?? false))
                throw new NotSupportedException("不支持泛型方法、特殊方法、引用返回、async void 或 ValueTask");

            var properties = new JObject();
            var required = new JArray();
            _parameters = method.GetParameters();
            foreach (var parameter in _parameters)
            {
                if (parameter.IsOut || parameter.ParameterType.IsByRef || string.IsNullOrEmpty(parameter.Name))
                    throw new NotSupportedException("不支持 ref、in、out 或无名称参数");
                var binding = new AIParameter(parameter.ParameterType, parameter.GetCustomAttribute<AIParamAttribute>());
                _bindings.Add(parameter.Name, binding);
                if (!parameter.HasDefaultValue) required.Add(parameter.Name);
                else if (parameter.DefaultValue != null)
                {
                    var value = parameter.DefaultValue.GetType().IsEnum
                        ? new JValue(parameter.DefaultValue.ToString()) : JToken.FromObject(parameter.DefaultValue);
                    binding.Bind(value, parameter.Name, null);
                    binding.Schema["default"] = value;
                }
                properties.Add(parameter.Name, binding.Schema);
            }
            Schema = new JObject
            {
                ["type"] = "object", ["properties"] = properties,
                ["required"] = required, ["additionalProperties"] = false
            };
        }

        internal object[] Bind(JObject arguments, AICallRegistry registry)
        {
            foreach (var prop in arguments.Properties())
                if (!_bindings.ContainsKey(prop.Name)) throw AIParameter.Invalid(prop.Name, "未知参数");
            object[] values = new object[_parameters.Length];
            for (int i = 0; i < values.Length; i++)
            {
                var parameter = _parameters[i];
                JToken token = arguments[parameter.Name];
                values[i] = token == null && parameter.HasDefaultValue ? parameter.DefaultValue :
                    _bindings[parameter.Name].Bind(token, parameter.Name, registry);
            }
            return values;
        }

        internal JObject Describe(string name)
        {
            string description = string.IsNullOrWhiteSpace(Attribute.Description) ? Name : Attribute.Description;
            if (!string.IsNullOrEmpty(Attribute.Returns)) description += "。返回" + Attribute.Returns;
            return new JObject { ["name"] = name, ["description"] = description,
                ["parameters"] = Schema.DeepClone(), ["readOnly"] = Attribute.ReadOnly };
        }
    }

    internal sealed class AICallRegistry
    {
        internal sealed class Tool
        {
            internal readonly List<object> Targets = new();
            internal object Target => Descriptor.Method.IsStatic ? null : Targets[0];
            internal AICallDescriptor Descriptor;
            internal bool Registered = true;
            internal bool LastAvailable;
            internal AIEntity Owner;
            internal bool Available
            {
                get
                {
                    if (!Registered) return false;
                    foreach (var target in Targets)
                        if (IsAvailable(target, Owner)) return true;
                    return false;
                }
            }
        }

        internal readonly AIStateRegistry States;
        internal readonly AIEventRegistry Events;
        private readonly AIEntity _owner;
        private readonly Dictionary<Type, List<AICallDescriptor>> _cache;

        internal AICallRegistry(AICallRegistry shared = null, AIEntity owner = null)
        {
            _owner = owner;
            _cache = shared?._cache ?? new Dictionary<Type, List<AICallDescriptor>>();
            States = new AIStateRegistry(shared?.States, owner);
            if (shared == null) Events = new AIEventRegistry();
        }

        internal static bool IsAvailable(object target, AIEntity owner)
        {
            if (target is Object obj && !obj || target is Behaviour behaviour && !behaviour.isActiveAndEnabled) return false;
            if (!ReferenceEquals(owner, null) && (!owner || !owner.isActiveAndEnabled)) return false;
            return !(target is MonoBehaviour component) || ReferenceEquals(AIEntity.OwnerOf(component), owner);
        }

        internal void Retire()
        {
            foreach (var tool in _tools.Values) tool.Registered = false;
        }

        internal string EntityVersion => _owner ? _owner.Version : null;
        internal void Changed() => System.Threading.Interlocked.Increment(ref _revision);

        private readonly Dictionary<string, Tool> _tools = new(StringComparer.Ordinal);
        private readonly Dictionary<string, object> _objects = new(StringComparer.Ordinal);
        private static readonly Regex ValidName = new(@"\A[a-zA-Z0-9_-]{1,64}\z");
        private int _revision;
        internal int Revision => System.Threading.Volatile.Read(ref _revision);

        private List<AICallDescriptor> Describe(Type type)
        {
            if (_cache.TryGetValue(type, out var items)) return items;
            items = new List<AICallDescriptor>();
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            foreach (var method in type.GetMethods(flags))
            {
                var attribute = method.GetCustomAttribute<AICallAttribute>(false);
                if (attribute == null) continue;
                try { items.Add(new AICallDescriptor(method, attribute)); }
                catch (Exception ex) { Debug.LogError($"[AICall] 跳过 {type.Name}.{method.Name}，{ex.Message}"); }
            }
            _cache.Add(type, items);
            return items;
        }

        internal void Register(object target, string objectId = null)
        {
            if (target == null || target is Object obj && !obj) throw new ArgumentNullException(nameof(target));
            var methods = Describe(target.GetType());
            var states = States.Describe(target.GetType());
            bool hasEvents = Events != null && AIEventRegistry.HasEvents(target.GetType());
            if (methods.Count == 0 && states.Count == 0 && !hasEvents && objectId == null) return;
            if (objectId != null && (!ValidName.IsMatch(objectId) ||
                _objects.TryGetValue(objectId, out var old) && !ReferenceEquals(old, target)))
                throw new ArgumentException($"对象 ID 无效或已注册：{objectId}");
            if (objectId == null && _objects.Values.Any(value => ReferenceEquals(target, value))) return;
            var pending = new Dictionary<string, Tool>();
            List<Tool> shared = null;
            foreach (var method in methods)
            {
                string name = objectId == null ? method.Name : objectId + "_" + method.Name;
                if (!ValidName.IsMatch(name) || pending.ContainsKey(name))
                    throw new ArgumentException($"工具名无效或重复：{name}");
                if (_tools.TryGetValue(name, out var tool))
                {
                    if (tool.Descriptor.Method == method.Method)
                    {
                        if (tool.Targets.Any(item => ReferenceEquals(item, target))) continue;
                        if (method.Method.IsStatic)
                        {
                            (shared ??= new List<Tool>()).Add(tool);
                            continue;
                        }
                    }
                    throw new ArgumentException($"工具名冲突：{name}，请指定独立对象 ID");
                }
                var addition = new Tool { Descriptor = method, Owner = _owner };
                addition.Targets.Add(target);
                addition.LastAvailable = addition.Available;
                pending.Add(name, addition);
            }
            var pendingStates = States.Prepare(target, objectId, states);
            bool newObject = objectId != null && !_objects.ContainsKey(objectId);
            if (newObject)
            {
                if (_objects.Values.Any(value => ReferenceEquals(value, target)))
                    throw new ArgumentException("对象已绑定其他 ID");
                Unregister(target);
                _objects.Add(objectId, target);
            }
            bool addedEvents = hasEvents && Events.Register(target, objectId);
            if (shared != null)
                foreach (var tool in shared) tool.Targets.Add(target);
            if (shared == null && !newObject && !addedEvents && pending.Count == 0 && pendingStates.Count == 0) return;
            States.Add(pendingStates);
            foreach (var pair in pending) _tools.Add(pair.Key, pair.Value);
            System.Threading.Interlocked.Increment(ref _revision);
        }

        internal void Unregister(object target)
        {
            var names = new List<string>();
            bool removed = false;
            foreach (var pair in _tools)
            {
                var targets = pair.Value.Targets;
                if (targets.RemoveAll(item => ReferenceEquals(item, target)) == 0) continue;
                removed = true;
                if (targets.Count == 0) names.Add(pair.Key);
            }
            var ids = _objects.Where(p => ReferenceEquals(p.Value, target)).Select(p => p.Key).ToList();
            foreach (string name in names)
            {
                _tools[name].Registered = false;
                _tools.Remove(name);
            }
            foreach (string id in ids) _objects.Remove(id);
            bool removedEvents = Events?.Unregister(target) == true;
            if (States.Unregister(target) || removedEvents || removed || ids.Count > 0) System.Threading.Interlocked.Increment(ref _revision);
        }

        internal void Prune()
        {
            var removed = _tools.Values.SelectMany(t => t.Targets).Concat(_objects.Values).Concat(States.Targets)
                .Concat(Events?.Targets ?? Enumerable.Empty<object>())
                .OfType<Object>().Distinct().Where(target => !target ||
                    target is MonoBehaviour component && !ReferenceEquals(AIEntity.OwnerOf(component), _owner)).ToList();
            foreach (var target in removed) Unregister(target);
        }

        internal void RefreshAvailability()
        {
            Prune();
            if (States.RefreshAvailability()) System.Threading.Interlocked.Increment(ref _revision);
            foreach (var tool in _tools.Values)
            {
                bool available = tool.Available;
                if (available == tool.LastAvailable) continue;
                tool.LastAvailable = available;
                System.Threading.Interlocked.Increment(ref _revision);
            }
        }

        internal object Resolve(string id, Type type, string path)
        {
            if (_objects.TryGetValue(id, out var value) && type.IsInstanceOfType(value) &&
                value is Object && IsAvailable(value, _owner))
                return value;
            throw AIParameter.Invalid(path, "目标对象不可用或类型不匹配");
        }

        internal Tool Find(string name, bool allowWrites)
        {
            if (!_tools.TryGetValue(name, out var tool) || !tool.Available) return null;
            if (!allowWrites && !tool.Descriptor.Attribute.ReadOnly)
                throw new AICallException("FORBIDDEN", "当前连接只允许查询");
            return tool;
        }

        internal JArray List(bool allowWrites)
        {
            RefreshAvailability();
            return new JArray(_tools.Where(p => p.Value.Available && (allowWrites || p.Value.Descriptor.Attribute.ReadOnly))
                .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value.Descriptor.Describe(p.Key)));
        }
    }
}
