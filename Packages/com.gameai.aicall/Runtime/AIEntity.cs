using System;
using UnityEngine;

namespace GameAI.Calls
{
    [DisallowMultipleComponent]
    public sealed class AIEntity : MonoBehaviour
    {
        [SerializeField] private string entityId;
        [SerializeField] private string entityType = "gameobject";
        [SerializeField] private string displayName;
        [SerializeField] private string description;
        [SerializeField] private bool includeChildren = true;
        private string _generatedId;

        public string EntityId => string.IsNullOrEmpty(entityId) ? _generatedId ??= Guid.NewGuid().ToString("N") : entityId;
        public string EntityType => entityType;
        public string DisplayName => string.IsNullOrEmpty(displayName) ? gameObject.name : displayName;
        public string Description => description;
        public bool IncludeChildren
        {
            get => includeChildren;
            set
            {
                if (includeChildren == value) return;
                includeChildren = value;
                Refresh();
                if (AICallCenter.Instance != null) AICallCenter.Instance.RefreshChildren(this);
            }
        }

        internal string BoundId;
        internal string Version;
        internal AICallRegistry Scope;
        internal AIEventRegistry Events;

        public void Initialize(string id, string type, string name, string details = "")
        {
            AIEntityRegistry.Validate(id, type);
            entityId = id;
            entityType = type;
            displayName = name;
            description = details;
            Refresh();
        }

        public void Refresh()
        {
            if (isActiveAndEnabled && AICallCenter.Instance != null) AICallCenter.Instance.QueueEntity(this);
        }

        internal static AIEntity OwnerOf(MonoBehaviour component)
        {
            var owner = component.GetComponentInParent<AIEntity>(true);
            return owner && (owner.gameObject == component.gameObject || owner.includeChildren) ? owner : null;
        }

        private void OnEnable() => Refresh();
        private void OnTransformChildrenChanged() => Refresh();

        private void OnDisable()
        {
            if (AICallCenter.Instance != null) AICallCenter.Instance.RemoveEntity(this);
            _generatedId = null;
        }
    }
}
