using System;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace GameAI.Calls
{
    public sealed class AIEventCondition
    {
        private readonly string _field;
        private readonly string _op;
        private readonly double _value;
        private readonly string _previousField;

        public AIEventCondition(string field, string op, double value, string previousField = null)
        {
            if (!AIEventRegistry.Valid(field)) throw AIParameter.Invalid("field", "需要有效的数据字段名");
            if (previousField != null && (!AIEventRegistry.Valid(previousField) || previousField == field))
                throw AIParameter.Invalid("previousField", "需要不同的有效字段名");
            if (op != "gt" && op != "gte" && op != "lt" && op != "lte" && op != "eq")
                throw AIParameter.Invalid("op", "仅支持 gt、gte、lt、lte、eq");
            if (double.IsNaN(value) || double.IsInfinity(value)) throw AIParameter.Invalid("value", "需要有限数值");
            _field = field;
            _op = op;
            _value = value;
            _previousField = previousField;
        }

        private static bool Number(JToken token, out double value)
        {
            value = 0;
            if (token == null || token.Type != JTokenType.Integer && token.Type != JTokenType.Float) return false;
            if (token is JValue number && number.Value is IConvertible convertible)
                value = convertible.ToDouble(CultureInfo.InvariantCulture);
            else if (!double.TryParse(token.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return false;
            return !double.IsInfinity(value) && !double.IsNaN(value);
        }

        private bool Compare(double current) => _op switch
        {
            "gt" => current > _value,
            "gte" => current >= _value,
            "lt" => current < _value,
            "lte" => current <= _value,
            _ => current == _value
        };

        internal bool Matches(JObject data) =>
            Number(data[_field], out double current) && Compare(current) &&
            (_previousField == null || Number(data[_previousField], out double previous) && !Compare(previous));

        internal static AIEventCondition Parse(JToken token)
        {
            if (token == null) return null;
            if (!(token is JObject obj)) throw AIParameter.Invalid("condition", "需要条件对象");
            foreach (var property in obj.Properties())
                if (property.Name != "field" && property.Name != "op" && property.Name != "value" &&
                    property.Name != "previousField") throw AIParameter.Invalid(property.Name, "未知条件字段");
            if (obj["field"]?.Type != JTokenType.String || obj["op"]?.Type != JTokenType.String ||
                obj["previousField"] != null && obj["previousField"].Type != JTokenType.String ||
                !Number(obj["value"], out double value))
                throw AIParameter.Invalid("condition", "请提供字段名 field、比较符 op 和数值 value");
            return new AIEventCondition((string)obj["field"], (string)obj["op"], value, (string)obj["previousField"]);
        }
    }
}
