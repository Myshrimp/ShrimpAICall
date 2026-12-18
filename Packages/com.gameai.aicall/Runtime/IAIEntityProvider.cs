using System.Collections.Generic;

namespace GameAI.Calls
{
    public readonly struct AIEntityInfo
    {
        public readonly string Id;
        public readonly string Type;
        public readonly string Name;
        public readonly string Description;

        public AIEntityInfo(string id, string type, string name, string description = "")
        {
            Id = id;
            Type = type;
            Name = name;
            Description = description;
        }
    }

    public interface IAIEntityPageProvider : IAIEntityProvider
    {
        // 仅扣除本提供器实际跳过的匹配项，剩余偏移交给下一个提供器。
        IReadOnlyList<AIEntityInfo> ListEntityPage(string type, ref int offset, int limit);
    }

    public interface IAIEntityProvider
    {
        string Prefix { get; }
        IEnumerable<AIEntityInfo> ListEntities(string type);
        object ResolveEntity(string localId);
    }
}
