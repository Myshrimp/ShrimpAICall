#if UNITY_EDITOR || (DEVELOPMENT_BUILD && UNITY_STANDALONE)
using System;
using System.Collections.Generic;
using GameAI.Calls;
using Newtonsoft.Json.Linq;

namespace GameAI.Example
{
    internal sealed class AIBattleAlerts : IDisposable
    {
        internal const string Health = "battle_player_hp";
        internal const string Wave = "battle_wave";
        internal const string Level = "battle_level_up";
        internal const string ToolName = "set_battle_alert";
        private readonly AICallCenter _center;
        private readonly Dictionary<string, (AIEventSubscription subscription, int? threshold)> _rules = new();
        private AIEventSubscription _ended;

        internal AIBattleAlerts(AICallCenter center) => _center = center;
        internal bool Active => _rules.Count > 0;
        internal event Action Changed;

        internal static JObject Tool() => new()
        {
            ["name"] = ToolName, ["readOnly"] = true,
            ["description"] = "仅按玩家要求设置或取消本窗口的本地提醒，不开启模型自动分析。血量从上方降到低于 threshold 百分比（1 到 100，默认20），波次或等级从下方达到 threshold（省略则每次变化）。每类保留一条规则。",
            ["parameters"] = new JObject
            {
                ["type"] = "object", ["additionalProperties"] = false,
                ["required"] = new JArray("event", "enabled"),
                ["if"] = new JObject { ["properties"] = new JObject { ["event"] = new JObject { ["const"] = Health } } },
                ["then"] = new JObject { ["properties"] = new JObject { ["threshold"] = new JObject { ["maximum"] = 100 } } },
                ["properties"] = new JObject
                {
                    ["event"] = new JObject { ["type"] = "string", ["enum"] = new JArray(Health, Wave, Level) },
                    ["enabled"] = new JObject { ["type"] = "boolean" },
                    ["threshold"] = new JObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 1000000 }
                }
            }
        };

        internal JObject Describe()
        {
            var rules = new JObject();
            foreach (var pair in _rules)
                rules[pair.Key] = pair.Value.threshold.HasValue ? new JValue(pair.Value.threshold.Value) : new JValue("each");
            return rules;
        }

        internal string Label(string name)
        {
            bool enabled = _rules.TryGetValue(name, out var rule);
            string label = name == Health ? "低血量" : name == Wave ? "换波" : "升级";
            if (!enabled) return label + " 关";
            if (name == Health) return $"血量 <{rule.threshold}%";
            return rule.threshold.HasValue ? $"{label} ≥{rule.threshold}" : label + " 开";
        }

        internal JObject Configure(JObject args)
        {
            foreach (var field in args.Properties())
                if (field.Name != "event" && field.Name != "enabled" && field.Name != "threshold")
                    throw new AICallException("INVALID_ARGUMENT", "未知提醒参数", field.Name);
            if (args["event"]?.Type != JTokenType.String || args["enabled"]?.Type != JTokenType.Boolean)
                throw new AICallException("INVALID_ARGUMENT", "请提供 event 和布尔值 enabled");
            string name = (string)args["event"];
            if (name != Health && name != Wave && name != Level)
                throw new AICallException("INVALID_ARGUMENT", "不支持的提醒事件", "event");
            int? threshold = null;
            if (args["threshold"] != null)
            {
                int max = name == Health ? 100 : 1000000;
                if (args["threshold"].Type != JTokenType.Integer || !int.TryParse(args["threshold"].ToString(), out int n)
                    || n < 1 || n > max)
                    throw new AICallException("INVALID_ARGUMENT", $"提醒阈值须为 1 到 {max} 的整数", "threshold");
                threshold = n;
            }
            Set(name, (bool)args["enabled"], threshold);
            return new JObject { ["success"] = true, ["result"] = Describe() };
        }

        internal void Toggle(string name) => Set(name, !_rules.ContainsKey(name), null);

        private void Set(string name, bool enabled, int? threshold)
        {
            if (name == Health) threshold ??= 20;
            if (_rules.TryGetValue(name, out var old))
            {
                if (enabled && threshold == old.threshold) return;
                old.subscription.Dispose();
                _rules.Remove(name);
            }
            else if (!enabled) return;
            if (enabled)
            {
                AIEventCondition condition = null;
                if (name == Health) condition = new AIEventCondition("percent", "lt", threshold.Value, "previousPercent");
                else if (threshold.HasValue) condition = name == Wave
                    ? new AIEventCondition("wave", "gte", threshold.Value, "fromWave")
                    : new AIEventCondition("level", "gte", threshold.Value, "fromLevel");
                _ended ??= _center.SubscribeGlobalEvent("battle_ended");
                _rules.Add(name, (_center.SubscribeGlobalEvent(name, condition, cooldownSeconds: 3), threshold));
            }
            if (!Active) Dispose();
            Changed?.Invoke();
        }

        internal bool BattleEnded() => _ended != null && _ended.TryTake(out _);

        internal JArray Take()
        {
            JArray batch = null;
            foreach (var rule in _rules.Values)
                if (rule.subscription.TryTake(out var item)) (batch ??= new JArray()).Add(item);
            return batch;
        }

        internal static string Summary(JToken item)
        {
            var data = item["data"];
            return (string)item["event"] switch
            {
                Health => $"玩家生命值降至 {(double)data["percent"]:0.##}%",
                Wave => $"进入第 {data["wave"]} 波",
                _ => $"小队升至 {data["level"]} 级"
            };
        }

        public void Dispose()
        {
            foreach (var rule in _rules.Values) rule.subscription.Dispose();
            _rules.Clear();
            _ended?.Dispose();
            _ended = null;
        }
    }
}
#endif
