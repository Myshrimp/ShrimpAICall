using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace GameAI.Calls
{
    internal sealed class AIEntityRegistry
    {
        private static readonly Regex Key = new(@"\A[a-zA-Z0-9_-]{1,64}\z");
        private readonly SortedDictionary<string, AIEntity> _entities = new(StringComparer.Ordinal);
        private readonly SortedDictionary<string, IAIEntityProvider> _providers = new(StringComparer.Ordinal);
        private readonly HashSet<AIEntity> _pending = new();
        private readonly AICallRegistry _global;

        internal AIEntityRegistry(AICallRegistry global) => _global = global;

        internal static void Validate(string id, string type)
        {
            if (id == null || !Key.IsMatch(id) || type == null || !Key.IsMatch(type))
                throw new ArgumentException("实体 ID 和类型须为 1 到 64 位字母、数字、下划线或短横线");
        }

        internal void Scan(AIEntity entity)
        {
            if (entity.BoundId != entity.EntityId)
            {
                Queue(entity);
                return;
            }
            BindEvents(entity);
            if (entity.Scope == null) return;
            int before = entity.Scope.Revision;
            entity.Scope.Prune();
            try { Collect(entity, entity.Scope); }
            catch (ArgumentException e)
            {
                entity.Scope.Retire();
                entity.Scope = null;
                Debug.LogError($"[AIEntity] {e.Message}", entity);
            }
            if (entity.Scope == null || entity.Scope.Revision != before)
            {
                entity.Version = Guid.NewGuid().ToString("N");
                _global.Changed();
            }
        }

        private static void BindEvents(AIEntity entity)
        {
            entity.Events?.PruneComponents();
            foreach (var component in Members(entity))
            {
                if (!AIEventRegistry.HasEvents(component.GetType())) continue;
                entity.Events ??= new AIEventRegistry(entity);
                entity.Events.Register(component);
            }
        }

        private static void Collect(AIEntity entity, AICallRegistry scope)
        {
            foreach (var component in Members(entity)) scope.Register(component);
        }

        private static IEnumerable<MonoBehaviour> Members(AIEntity entity)
        {
            var components = entity.IncludeChildren ? entity.GetComponentsInChildren<MonoBehaviour>(true) :
                entity.GetComponents<MonoBehaviour>();
            foreach (var component in components)
                if (component && AIEntity.OwnerOf(component) == entity) yield return component;
        }

        internal void Queue(AIEntity entity)
        {
            if (_pending.Contains(entity)) return;
            Remove(entity);
            _pending.Add(entity);
        }

        internal void Remove(AIEntity entity)
        {
            _pending.Remove(entity);
            if (entity.BoundId == null) return;
            _entities.Remove(entity.BoundId);
            entity.Events?.Clear();
            entity.Events = null;
            entity.Scope?.Retire();
            entity.Scope = null;
            entity.BoundId = null;
            _global.Changed();
        }

        // Instantiate 的 OnEnable 早于调用方的 Initialize，首次查询或下一帧再绑定最终身份。
        internal void Flush()
        {
            if (_pending.Count == 0) return;
            foreach (var entity in _pending)
            {
                if (!entity || !entity.isActiveAndEnabled) continue;
                string id = entity.EntityId;
                try
                {
                    Validate(id, entity.EntityType);
                    if (_entities.ContainsKey(id)) throw new ArgumentException($"实体 ID 重复：{id}");
                    _entities.Add(id, entity);
                    entity.BoundId = id;
                    entity.Version = Guid.NewGuid().ToString("N");
                    BindEvents(entity);
                }
                catch (ArgumentException e) { Debug.LogError($"[AIEntity] {e.Message}", entity); }
            }
            _pending.Clear();
        }

        internal void RegisterProvider(IAIEntityProvider provider)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            string prefix = provider.Prefix;
            if (prefix == null || !Key.IsMatch(prefix)) throw new ArgumentException("实体提供器前缀无效");
            if (_providers.TryGetValue(prefix, out var old))
            {
                if (ReferenceEquals(old, provider)) return;
                throw new ArgumentException($"实体提供器前缀重复：{prefix}");
            }
            _providers.Add(prefix, provider);
            _global.Changed();
        }

        internal void UnregisterProvider(IAIEntityProvider provider)
        {
            if (provider != null && _providers.TryGetValue(provider.Prefix, out var current) && ReferenceEquals(current, provider))
            {
                _providers.Remove(provider.Prefix);
                _global.Changed();
            }
        }

        private IEnumerable<(AIEntityInfo info, string version)> Enumerate(string type, int offset, int remaining)
        {
            foreach (var pair in _entities)
            {
                var entity = pair.Value;
                if (!entity || !entity.isActiveAndEnabled || type != null && entity.EntityType != type) continue;
                if (offset > 0) { offset--; continue; }
                remaining--;
                yield return (new AIEntityInfo(pair.Key, entity.EntityType, entity.DisplayName, entity.Description), entity.Version);
            }
            foreach (var pair in _providers)
            {
                if (pair.Value is UnityEngine.Object obj && !obj) continue;
                var entries = pair.Value is IAIEntityPageProvider provider
                    ? provider.ListEntityPage(type, ref offset, remaining)
                    : pair.Value.ListEntities(type);
                foreach (var info in entries)
                {
                    if (type != null && info.Type != type) continue;
                    if (offset > 0) { offset--; continue; }
                    remaining--;
                    Validate(info.Id, info.Type);
                    yield return (new AIEntityInfo(pair.Key + ":" + info.Id, info.Type, info.Name, info.Description), null);
                }
            }
        }

        internal JObject List(string type, int offset, int limit)
        {
            if (type != null && !Key.IsMatch(type)) throw AIParameter.Invalid("type", "实体类型无效");
            if (offset < 0 || limit < 1 || limit > 100) throw AIParameter.Invalid("offset/limit", "起点不能为负，每页 1 到 100 项");
            Flush();
            var items = new JArray();
            bool more = false;
            foreach (var (info, version) in Enumerate(type, offset, limit + 1))
            {
                if (items.Count == limit) { more = true; break; }
                var item = new JObject { ["id"] = info.Id, ["type"] = info.Type,
                    ["name"] = info.Name, ["description"] = info.Description };
                if (version != null) item["entityVersion"] = version;
                items.Add(item);
            }
            var page = new JObject { ["entities"] = items, ["offset"] = offset, ["hasMore"] = more };
            if (Encoding.UTF8.GetByteCount(page.ToString(Formatting.None)) > AICallProtocol.MaxBytes)
                throw new AICallException("ENTITY_PAGE_TOO_LARGE", "实体列表超过 64 KiB，请减小 limit");
            return page;
        }

        internal AICallRegistry Resolve(string id, string version)
        {
            if (string.IsNullOrWhiteSpace(id)) throw AIParameter.Invalid("entityId", "缺少目标实体");
            Flush();
            int separator = id.IndexOf(':');
            try
            {
                if (separator < 0 && _entities.TryGetValue(id, out var entity) && entity && entity.isActiveAndEnabled)
                {
                    if (version != null && entity.Version != version)
                        throw new AICallException("STALE_REQUEST", "实体已重新绑定，请重新查询");
                    if (entity.Scope == null)
                    {
                        var scope = new AICallRegistry(_global, entity);
                        Collect(entity, scope);
                        entity.Scope = scope;
                    }
                    return entity.Scope;
                }
                if (separator > 0 && _providers.TryGetValue(id.Substring(0, separator), out var provider) &&
                    !(provider is UnityEngine.Object obj && !obj))
                {
                    if (version != null) throw AIParameter.Invalid("entityVersion", "提供器实体使用完整 ID 校验身份");
                    string localId = id.Substring(separator + 1);
                    if (Key.IsMatch(localId))
                    {
                        var target = provider.ResolveEntity(localId);
                        if (target != null)
                        {
                            var scope = new AICallRegistry(_global);
                            scope.Register(target);
                            return scope;
                        }
                    }
                }
            }
            catch (ArgumentException e) { throw new AICallException("ENTITY_INVALID", e.Message, "entityId"); }
            throw new AICallException("ENTITY_NOT_FOUND", "实体不存在、已禁用或已失效", "entityId");
        }

        internal JArray ListEvents(string id, string version)
        {
            Resolve(id, version);
            return _entities.TryGetValue(id, out var entity) && entity.Events != null
                ? entity.Events.List() : new JArray();
        }

        internal void Clear()
        {
            foreach (var entity in _entities.Values)
            {
                entity.Events?.Clear();
                entity.Events = null;
                entity.Scope?.Retire();
                entity.Scope = null;
                entity.BoundId = null;
            }
            _entities.Clear();
            _providers.Clear();
            _pending.Clear();
        }
    }
}
