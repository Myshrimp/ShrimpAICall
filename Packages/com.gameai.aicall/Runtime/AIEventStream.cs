using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GameAI.Calls
{
    internal sealed class AIEventStream
    {
        internal const int Capacity = 64;
        private readonly Queue<JObject> _history = new(Capacity);
        private readonly string _sessionId = Guid.NewGuid().ToString("N");
        private long _sequence;
        private readonly List<AIEventSubscription> _subscriptions = new();

        internal void Add(AIEventSubscription subscription) => _subscriptions.Add(subscription);
        internal void Remove(AIEventSubscription subscription) => _subscriptions.Remove(subscription);

        internal void Close()
        {
            while (_subscriptions.Count > 0) _subscriptions[_subscriptions.Count - 1].Dispose();
        }

        internal IEnumerable<JObject> History => _history.Select(item => (JObject)item.DeepClone());

        internal void Publish(string name, JObject data, string entityId, string version)
        {
            if (!AIEventRegistry.Valid(name)) throw AIParameter.Invalid("event", "事件名无效");
            var item = new JObject
            {
                ["sequence"] = _sequence + 1, ["event"] = name, ["frame"] = Time.frameCount,
                ["capturedAtMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ["data"] = data?.DeepClone() ?? new JObject()
            };
            if (entityId != null) item["entityId"] = entityId;
            if (version != null) item["entityVersion"] = version;
            if (Encoding.UTF8.GetByteCount(item.ToString(Formatting.None)) > 8192)
                throw new AICallException("EVENT_TOO_LARGE", "单条事件超过 8 KiB，请精简数据");
            if (_history.Count == Capacity) _history.Dequeue();
            _history.Enqueue(item);
            _sequence++;
            foreach (var subscription in _subscriptions) subscription.Offer(item);
        }

        internal JObject Read(int revision, long after, int limit, string[] names, string entityId,
            string version, string sessionId, AIEventCondition condition)
        {
            if (after < 0) throw AIParameter.Invalid("after", "需要非负序号");
            if (limit < 1 || limit > Capacity) throw AIParameter.Invalid("limit", "每页 1 到 64 条");
            if (version != null && entityId == null) throw AIParameter.Invalid("entityId", "缺少目标实体");
            HashSet<string> filter = null;
            if (names != null)
            {
                filter = new HashSet<string>(StringComparer.Ordinal);
                if (names.Length == 0 || names.Length > Capacity ||
                    names.Any(name => !AIEventRegistry.Valid(name) || !filter.Add(name)))
                    throw AIParameter.Invalid("names", "需要 1 到 64 个不重复的有效事件名");
            }
            long oldest = _history.Count == 0 ? 1 : (long)_history.Peek()["sequence"];
            bool reset = after > _sequence || sessionId != null && sessionId != _sessionId;
            if (reset) after = 0;
            var entries = new JArray();
            long next = _sequence;
            bool more = false;
            foreach (var item in _history)
            {
                long sequence = (long)item["sequence"];
                if (sequence <= after || filter != null && !filter.Contains((string)item["event"]) ||
                    entityId != null && entityId != (string)item["entityId"] ||
                    version != null && version != (string)item["entityVersion"] ||
                    condition != null && !condition.Matches((JObject)item["data"])) continue;
                if (entries.Count == limit)
                {
                    // 只跳过已检查且不匹配的记录，不越过下一条命中事件。
                    next = sequence - 1;
                    more = true;
                    break;
                }
                entries.Add(item.DeepClone());
            }
            return new JObject
            {
                ["revision"] = revision, ["sessionId"] = _sessionId, ["events"] = entries,
                ["nextSequence"] = next, ["hasMore"] = more, ["reset"] = reset,
                ["lost"] = after < oldest - 1
            };
        }
    }
}
