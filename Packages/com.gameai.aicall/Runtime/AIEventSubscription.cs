using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GameAI.Calls
{
    public sealed class AIEventSubscription : IDisposable
    {
        private readonly string _name;
        private readonly bool _globalOnly;
        private readonly string _entityId;
        private readonly string _version;
        private readonly AIEventCondition _condition;
        private readonly double _cooldown;
        private AICallCenter _center;
        private JObject _pending;
        private double _nextTime;

        internal AIEventSubscription(AICallCenter center, string name, AIEventCondition condition,
            double cooldownSeconds, string entityId, string entityVersion, bool globalOnly)
        {
            if (!AIEventRegistry.Valid(name)) throw AIParameter.Invalid("name", "事件名无效");
            if (entityId != null && string.IsNullOrWhiteSpace(entityId))
                throw AIParameter.Invalid("entityId", "需要非空实体 ID");
            if (entityVersion != null && (entityId == null || string.IsNullOrWhiteSpace(entityVersion)))
                throw AIParameter.Invalid("entityVersion", "实体版本需要和实体 ID 一起指定");
            if (cooldownSeconds < 0 || double.IsNaN(cooldownSeconds) || double.IsInfinity(cooldownSeconds))
                throw AIParameter.Invalid("cooldownSeconds", "冷却时间必须是非负有限数值");
            _center = center;
            _name = name;
            _globalOnly = globalOnly;
            _entityId = entityId;
            _version = entityVersion;
            _condition = condition;
            _cooldown = cooldownSeconds;
        }

        internal void Offer(JObject item)
        {
            if (_globalOnly && item["entityId"] != null) return;
            if (_name != (string)item["event"] || _entityId != null && _entityId != (string)item["entityId"] ||
                _version != null && _version != (string)item["entityVersion"] ||
                _condition != null && !_condition.Matches((JObject)item["data"])) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < _nextTime) return;
            _nextTime = now + _cooldown;
            // 只保留最新命中，不在发布者的调用栈内执行外部代码。
            _pending = item;
        }

        public bool TryTake(out JObject item)
        {
            _center?.CheckThread();
            item = (JObject)_pending?.DeepClone();
            _pending = null;
            return item != null;
        }

        public void Dispose()
        {
            if (ReferenceEquals(_center, null)) return;
            _center.Unsubscribe(this);
            _center = null;
            _pending = null;
        }
    }
}
