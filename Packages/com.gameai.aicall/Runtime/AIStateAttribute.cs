using System;

namespace GameAI.Calls
{
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, Inherited = false)]
    public sealed class AIStateAttribute : UnityEngine.Scripting.PreserveAttribute
    {
        public string Name { get; set; }
        public string Description { get; }
        public string Group { get; set; }
        public bool AutoInclude { get; set; }
        public int CacheMilliseconds { get; set; }

        public AIStateAttribute(string description = "") => Description = description;
    }
}
