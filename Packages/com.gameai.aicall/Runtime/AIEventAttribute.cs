using System;

namespace GameAI.Calls
{
    [AttributeUsage(AttributeTargets.Event, Inherited = false)]
    public sealed class AIEventAttribute : UnityEngine.Scripting.PreserveAttribute
    {
        public string Name { get; set; }
        public string Description { get; }

        public AIEventAttribute(string description = "") => Description = description;
    }
}
