using System;

namespace GameAI.Calls
{
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class AICallAttribute : UnityEngine.Scripting.PreserveAttribute
    {
        public string Name { get; set; }
        public string Description { get; }
        public string Returns { get; set; }
        public bool ReadOnly { get; set; }

        public AICallAttribute(string description = "") => Description = description;
    }

    [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class AIParamAttribute : Attribute
    {
        public string Description { get; }
        public double Min { get; set; } = double.NegativeInfinity;
        public double Max { get; set; } = double.PositiveInfinity;

        public AIParamAttribute(string description = "") => Description = description;
    }

    public sealed class AICallException : Exception
    {
        public string Code { get; }
        public string Parameter { get; }

        public AICallException(string code, string message, string parameter = null) : base(message)
        {
            Code = code;
            Parameter = parameter;
        }
    }
}
