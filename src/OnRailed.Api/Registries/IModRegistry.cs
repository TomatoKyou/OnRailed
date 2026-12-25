using System.Collections.Generic;

namespace OnRailed.Api.Registries
{
    /// <summary>
    /// Read-only view over a named content registry.
    /// </summary>
    /// <typeparam name="TDefinition">Immutable definition type stored in the registry.</typeparam>
    public interface IReadOnlyModRegistry<TDefinition> where TDefinition : class
    {
        /// <summary>Gets the logical name of this registry.</summary>
        string RegistryKey { get; }
        /// <summary>Gets the total number of registered entries.</summary>
        int Count { get; }
        /// <summary>Gets whether this registry has been frozen and rejects further registrations.</summary>
        bool IsFrozen { get; }

        /// <summary>Returns whether <paramref name="id"/> is registered.</summary>
        bool Contains(ResourceId id);
        /// <summary>Attempts to retrieve the definition registered under <paramref name="id"/>.</summary>
        bool TryGet(ResourceId id, out TDefinition definition);
        /// <summary>Gets a snapshot of all registered <c>(ResourceId, Definition)</c> pairs sorted Ordinal by ID.</summary>
        IReadOnlyCollection<KeyValuePair<ResourceId, TDefinition>> Entries { get; }
    }

    /// <summary>
    /// Mutable content registry allowing registration only during <see cref="IModEntrypoint.OnInitialize"/>.
    /// </summary>
    /// <typeparam name="TDefinition">Immutable definition type stored in the registry.</typeparam>
    public interface IModRegistry<TDefinition> : IReadOnlyModRegistry<TDefinition> where TDefinition : class
    {
        /// <summary>Registers <paramref name="definition"/> under the calling mod's namespace.</summary>
        void Register(ResourceId id, TDefinition definition);
    }
}
