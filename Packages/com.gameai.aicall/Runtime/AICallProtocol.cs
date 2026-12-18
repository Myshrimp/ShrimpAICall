using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GameAI.Calls
{
    public static class AICallProtocol
    {
        internal const int MaxBytes = 65536;

        internal static JObject Parse(string json)
        {
            var request = ParseObject(json);
            if (request["id"] != null && request["id"].Type != JTokenType.String && request["id"].Type != JTokenType.Integer)
                throw AIParameter.Invalid("id", "需要字符串或整数");
            return request;
        }

        public static JObject ParseObject(string json)
        {
            if (string.IsNullOrEmpty(json) || json.Length > MaxBytes)
                throw new AICallException("INVALID_REQUEST", "请求为空或过长");
            using var reader = new JsonTextReader(new StringReader(json))
            {
                DateParseHandling = DateParseHandling.None, MaxDepth = 16
            };
            var request = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new JsonReaderException("多余的 JSON 内容");
            return request;
        }

        internal static string Error(JToken id, string code, string message, string parameter = null)
        {
            var error = new JObject { ["code"] = code, ["message"] = message };
            if (parameter != null) error["parameter"] = parameter;
            return new JObject { ["id"] = id, ["success"] = false, ["error"] = error }.ToString(Formatting.None);
        }

        internal static JToken ToToken(object result)
        {
            var serializer = new JsonSerializer { TypeNameHandling = TypeNameHandling.None };
            serializer.Converters.Add(new VectorConverter());
            serializer.Converters.Add(new StringEnumConverter());
            return result == null ? JValue.CreateNull() : JToken.FromObject(result, serializer);
        }

        internal static string Success(JToken id, object result, string toolVersion = null)
        {
            var value = ToToken(result);
            var response = new JObject { ["id"] = id, ["success"] = true, ["result"] = value };
            if (toolVersion != null) response["toolVersion"] = toolVersion;
            return response.ToString(Formatting.None);
        }

        private sealed class VectorConverter : JsonConverter
        {
            public override bool CanConvert(Type type) => type == typeof(Vector2) || type == typeof(Vector3)
                || typeof(UnityEngine.Object).IsAssignableFrom(type);
            public override object ReadJson(JsonReader reader, Type type, object value, JsonSerializer serializer) =>
                throw new NotSupportedException();
            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                if (value is Vector2 v2) new JObject { ["x"] = v2.x, ["y"] = v2.y }.WriteTo(writer);
                else if (value is Vector3 v3) new JObject { ["x"] = v3.x, ["y"] = v3.y, ["z"] = v3.z }.WriteTo(writer);
                else throw new JsonSerializationException("请返回对象 ID 或数据快照");
            }
        }
    }
}
