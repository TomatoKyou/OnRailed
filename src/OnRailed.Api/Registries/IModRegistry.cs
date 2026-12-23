using System.Collections.Generic;

namespace OnRailed.Api.Registries
{
    public interface IReadOnlyModRegistry<TDefinition> where TDefinition : class
    {
        string RegistryKey { get; }
        int Count { get; }
        bool IsFrozen { get; }

        bool Contains(ResourceId id);
        bool TryGet(ResourceId id, out TDefinition definition);
        IReadOnlyCollection<KeyValuePair<ResourceId, TDefinition>> Entries { get; }
    }

    public interface IModRegistry<TDefinition> : IReadOnlyModRegistry<TDefinition> where TDefinition : class
    {
        void Register(ResourceId id, TDefinition definition);
    }
}
