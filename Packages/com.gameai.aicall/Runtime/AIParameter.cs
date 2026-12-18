using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameAI.Calls
{
    // 同一份参数定义用于导出 Schema 和绑定，避免两端接受不同的参数。
    internal sealed class AIParameter
    {
        internal readonly JObject Schema = new();
        private readonly Type _type;
        private readonly AIParamAttribute _rule;
        private readonly AIParameter _element;
        private readonly Dictionary<string, AIParameter> _members;
        private readonly MemberInfo _member;
        private readonly bool _nullable;
        private readonly long _integerMin;
        private readonly long _integerMax;

        internal AIParameter(Type type, AIParamAttribute rule, int depth = 0, MemberInfo member = null)
        {
            if (depth > 8) throw new NotSupportedException("参数嵌套超过 8 层或包含循环引用");
            _type = Nullable.GetUnderlyingType(type) ?? type;
            _nullable = _type != type;
            _member = member;
            _rule = rule ?? new AIParamAttribute();
            if (!string.IsNullOrWhiteSpace(_rule.Description)) Schema["description"] = _rule.Description;

            string kind;
            if (_type == typeof(string)) kind = "string";
            else if (_type == typeof(bool)) kind = "boolean";
            else if (_type == typeof(int) || _type == typeof(long)) kind = "integer";
            else if (_type == typeof(float) || _type == typeof(double)) kind = "number";
            else if (_type.IsEnum)
            {
                kind = "string";
                Schema["enum"] = new JArray(Enum.GetNames(_type));
                if (_nullable) ((JArray)Schema["enum"]).Add(JValue.CreateNull());
            }
            else if (typeof(Object).IsAssignableFrom(_type))
            {
                kind = "string";
                Schema["description"] = $"{_rule.Description}（已注册的 {_type.Name} 对象 ID）";
            }
            else if ((_type.IsArray && _type.GetArrayRank() == 1) ||
                     (_type.IsGenericType && _type.GetGenericTypeDefinition() == typeof(List<>)))
            {
                kind = "array";
                _element = new AIParameter(_type.GetElementType() ?? _type.GenericTypeArguments[0], null, depth + 1);
                Schema["items"] = _element.Schema;
                Schema["maxItems"] = 1024;
            }
            else
            {
                if (_type.IsPrimitive || _type.IsGenericType || _type.IsArray || _type.IsAbstract ||
                    _type.IsPointer || _type.IsByRef || _type == typeof(object) ||
                    _type.Assembly == typeof(string).Assembly ||
                    (_type.Assembly == typeof(Vector3).Assembly && _type != typeof(Vector3) && _type != typeof(Vector2)) ||
                    typeof(IEnumerable).IsAssignableFrom(_type) || typeof(Delegate).IsAssignableFrom(_type) ||
                    (!_type.IsValueType && _type.GetConstructor(Type.EmptyTypes) == null))
                    throw new NotSupportedException($"不支持的参数类型 {type}");

                kind = "object";
                _members = new Dictionary<string, AIParameter>(StringComparer.Ordinal);
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
                foreach (var field in _type.GetFields(flags))
                    if (!field.IsInitOnly && !field.IsNotSerialized) AddMember(field, field.FieldType, depth);
                if (_type != typeof(Vector3) && _type != typeof(Vector2))
                    foreach (var property in _type.GetProperties(flags))
                        if (property.GetSetMethod() != null && property.GetIndexParameters().Length == 0)
                            AddMember(property, property.PropertyType, depth);
                if (_members.Count == 0) throw new NotSupportedException($"{type} 无可写字段");
                Schema["properties"] = new JObject(_members.Select(p => new JProperty(p.Key, p.Value.Schema)));
                Schema["required"] = new JArray(_members.Keys);
                Schema["additionalProperties"] = false;
            }

            Schema["type"] = _nullable ? new JArray(kind, "null") : new JValue(kind);
            if (_rule.Min > _rule.Max || double.IsNaN(_rule.Min) || double.IsNaN(_rule.Max) ||
                double.IsPositiveInfinity(_rule.Min) || double.IsNegativeInfinity(_rule.Max))
                throw new NotSupportedException("参数范围无效");
            if (kind == "integer")
            {
                const double upperExclusive = 9223372036854775808d;
                if (_rule.Min >= upperExclusive || _rule.Max < -upperExclusive)
                    throw new NotSupportedException("整数范围无效");
                _integerMin = _rule.Min <= -upperExclusive ? long.MinValue : (long)Math.Ceiling(_rule.Min);
                _integerMax = _rule.Max >= upperExclusive ? long.MaxValue : (long)Math.Floor(_rule.Max);
                if (_type == typeof(int))
                {
                    _integerMin = Math.Max(int.MinValue, _integerMin);
                    _integerMax = Math.Min(int.MaxValue, _integerMax);
                }
                if (_integerMin > _integerMax) throw new NotSupportedException("范围内没有可用整数");
                Schema["minimum"] = _integerMin;
                Schema["maximum"] = _integerMax;
            }
            else if (kind == "number")
            {
                if (_type == typeof(float)) { Schema["minimum"] = -float.MaxValue; Schema["maximum"] = float.MaxValue; }
                if (!double.IsInfinity(_rule.Min)) Schema["minimum"] = _rule.Min;
                if (!double.IsInfinity(_rule.Max)) Schema["maximum"] = _rule.Max;
            }
            else if (!double.IsInfinity(_rule.Min) || !double.IsInfinity(_rule.Max))
                throw new NotSupportedException("只有数值参数可以设置范围");
        }

        private void AddMember(MemberInfo member, Type type, int depth)
        {
            _members.Add(member.Name, new AIParameter(type, member.GetCustomAttribute<AIParamAttribute>(), depth + 1, member));
        }

        internal object Bind(JToken token, string path, AICallRegistry registry)
        {
            if (token == null) throw Invalid(path, "缺少必填参数");
            if (_nullable && token.Type == JTokenType.Null) return null;
            if (_type == typeof(bool) && token.Type == JTokenType.Boolean) return (bool)token;
            if (token.Type == JTokenType.String)
            {
                var value = (string)token;
                if (_type == typeof(string)) return value;
                if (_type.IsEnum && Enum.IsDefined(_type, value)) return Enum.Parse(_type, value);
                if (typeof(Object).IsAssignableFrom(_type)) return registry.Resolve(value, _type, path);
            }
            if (token.Type == JTokenType.Integer && (_type == typeof(long) || _type == typeof(int)))
            {
                long integer;
                try { integer = (long)token; }
                catch (OverflowException) { throw Invalid(path, "数值超出类型范围"); }
                if (integer < _integerMin || integer > _integerMax)
                    throw Invalid(path, $"数值应在 {_integerMin} 到 {_integerMax} 之间");
                if (_type == typeof(int)) return (int)integer;
                return integer;
            }
            if ((token.Type == JTokenType.Integer || token.Type == JTokenType.Float) &&
                (_type == typeof(double) || _type == typeof(float)))
            {
                try
                {
                    double n = (double)token;
                    if (double.IsInfinity(n) || double.IsNaN(n) || n < _rule.Min || n > _rule.Max)
                        throw Invalid(path, $"数值应在 {_rule.Min} 到 {_rule.Max} 之间");
                    if (_type == typeof(double)) return n;
                    if (Math.Abs(n) <= float.MaxValue) return (float)n;
                }
                catch (OverflowException) { throw Invalid(path, "数值超出类型范围"); }
            }
            if (_element != null && token is JArray array)
            {
                if (array.Count > 1024) throw Invalid(path, "数组最多允许 1024 项");
                IList list = _type.IsArray ? Array.CreateInstance(_type.GetElementType(), array.Count)
                    : (IList)Activator.CreateInstance(_type);
                for (int i = 0; i < array.Count; i++)
                {
                    object item = _element.Bind(array[i], $"{path}[{i}]", registry);
                    if (_type.IsArray) list[i] = item;
                    else list.Add(item);
                }
                return list;
            }
            if (_members != null && token is JObject obj)
            {
                foreach (var prop in obj.Properties())
                    if (!_members.ContainsKey(prop.Name)) throw Invalid(path + "." + prop.Name, "未知字段");
                object result = Activator.CreateInstance(_type);
                foreach (var entry in _members)
                {
                    object value = entry.Value.Bind(obj[entry.Key], path + "." + entry.Key, registry);
                    if (entry.Value._member is FieldInfo field) field.SetValue(result, value);
                    else ((PropertyInfo)entry.Value._member).SetValue(result, value);
                }
                return result;
            }
            throw Invalid(path, $"需要 {_type.Name} 类型的有效值");
        }

        internal static AICallException Invalid(string path, string message) =>
            new("INVALID_ARGUMENT", $"{path}：{message}", path);
    }
}
